using System.Net;
using System.Net.Http.Json;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.GameManagement;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.CrossContext;

/// <summary>
/// Fixture della classe: host e database costruiti una volta sola. Ogni test semina i propri utenti, partite e
/// sessioni con id nuovi, e asserisce solo su righe di quegli id: nessun conteggio globale.
/// </summary>
public sealed class SeatLinkedOnlyToTheCallerHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "seat_link");

/// <summary>
/// #5338, seconda PR: chi scrive un posto lo collega solo al proprio account. Sulle rotte dove il frontend non manda
/// mai uno <c>UserId</c>, un id che non è il chiamante — di un altro account o di nessuno — dà lo stesso 422 e nessuna
/// riga; senza id, o con quello del chiamante, la scrittura riesce. E l'elenco dei partecipanti di una sessione live
/// lo legge solo chi ne fa parte.
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Concern", "Security")]
[Trait("Issue", "5338")]
public sealed class SeatLinkedOnlyToTheCallerEndpointTests : IClassFixture<SeatLinkedOnlyToTheCallerHostFixture>
{
    private const string Refused = "seat_link_not_allowed";

    private readonly WebApplicationFactory<Program> _factory;

    public SeatLinkedOnlyToTheCallerEndpointTests(SeatLinkedOnlyToTheCallerHostFixture host)
    {
        _factory = host.Factory;
    }

    // ---- POST /play-records/{recordId}/players ----

    [Theory(DisplayName = "#5338: a play-record seat linked to someone else is refused, and nobody is seated")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlayRecordPlayer_LinkedToSomeoneElse_IsRefused_AndSeatsNobody(bool theIdHasAnAccount)
    {
        var (_, host) = await NewUserAsync();
        var linked = await SomeoneElseAsync(theIdHasAnAccount);
        var recordId = await CreatePlayRecordAsync(host);

        var response = await SendAsync(host, HttpMethod.Post, $"/api/v1/play-records/{recordId}/players",
            new { userId = linked, displayName = "Marta" });

        await ShouldBeRefusedAsync(response);
        (await ReadAsync(db => db.RecordPlayers.CountAsync(p => p.PlayRecordId == recordId && p.DisplayName == "Marta")))
            .Should().Be(0);
    }

    [Fact(DisplayName = "#5338: a play-record seat without an account, or linked to the caller, is seated")]
    public async Task PlayRecordPlayer_AsAGuestOrAsTheCaller_IsSeated()
    {
        var (hostId, host) = await NewUserAsync();
        var recordId = await CreatePlayRecordAsync(host);

        foreach (var body in new object[] { new { displayName = "Ospite" }, new { userId = hostId, displayName = "Io" } })
        {
            var response = await SendAsync(host, HttpMethod.Post, $"/api/v1/play-records/{recordId}/players", body);
            response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        }

        (await ReadAsync(db => db.RecordPlayers.Where(p => p.PlayRecordId == recordId)
                .Select(p => new { p.UserId, p.DisplayName }).ToListAsync()))
            .Should().Contain(new[] { new { UserId = (Guid?)null, DisplayName = "Ospite" }, new { UserId = (Guid?)hostId, DisplayName = "Io" } });
    }

    // ---- POST /game-sessions ----

    [Theory(DisplayName = "#5338: a new game session with a participant linked to someone else is refused, and not created")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GameSession_WithAParticipantLinkedToSomeoneElse_IsRefused_AndNotCreated(bool theIdHasAnAccount)
    {
        var (hostId, host) = await NewUserAsync();
        var linked = await SomeoneElseAsync(theIdHasAnAccount);
        var gameId = await KbReadyGameAsync(hostId);

        var response = await SendAsync(host, HttpMethod.Post, "/api/v1/game-sessions", new
        {
            gameId,
            sessionType = "Generic",
            participants = new object[]
            {
                new { displayName = "Host", isOwner = true },
                new { displayName = "Ospite" },
                new { displayName = "Marta", userId = linked },
            },
        });

        await ShouldBeRefusedAsync(response);
        (await ReadAsync(db => db.SessionTrackingSessions.CountAsync(s => s.UserId == hostId))).Should().Be(0);
    }

    [Fact(DisplayName = "#5338: a new game session with a guest and a seat linked to the caller is created")]
    public async Task GameSession_WithAGuestAndASeatLinkedToTheCaller_IsCreated()
    {
        var (hostId, host) = await NewUserAsync();
        var gameId = await KbReadyGameAsync(hostId);

        var sessionId = await CreateGameSessionAsync(host, gameId, new object[]
        {
            new { displayName = "Host", isOwner = true, userId = hostId },
            new { displayName = "Ospite" },
            new { displayName = "Io", userId = hostId },
        });

        (await ReadAsync(db => db.SessionTrackingParticipants.Where(p => p.SessionId == sessionId && !p.IsOwner)
                .Select(p => new { p.UserId, p.DisplayName }).ToListAsync()))
            .Should().BeEquivalentTo(new[] { new { UserId = (Guid?)null, DisplayName = "Ospite" }, new { UserId = (Guid?)hostId, DisplayName = "Io" } });
    }

    [Fact(DisplayName = "#5338: the owner's seat of a new game session is the caller, whatever account its entry names")]
    public async Task GameSession_TheOwnersSeatIsTheCaller_WhateverAccountItsEntryNames()
    {
        var (hostId, host) = await NewUserAsync();
        var (victimId, _) = await NewUserAsync();

        var sessionId = await CreateGameSessionAsync(host, await KbReadyGameAsync(hostId),
            new object[] { new { displayName = "Host", isOwner = true, userId = victimId } });

        (await ReadAsync(db => db.SessionTrackingParticipants.Where(p => p.SessionId == sessionId)
                .Select(p => p.UserId).ToListAsync()))
            .Should().Equal((Guid?)hostId);
    }

    // ---- POST /game-sessions/{sessionId}/participants ----

    [Theory(DisplayName = "#5338: a participant linked to someone else is refused, and not added")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GameSessionParticipant_LinkedToSomeoneElse_IsRefused_AndNotAdded(bool theIdHasAnAccount)
    {
        var (hostId, host) = await NewUserAsync();
        var linked = await SomeoneElseAsync(theIdHasAnAccount);
        var sessionId = await CreateGameSessionAsync(host, await KbReadyGameAsync(hostId),
            new object[] { new { displayName = "Host", isOwner = true } });

        var response = await SendAsync(host, HttpMethod.Post, $"/api/v1/game-sessions/{sessionId}/participants",
            new { sessionId, displayName = "Marta", userId = linked });

        await ShouldBeRefusedAsync(response);
        (await ReadAsync(db => db.SessionTrackingParticipants.CountAsync(p => p.SessionId == sessionId && p.DisplayName == "Marta")))
            .Should().Be(0);
    }

    [Fact(DisplayName = "#5338: a participant without an account, or linked to the caller, is added")]
    public async Task GameSessionParticipant_AsAGuestOrAsTheCaller_IsAdded()
    {
        var (hostId, host) = await NewUserAsync();
        var sessionId = await CreateGameSessionAsync(host, await KbReadyGameAsync(hostId),
            new object[] { new { displayName = "Host", isOwner = true } });

        foreach (var body in new object[] { new { sessionId, displayName = "Ospite" }, new { sessionId, displayName = "Io", userId = hostId } })
        {
            var response = await SendAsync(host, HttpMethod.Post, $"/api/v1/game-sessions/{sessionId}/participants", body);
            response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        }

        (await ReadAsync(db => db.SessionTrackingParticipants.Where(p => p.SessionId == sessionId && !p.IsOwner)
                .Select(p => new { p.UserId, p.DisplayName }).ToListAsync()))
            .Should().BeEquivalentTo(new[] { new { UserId = (Guid?)null, DisplayName = "Ospite" }, new { UserId = (Guid?)hostId, DisplayName = "Io" } });
    }

    // ---- POST /gamebook/campaigns ----

    [Theory(DisplayName = "#5338: a campaign with a participant linked to someone else is refused, and not created")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Campaign_WithAParticipantLinkedToSomeoneElse_IsRefused_AndNotCreated(bool theIdHasAnAccount)
    {
        var (hostId, host) = await NewUserAsync();
        var linked = await SomeoneElseAsync(theIdHasAnAccount);
        var gameId = await GameAsync();

        var response = await SendAsync(host, HttpMethod.Post, "/api/v1/gamebook/campaigns", new
        {
            gameId,
            title = "La campagna",
            participants = new[]
            {
                new { userId = (Guid?)null, displayName = "Ospite", isOwner = false },
                new { userId = (Guid?)linked, displayName = "Marta", isOwner = false },
            },
        });

        await ShouldBeRefusedAsync(response);
        (await ReadAsync(db => db.GamebookCampaignSessions.CountAsync(c => c.OwnerUserId == hostId))).Should().Be(0);
        (await ReadAsync(db => db.SessionTrackingSessions.CountAsync(s => s.UserId == hostId))).Should().Be(0);
    }

    [Fact(DisplayName = "#5338: a campaign with a guest and a seat linked to the caller is created")]
    public async Task Campaign_WithAGuestAndASeatLinkedToTheCaller_IsCreated()
    {
        var (hostId, host) = await NewUserAsync();
        var gameId = await GameAsync();

        var response = await SendAsync(host, HttpMethod.Post, "/api/v1/gamebook/campaigns", new
        {
            gameId,
            title = "La campagna",
            participants = new[]
            {
                new { userId = (Guid?)null, displayName = "Ospite", isOwner = false },
                new { userId = (Guid?)hostId, displayName = "Io", isOwner = false },
            },
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        (await ReadAsync(db => db.SessionTrackingParticipants
                .Where(p => p.Session!.UserId == hostId && !p.IsOwner)
                .Select(p => new { p.UserId, p.DisplayName }).ToListAsync()))
            .Should().BeEquivalentTo(new[] { new { UserId = (Guid?)null, DisplayName = "Ospite" }, new { UserId = (Guid?)hostId, DisplayName = "Io" } });
    }

    [Fact(DisplayName = "#5338: the owner's seat of a new campaign is the caller, whatever account its entry names")]
    public async Task Campaign_TheOwnersSeatIsTheCaller_WhateverAccountItsEntryNames()
    {
        var (hostId, host) = await NewUserAsync();
        var (victimId, _) = await NewUserAsync();

        var response = await SendAsync(host, HttpMethod.Post, "/api/v1/gamebook/campaigns", new
        {
            gameId = await GameAsync(),
            title = "La campagna",
            participants = new[] { new { userId = (Guid?)victimId, displayName = "Marta", isOwner = true } },
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        (await ReadAsync(db => db.SessionTrackingParticipants.Where(p => p.Session!.UserId == hostId)
                .Select(p => p.UserId).ToListAsync()))
            .Should().Equal((Guid?)hostId);
    }

    // ---- GET /live-sessions/{sessionId}/participants ----

    [Fact(DisplayName = "#5338: the host, an account seated at the game and who joined it read its participants")]
    public async Task LiveParticipants_AreReadByTheHost_ASeatedAccount_AndWhoJoined()
    {
        var live = await LiveSessionAsync();

        foreach (var reader in new[] { live.Host, live.Seated, live.Joiner })
        {
            var response = await SendAsync(reader, HttpMethod.Get, $"/api/v1/live-sessions/{live.Id}/participants");
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            (await response.Content.ReadAsStringAsync()).Should().Contain(live.JoinerId.ToString());
        }
    }

    [Fact(DisplayName = "#5338: a stranger, a seat removed from the game and an unknown game get a 404")]
    public async Task LiveParticipants_AreNotFound_ForAStranger_ARemovedSeat_AndAnUnknownGame()
    {
        var live = await LiveSessionAsync();
        var (_, stranger) = await NewUserAsync();

        foreach (var (reader, sessionId) in new[] { (stranger, live.Id), (live.Removed, live.Id), (live.Host, Guid.NewGuid()) })
        {
            var response = await SendAsync(reader, HttpMethod.Get, $"/api/v1/live-sessions/{sessionId}/participants");
            response.StatusCode.Should().Be(HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync());
        }
    }

    // ---- helpers ----

    private sealed record LiveSession(Guid Id, string Host, string Seated, string Removed, string Joiner, Guid JoinerId);

    /// <summary>A live game with a seated account, a seat removed from the table and a participant who joined it.</summary>
    private async Task<LiveSession> LiveSessionAsync()
    {
        var (_, host) = await NewUserAsync();
        var (seatedId, seated) = await NewUserAsync();
        var (removedId, removed) = await NewUserAsync();
        var (joinerId, joiner) = await NewUserAsync();

        var created = await SendAsync(host, HttpMethod.Post, "/api/v1/live-sessions", new { gameName = "Catan" });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var sessionId = await created.Content.ReadFromJsonAsync<Guid>();

        Guid removedSeat = Guid.Empty;
        foreach (var (name, userId, token, color) in new[] { ("Seduta", seatedId, seated, "Red"), ("Tolto", removedId, removed, "Blue") })
        {
            await MakeFindableAsync(userId); // #5447: a seat is proposed only to an account the host can find
            var added = await SendAsync(host, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/players",
                new { displayName = name, color, userId });
            added.StatusCode.Should().Be(HttpStatusCode.Created, await added.Content.ReadAsStringAsync());
            removedSeat = await added.Content.ReadFromJsonAsync<Guid>();

            // #5368: another account is a proposal until it accepts; only then is the seat theirs.
            var accepted = await SendAsync(token, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/seat-proposal/accept");
            accepted.StatusCode.Should().Be(HttpStatusCode.NoContent, await accepted.Content.ReadAsStringAsync());
        }

        var gone = await SendAsync(host, HttpMethod.Delete, $"/api/v1/live-sessions/{sessionId}/players/{removedSeat}");
        gone.IsSuccessStatusCode.Should().BeTrue(await gone.Content.ReadAsStringAsync());

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            db.SessionParticipants.Add(new SessionParticipantEntity
            {
                Id = Guid.NewGuid(),
                SessionId = sessionId,
                UserId = joinerId,
                Role = "Player",
                ConnectionToken = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(), // unique per table
                JoinedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        return new LiveSession(sessionId, host, seated, removed, joiner, joinerId);
    }

    private async Task<Guid> CreatePlayRecordAsync(string token)
    {
        var response = await SendAsync(token, HttpMethod.Post, "/api/v1/play-records",
            new { gameName = "Catan", sessionDate = DateTime.UtcNow, visibility = "Private" });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<Guid>();
    }

    private async Task<Guid> CreateGameSessionAsync(string token, Guid gameId, object[] participants)
    {
        var response = await SendAsync(token, HttpMethod.Post, "/api/v1/game-sessions",
            new { gameId, sessionType = "Generic", participants });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("sessionId").GetGuid();
    }

    private static async Task ShouldBeRefusedAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, body);
        body.Should().Contain(Refused);
    }

    /// <summary>The id of another account, or an id no account has: the answer must not tell them apart.</summary>
    private async Task<Guid> SomeoneElseAsync(bool theIdHasAnAccount) =>
        theIdHasAnAccount ? (await NewUserAsync()).Id : Guid.NewGuid();

    private async Task MakeFindableAsync(Guid userId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await TestSessionHelper.MakeFindableByNameAsync(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>(), userId);
    }

    private async Task<(Guid Id, string Token)> NewUserAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await TestSessionHelper.CreateUserSessionAsync(db);
    }

    private async Task<Guid> GameAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await TestSessionHelper.SeedSharedGameAsync(db, $"Seat link {Guid.NewGuid():N}");
    }

    /// <summary>A game whose KB is ready, so the KB-readiness gate of <c>POST /game-sessions</c> lets the creation through.</summary>
    private async Task<Guid> KbReadyGameAsync(Guid uploaderId)
    {
        var gameId = await GameAsync();
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var pdfId = Guid.NewGuid();
        db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = gameId,
            FileName = "rulebook.pdf",
            FilePath = "/uploads/rulebook.pdf",
            FileSizeBytes = 1024,
            UploadedByUserId = uploaderId,
            UploadedAt = DateTime.UtcNow,
            ProcessingState = "Ready",
            IsActiveForRag = true,
        });
        db.VectorDocuments.Add(new VectorDocumentEntity
        {
            Id = Guid.NewGuid(),
            PdfDocumentId = pdfId,
            SharedGameId = gameId,
            IndexingStatus = "completed",
            ChunkCount = 1,
            IndexedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
        return gameId;
    }

    private async Task<T> ReadAsync<T>(Func<MeepleAiDbContext, Task<T>> read)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>());
    }

    private async Task<HttpResponseMessage> SendAsync(string token, HttpMethod method, string uri, object? body = null)
    {
        var client = _factory.CreateClient();
        var request = body is null
            ? TestSessionHelper.CreateAuthenticatedRequest(method, uri, token)
            : TestSessionHelper.CreateAuthenticatedRequest(method, uri, token, body);
        return await client.SendAsync(request);
    }
}
