using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.SessionTracking.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities.GameManagement;
using Api.Infrastructure.Entities.SessionTracking;
using Api.Services.Pdf;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// La fixture di <see cref="AccountDeletionUserSideAuthorsIntegrationTests"/>: host per classe, database per test. Lo
/// storage è un doppio senza stato, così le letture che firmano gli indirizzi delle foto non dipendono dal disco.
/// </summary>
public sealed class AccountDeletionUserSideAuthorsHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "acct_del_user_side")
{
    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IBlobStorageService>();
            services.AddSingleton<IBlobStorageService, StatelessBlobStorage>();
        }));
}

/// <summary>
/// #5515, gruppo C1: le foto delle serate e delle partite, le versioni delle partite e gli snapshot del tavolo restano
/// agli altri quando chi le ha scritte cancella l'account, da tutte e due le strade (<c>DELETE /users/me</c> e
/// <c>DELETE /admin/users/{id}</c>). L'autore diventa <c>NULL</c>; chi resta le rilegge dalle rotte che le mostrano, e le
/// salva di nuovo dove può.
/// </summary>
/// <remarks>
/// <para>
/// Il mondo: una serata organizzata da un altro, a cui l'utente che se ne va partecipa e ha caricato una foto; una
/// partita che l'utente ha registrato, con un altro seduto al tavolo, una foto e una versione; una sessione di
/// tracciamento di un altro, a cui l'utente siede, con uno snapshot del tavolo che ha scattato lui.
/// </para>
/// <para>
/// La partita la può modificare solo chi l'ha creata, e la foto e la versione le scrive solo lui: quando se ne va,
/// nessuno le modifica più dalle rotte. Che l'autore assente non le renda di tutti lo dice il 403 sulle versioni; che la
/// partita si salvi ancora con le sue foto senza autore lo prova il giro dal repository.
/// </para>
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionUserSideAuthorsIntegrationTests
    : IClassFixture<AccountDeletionUserSideAuthorsHostFixture>, IAsyncLifetime
{
    private readonly AccountDeletionUserSideAuthorsHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;

    public AccountDeletionUserSideAuthorsIntegrationTests(AccountDeletionUserSideAuthorsHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // 🔴 BeginTestAsync DEVE precedere l'uso di _factory (#4050).
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public enum DeletionPath
    {
        Self,
        FromTheAdminPanel,
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task DeletingTheAuthor_LeavesTheirPhotosVersionsAndSnapshotsToTheOthers_WithoutAnAuthor(DeletionPath path)
    {
        var w = await SeedWorldAsync();

        await DeleteTheDepartingAccountAsync(w, path);

        (await WithDbAsync(db => db.GameNightPhotos.Where(p => p.Id == w.NightPhotoId)
            .Select(p => p.UploadedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the photo stays with the night, and with its file");
        (await WithDbAsync(db => db.PlayRecordPhotos.Where(p => p.Id == w.RecordPhotoId)
            .Select(p => p.UploadedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the photo stays with the record");
        (await WithDbAsync(db => db.PlayRecordVersions.Where(v => v.PlayRecordId == w.RecordId)
            .Select(v => v.CreatedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the version stays in the record's history");
        (await WithDbAsync(db => db.VisionSnapshots.Where(s => s.Id == w.SnapshotId)
            .Select(s => s.UserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the snapshot of the table stays with the session");
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task WhatTheDeletedAuthorLeft_IsReadAgainByTheOthers_FromTheRoutesThatShowIt(DeletionPath path)
    {
        var w = await SeedWorldAsync();

        await DeleteTheDepartingAccountAsync(w, path);

        // La serata: l'organizzatore vede ancora la foto, senza chi l'ha caricata.
        var nightPhotos = await ReadJsonAsync(w.OtherToken, $"/api/v1/game-nights/{w.NightId}/photos");
        var nightPhoto = nightPhotos.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == w.NightPhotoId);
        nightPhoto.GetProperty("uploadedByUserId").ValueKind.Should().Be(JsonValueKind.Null);

        // La partita: chi sedeva al tavolo vede ancora la foto, senza chi l'ha caricata.
        var record = await ReadJsonAsync(w.OtherToken, $"/api/v1/play-records/{w.RecordId}");
        record.GetProperty("createdByUserId").ValueKind.Should().Be(JsonValueKind.Null);
        var recordPhoto = record.GetProperty("photos").EnumerateArray()
            .Single(p => p.GetProperty("id").GetGuid() == w.RecordPhotoId);
        recordPhoto.GetProperty("uploadedByUserId").ValueKind.Should().Be(JsonValueKind.Null);

        // La sessione: il proprietario vede ancora lo snapshot del tavolo.
        var snapshots = await ReadJsonAsync(w.OtherToken, $"/api/v1/live-sessions/{w.TrackingSessionId}/vision-snapshots");
        snapshots.EnumerateArray().Select(s => s.GetProperty("id").GetGuid()).Should().Contain(w.SnapshotId);
    }

    [Fact]
    public async Task APhotoOfTheNightWithoutAnUploader_IsNobodysToDelete_ButTheOrganizerStillRemovesIt()
    {
        var w = await SeedWorldAsync();
        await DeleteTheDepartingAccountAsync(w, DeletionPath.Self);

        var byAParticipant = await SendAsync(w.ParticipantToken, HttpMethod.Delete,
            $"/api/v1/game-nights/{w.NightId}/photos/{w.NightPhotoId}");
        byAParticipant.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "a photo without an uploader matches nobody: it does not become everyone's to delete");
        (await WithDbAsync(db => db.GameNightPhotos.AnyAsync(p => p.Id == w.NightPhotoId, Ct))).Should().BeTrue();

        var byTheOrganizer = await SendAsync(w.OtherToken, HttpMethod.Delete,
            $"/api/v1/game-nights/{w.NightId}/photos/{w.NightPhotoId}");
        byTheOrganizer.StatusCode.Should().Be(HttpStatusCode.NoContent, await byTheOrganizer.Content.ReadAsStringAsync(Ct));
        (await WithDbAsync(db => db.GameNightPhotos.AnyAsync(p => p.Id == w.NightPhotoId, Ct))).Should().BeFalse();
    }

    [Fact]
    public async Task TheVersionsOfARecordWithoutItsCreator_AreNobodysToRead()
    {
        var w = await SeedWorldAsync();
        await DeleteTheDepartingAccountAsync(w, DeletionPath.Self);

        // Le versioni le legge solo chi ha creato la partita: senza di lui, nemmeno chi sedeva al tavolo.
        var response = await SendAsync(w.OtherToken, HttpMethod.Get, $"/api/v1/play-records/{w.RecordId}/versions");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task WhatTheDeletedAuthorLeft_IsSavedAgain_WithoutAnAuthor()
    {
        var w = await SeedWorldAsync();
        await DeleteTheDepartingAccountAsync(w, DeletionPath.Self);

        // La partita si rilegge con la sua foto senza autore, e si salva di nuovo: l'aggiornamento riscrive tutte le
        // righe delle foto, e un autore letto come Guid.Empty fallirebbe sulla chiave con 23503.
        await WithScopeAsync(async (db, services) =>
        {
            var records = services.GetRequiredService<IPlayRecordRepository>();
            var record = await records.GetByIdAsync(w.RecordId, Ct);
            record!.Photos.Should().ContainSingle().Which.UploadedByUserId.Should().BeNull();
            record.UpdateDetails(location: "Da Vera");
            await records.UpdateAsync(record, Ct);
            await db.SaveChangesAsync(Ct);

            var versions = await services.GetRequiredService<IPlayRecordVersionRepository>().GetRecentAsync(w.RecordId, 5, Ct);
            versions.Should().ContainSingle().Which.CreatedByUserId.Should().BeNull();
        });
        (await WithDbAsync(db => db.PlayRecords.Where(r => r.Id == w.RecordId).Select(r => r.Location).SingleAsync(Ct)))
            .Should().Be("Da Vera");
        (await WithDbAsync(db => db.PlayRecordPhotos.Where(p => p.Id == w.RecordPhotoId)
            .Select(p => p.UploadedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null });

        // Lo snapshot: EF lo legge direttamente, e si salva di nuovo senza autore.
        await WithScopeAsync(async (_, services) =>
        {
            var snapshots = services.GetRequiredService<IVisionSnapshotRepository>();
            var snapshot = await snapshots.GetByIdAsync(w.SnapshotId, Ct);
            snapshot!.UserId.Should().BeNull("the account that took the snapshot is gone");
            snapshot.UpdateGameState("{\"round\":2}");
            await snapshots.UpdateAsync(snapshot, Ct);
            await snapshots.SaveChangesAsync(Ct);
        });
        var saved = await WithDbAsync(db => db.VisionSnapshots.Where(s => s.Id == w.SnapshotId)
            .Select(s => new { s.UserId, s.ExtractedGameState }).SingleAsync(Ct));
        saved.UserId.Should().BeNull();
        // The column is jsonb: Postgres gives the JSON back in its own spacing.
        using var state = JsonDocument.Parse(saved.ExtractedGameState!);
        state.RootElement.GetProperty("round").GetInt32().Should().Be(2, "the snapshot was saved again");
    }

    // ---- seeding ----

    private sealed record World(
        Guid DepartingId,
        string DepartingToken,
        string OtherToken,
        string ParticipantToken,
        string AdminToken,
        Guid NightId,
        Guid NightPhotoId,
        Guid RecordId,
        Guid RecordPhotoId,
        Guid TrackingSessionId,
        Guid SnapshotId);

    /// <summary>
    /// L'utente che se ne andrà (U), l'altro che resta (V: organizza la serata, siede alla partita di U, ha la sessione),
    /// un terzo partecipante della serata e un admin.
    /// </summary>
    private async Task<World> SeedWorldAsync()
    {
        var (departingId, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (otherId, otherToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (participantId, participantToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (_, adminToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));

        // La serata di V: U e il terzo hanno accettato, e U ha caricato una foto.
        var nightId = Guid.NewGuid();
        var nightPhotoId = Guid.NewGuid();
        await WithDbAsync(async db =>
        {
            db.GameNightEvents.Add(new GameNightEventEntity
            {
                Id = nightId,
                OrganizerId = otherId,
                Title = "Serata foto",
                ScheduledAt = DateTimeOffset.UtcNow.AddDays(-1),
                GameIdsJson = JsonSerializer.Serialize(new List<Guid> { Guid.NewGuid() }),
                Status = "Completed",
                CreatedAt = DateTimeOffset.UtcNow.AddDays(-2),
                Rsvps =
                {
                    new GameNightRsvpEntity
                    {
                        Id = Guid.NewGuid(), EventId = nightId, UserId = departingId,
                        Status = "Accepted", CreatedAt = DateTimeOffset.UtcNow.AddDays(-2),
                    },
                    new GameNightRsvpEntity
                    {
                        Id = Guid.NewGuid(), EventId = nightId, UserId = participantId,
                        Status = "Accepted", CreatedAt = DateTimeOffset.UtcNow.AddDays(-2),
                    },
                },
            });
            db.GameNightPhotos.Add(new GameNightPhotoEntity
            {
                Id = nightPhotoId,
                GameNightId = nightId,
                BlobUrl = $"game-night-photos/{nightId:N}/{Guid.NewGuid():N}_vittoria.png",
                FileSizeBytes = 2048,
                Sha256Hash = new string('a', 64),
                Caption = "Vittoria!",
                UploadedByUserId = departingId,
                UploadedAt = DateTime.UtcNow.AddDays(-1),
            });
            await db.SaveChangesAsync(Ct);
            return 0;
        });

        // La partita di U, con V al tavolo: U ha caricato una foto e ha modificato la partita, che scrive una versione.
        var created = await SendAsync(departingToken, HttpMethod.Post, "/api/v1/play-records",
            new { gameName = "Catan", sessionDate = DateTime.UtcNow.AddDays(-1), visibility = "Private" });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var recordId = await created.Content.ReadFromJsonAsync<Guid>(Ct);
        await WithDbAsync(async db =>
        {
            db.RecordPlayers.Add(new RecordPlayerEntity { PlayRecordId = recordId, UserId = otherId, DisplayName = "Vera" });
            await db.SaveChangesAsync(Ct);
            return 0;
        });
        var recordPhotoId = Guid.NewGuid();
        await WithScopeAsync(async (db, services) =>
        {
            // Come la scrive UploadPlayRecordPhotoCommandHandler, senza passare dal trattamento dell'immagine.
            var records = services.GetRequiredService<IPlayRecordRepository>();
            var record = await records.GetByIdAsync(recordId, Ct);
            record!.AddPhoto(recordPhotoId, $"play-record-photos/{recordId:N}/punteggi.jpg", null, 2048,
                new string('b', 64), null, null, "Punteggi", departingId);
            await records.UpdateAsync(record, Ct);
            await db.SaveChangesAsync(Ct);
        });
        var updated = await SendAsync(departingToken, HttpMethod.Put, $"/api/v1/play-records/{recordId}",
            new { notes = "Rivincita la prossima volta" });
        updated.StatusCode.Should().Be(HttpStatusCode.NoContent, await updated.Content.ReadAsStringAsync(Ct));

        // La sessione di V, con U al tavolo: U ha scattato uno snapshot.
        var trackingSessionId = Guid.NewGuid();
        var gameId = await WithDbAsync(db => TestSessionHelper.SeedSharedGameAsync(db, $"Vision {Guid.NewGuid():N}"));
        await WithDbAsync(async db =>
        {
            db.SessionTrackingSessions.Add(new SessionEntity
            {
                Id = trackingSessionId,
                UserId = otherId,
                GameId = gameId,
                Status = "Active",
                SessionCode = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
                SessionType = "Generic",
                SessionDate = DateTime.UtcNow.AddMinutes(-30),
                CreatedAt = DateTime.UtcNow,
                CreatedBy = otherId,
                Participants = new List<ParticipantEntity>
                {
                    new() { Id = Guid.NewGuid(), SessionId = trackingSessionId, UserId = otherId, DisplayName = "Vera", IsOwner = true, JoinOrder = 1, CreatedAt = DateTime.UtcNow },
                    new() { Id = Guid.NewGuid(), SessionId = trackingSessionId, UserId = departingId, DisplayName = "Ugo", JoinOrder = 2, CreatedAt = DateTime.UtcNow },
                },
            });
            await db.SaveChangesAsync(Ct);
            return 0;
        });
        var snapshot = VisionSnapshot.Create(trackingSessionId, departingId, 1, "plancia");
        snapshot.AddImage($"vision-snapshots/{trackingSessionId:N}/plancia.jpg", "image/jpeg", 64, 64);
        await WithScopeAsync(async (_, services) =>
        {
            var snapshots = services.GetRequiredService<IVisionSnapshotRepository>();
            await snapshots.AddAsync(snapshot, Ct);
            await snapshots.SaveChangesAsync(Ct);
        });

        // Prima della cancellazione l'autore c'è, in ogni riga: dopo, il NULL l'ha scritto la chiave.
        (await WithDbAsync(db => db.PlayRecordVersions.Where(v => v.PlayRecordId == recordId)
            .Select(v => v.CreatedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { departingId }, "the update by the creator wrote one version");

        return new World(departingId, departingToken, otherToken, participantToken, adminToken,
            nightId, nightPhotoId, recordId, recordPhotoId, trackingSessionId, snapshot.Id);
    }

    private async Task DeleteTheDepartingAccountAsync(World w, DeletionPath path)
    {
        var response = path == DeletionPath.Self
            ? await SendAsync(w.DepartingToken, HttpMethod.Delete, "/api/v1/users/me")
            : await SendAsync(w.AdminToken, HttpMethod.Delete, $"/api/v1/admin/users/{w.DepartingId}");

        response.IsSuccessStatusCode.Should().BeTrue(
            $"the account must be deletable: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        (await WithDbAsync(db => db.Users.AnyAsync(u => u.Id == w.DepartingId, Ct))).Should().BeFalse("the account is gone");
    }

    // ---- plumbing ----

    private async Task<JsonElement> ReadJsonAsync(string token, string uri)
    {
        var response = await SendAsync(token, HttpMethod.Get, uri);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{uri} must stay readable for the others: {body}");
        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }

    private async Task<T> WithDbAsync<T>(Func<MeepleAiDbContext, Task<T>> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>());
    }

    private async Task WithScopeAsync(Func<MeepleAiDbContext, IServiceProvider, Task> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>(), scope.ServiceProvider);
    }

    private async Task<HttpResponseMessage> SendAsync(string token, HttpMethod method, string uri, object? body = null)
    {
        var client = _factory.CreateClient();
        var request = body is null
            ? TestSessionHelper.CreateAuthenticatedRequest(method, uri, token)
            : TestSessionHelper.CreateAuthenticatedRequest(method, uri, token, body);
        return await client.SendAsync(request, Ct);
    }
}
