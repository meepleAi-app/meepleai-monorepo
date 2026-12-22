using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.BoundedContexts.DocumentProcessing.Application.Services;
using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.EntityRelationships.Domain.Aggregates;
using Api.BoundedContexts.EntityRelationships.Domain.Enums;
using Api.BoundedContexts.SharedGameCatalog.Domain.Enums;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.Authentication;
using Api.Infrastructure.Entities.DocumentProcessing;
using Api.Infrastructure.Entities.GameManagement;
using Api.Infrastructure.Entities.SessionTracking;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.SystemConfiguration;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Services.Pdf;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Api.Tests.BoundedContexts.Authentication.Endpoints;

/// <summary>La fixture di <see cref="AccountDeletionForeignKeysEndpointTests"/>: host per classe, database per test.</summary>
public sealed class AccountDeletionHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "account_delete");

/// <summary>
/// #5369: cancellare un account, da sé (<c>DELETE /users/me</c>) o dal pannello admin
/// (<c>DELETE /admin/users/{id}</c>), si fermava sulle chiavi esterne <c>RESTRICT</c> verso <c>users</c>: bastava aver
/// creato una partita. Qui un utente ha una riga di ogni tipo che quelle chiavi proteggevano, e i due percorsi devono
/// riuscire lasciando a ciascuna riga la sorte decisa il 2026-12-21.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Restano per gli altri, con l'autore <c>NULL</c>: partita live, play record, sessione di tracciamento e
/// partecipazioni, commenti alle rule spec. Gli altri giocatori le leggono ancora dalle rotte di lettura.</item>
/// <item>Si cancellano: chat con l'agente, upload di foto, job, link di condivisione, inviti, collezioni di documenti,
/// e per cascata dal gioco privato le scelte di migrazione delle proposte.</item>
/// <item>Restano anonimizzate le tracce amministrative: prompt, configurazioni, sync del catalogo, coda di enrichment,
/// ricalcolo delle meccaniche, override dei rate limit.</item>
/// <item>PDF: i privati se ne vanno con passaggi, documento vettoriale e file; quelli del catalogo restano, scollegati
/// dall'uploader, finché un altro utente li usa (#4638, decisione (a)), altrimenti se ne vanno anche loro.</item>
/// <item>#5515: le colonne che restavano con l'id dell'utente senza una chiave verso <c>users</c> ne hanno una: una riga
/// sua se ne va (CASCADE), una traccia che resta agli altri o all'amministrazione resta senza di lui (SET NULL). I file
/// dei suoi lotti di foto se ne vanno con le righe; dal pannello admin, dopo il commit.</item>
/// </list>
/// Quando la cancellazione fallisce, il messaggio dice quale vincolo l'ha fermata: lo ricava un <c>DELETE</c> della riga
/// dell'utente in una transazione annullata.
/// </remarks>
[Collection("Integration-GroupB")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5369")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionForeignKeysEndpointTests
    : IClassFixture<AccountDeletionHostFixture>, IAsyncLifetime
{
    private readonly AccountDeletionHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;

    public AccountDeletionForeignKeysEndpointTests(AccountDeletionHostFixture hostFixture)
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

    [Fact(DisplayName = "#5369: deleting one's own account keeps the others' games and removes what was only theirs")]
    public async Task DeleteOwnAccount_KeepsTheOthersGames_AndRemovesWhatWasOnlyTheirs()
    {
        var world = await SeedWorldAsync();

        var response = await SendAsync(world.DepartingToken, HttpMethod.Delete, "/api/v1/users/me");

        await ShouldHaveDeletedAsync(response, world.DepartingId);
        await ShouldBeLeftAsDecidedAsync(world);
    }

    [Fact(DisplayName = "#5369: an admin deleting an account keeps the others' games and removes what was only theirs")]
    public async Task AdminDeletesTheAccount_KeepsTheOthersGames_AndRemovesWhatWasOnlyTheirs()
    {
        var world = await SeedWorldAsync();
        var (_, adminToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));

        var response = await SendAsync(adminToken, HttpMethod.Delete, $"/api/v1/admin/users/{world.DepartingId}");

        await ShouldHaveDeletedAsync(response, world.DepartingId);
        await ShouldBeLeftAsDecidedAsync(world);
    }

    /// <summary>
    /// #5515: dal pannello admin la cancellazione sta in una transazione, e i file dei lotti di foto si cancellano dopo il
    /// suo commit. Se la riga dell'utente non se ne va, la transazione si annulla e i file restano con le righe.
    /// </summary>
    [Fact(DisplayName = "#5515: an admin deletion that rolls back leaves the photo batch and its files")]
    public async Task AdminDeletionThatRollsBack_LeavesThePhotoBatchAndItsFiles()
    {
        var world = await SeedWorldAsync();
        var (_, adminToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        await RefuseTheDeletionOfTheUserRowAsync(world.DepartingId);

        var response = await SendAsync(adminToken, HttpMethod.Delete, $"/api/v1/admin/users/{world.DepartingId}");

        response.IsSuccessStatusCode.Should().BeFalse("the users row was refused: " + await response.Content.ReadAsStringAsync(Ct));
        (await ReadAsync(db => db.Users.AnyAsync(u => u.Id == world.DepartingId, Ct))).Should().BeTrue("the transaction rolled back");
        (await ReadAsync(db => db.PhotoBatchUploads.IgnoreQueryFilters().AnyAsync(b => b.Id == world.PhotoBatchId, Ct)))
            .Should().BeTrue("the batch row was deleted in the transaction that rolled back");
        (await PhotoPageExistsAsync(world.PhotoGameId, world.PhotoPageFileId))
            .Should().BeTrue("the file waits for a commit that did not come");
    }

    /// <summary>
    /// Lo schema vero, migrato: nessuna chiave esterna <c>RESTRICT</c> o <c>NO ACTION</c> punta a <c>users</c>, né a una
    /// tabella che una cascata da <c>users</c> raggiunge. Vede anche ciò che il modello EF non descrive (un vincolo scritto
    /// in SQL in una migrazione), che il test di architettura non può vedere.
    /// </summary>
    [Fact(DisplayName = "#5369: no RESTRICT or NO ACTION foreign key stops the cascade that starts from users")]
    public async Task TheMigratedSchema_HasNoForeignKeyThatStopsTheCascadeFromUsers()
    {
        const string sql = """
            WITH RECURSIVE reached(tbl) AS (
                SELECT 'users'::regclass
                UNION
                SELECT c.conrelid FROM pg_constraint c JOIN reached r ON c.confrelid = r.tbl
                WHERE c.contype = 'f' AND c.confdeltype = 'c'
            )
            SELECT c.conname || ' (' || c.conrelid::regclass::text || ' -> ' || c.confrelid::regclass::text
                   || ', ' || CASE c.confdeltype WHEN 'r' THEN 'RESTRICT' ELSE 'NO ACTION' END || ')'
            FROM pg_constraint c
            WHERE c.contype = 'f' AND c.confdeltype IN ('a', 'r') AND c.confrelid IN (SELECT tbl FROM reached)
            ORDER BY 1
            """;

        var blockers = new List<string>();
        await using var connection = new NpgsqlConnection(_hostFixture.CurrentConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            blockers.Add(reader.GetString(0));
        }

        // Joined: BeEmpty names only the first item of a non-empty collection.
        string.Join(Environment.NewLine, blockers).Should().BeEmpty(
            "a foreign key that refuses the delete of a row the cascade from users reaches makes every account deletion "
            + "fail for whoever has such a row (#5369)");
    }

    // ---- what the account leaves behind ----

    private async Task ShouldBeLeftAsDecidedAsync(World w)
    {
        // 1. Restano per gli altri, con l'autore NULL.
        (await ReadAsync(db => db.LiveGameSessions.Where(s => s.Id == w.LiveSessionId)
            .Select(s => s.CreatedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the live game stays for the players, without its creator");
        (await ReadAsync(db => db.PlayRecords.Where(r => r.Id == w.PlayRecordId)
            .Select(r => r.CreatedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the play record stays for the players, without its creator");
        (await ReadAsync(db => db.SessionTrackingSessions.IgnoreQueryFilters().Where(s => s.Id == w.TrackingSessionId)
            .Select(s => s.UserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the tracking session stays for the participants, without its owner");
        (await ReadAsync(db => db.SessionTrackingParticipants.Where(p => p.SessionId == w.TrackingSessionId)
            .Select(p => p.UserId).ToListAsync(Ct)))
            .Should().BeEquivalentTo(new Guid?[] { null, w.OtherId },
                "the departing user's seat stays as a seat without an account; the other player's seat is untouched");
        (await ReadAsync(db => db.RuleSpecComments.Where(c => c.Id == w.RuleCommentId)
            .Select(c => c.UserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "a comment on a rule spec stays, without its author");

        // ...e gli altri le leggono ancora dalle rotte di lettura, non solo nel database.
        var live = await ReadJsonAsync(w.OtherToken, $"/api/v1/live-sessions/{w.LiveSessionId}");
        live.GetProperty("createdByUserId").ValueKind.Should().Be(JsonValueKind.Null);
        live.GetProperty("players").EnumerateArray()
            .Select(p => p.GetProperty("userId").GetString())
            .Should().Contain(w.OtherId.ToString());
        var record = await ReadJsonAsync(w.OtherToken, $"/api/v1/play-records/{w.PlayRecordId}");
        record.GetProperty("createdByUserId").ValueKind.Should().Be(JsonValueKind.Null);
        await ReadJsonAsync(w.OtherToken, $"/api/v1/game-sessions/{w.TrackingSessionId}");

        // 2. Dati privati: se ne vanno.
        (await ReadAsync(db => db.AgentSessions.AnyAsync(a => a.Id == w.AgentSessionId, Ct))).Should().BeFalse("the chat with the agent was private");
        (await ReadAsync(db => db.PhotoBatchUploads.AnyAsync(b => b.Id == w.PhotoBatchId, Ct))).Should().BeFalse("the photo upload was private");
        (await ReadAsync(db => db.ProcessingJobs.AnyAsync(j => j.Id == w.ProcessingJobId, Ct))).Should().BeFalse("the job was private");
        (await ReadAsync(db => db.ShareLinks.AnyAsync(l => l.Id == w.ShareLinkId, Ct))).Should().BeFalse("the share link was private");
        (await ReadAsync(db => db.InvitationTokens.AnyAsync(i => i.Id == w.InvitationId, Ct))).Should().BeFalse("the invitation was private");
        (await ReadAsync(db => db.DocumentCollections.AnyAsync(c => c.Id == w.DocumentCollectionId, Ct))).Should().BeFalse("the document collection was private");
        (await ReadAsync(db => db.ProposalMigrations.AnyAsync(m => m.Id == w.ProposalMigrationId, Ct))).Should().BeFalse("the migration choice belonged to the private game");
        (await ReadAsync(db => db.PrivateGames.IgnoreQueryFilters().AnyAsync(g => g.Id == w.PrivateGameId, Ct))).Should().BeFalse();

        // 3. Tracce amministrative: restano, anonimizzate.
        (await ReadAsync(db => db.PromptTemplates.Where(t => t.Id == w.PromptTemplateId).Select(t => t.CreatedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null });
        (await ReadAsync(db => db.PromptVersions.Where(v => v.Id == w.PromptVersionId).Select(v => v.CreatedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null });
        (await ReadAsync(db => db.PromptAuditLogs.Where(l => l.Id == w.PromptAuditLogId).Select(l => l.ChangedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null });
        (await ReadAsync(db => db.SystemConfigurations.Where(c => c.Id == w.SystemConfigurationId)
            .Select(c => new { Created = c.CreatedByUserId, c.UpdatedByUserId }).ToListAsync(Ct)))
            .Should().BeEquivalentTo(new[] { new { Created = (Guid?)null, UpdatedByUserId = (Guid?)null } });
        (await ReadAsync(db => db.CatalogSyncRuns.Where(r => r.Id == w.CatalogSyncRunId).Select(r => r.TriggeredByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null });
        (await ReadAsync(db => db.EnrichmentQueueEntries.Where(e => e.Id == w.EnrichmentEntryId).Select(e => e.QueuedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null });
        (await ReadAsync(db => db.MechanicRecalcJobs.Where(j => j.Id == w.MechanicRecalcJobId).Select(j => j.TriggeredByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null });
        (await ReadAsync(db => db.UserRateLimitOverrides.Where(o => o.Id == w.RateLimitOverrideId)
            .Select(o => new { Admin = o.CreatedByAdminId, o.UserId }).ToListAsync(Ct)))
            .Should().BeEquivalentTo(new[] { new { Admin = (Guid?)null, UserId = w.OtherId } },
                "the override of another user stays, without the admin who wrote it");

        // 4. PDF.
        await ShouldBeGoneAsync(w.PrivateGamePdf, "a private game's PDF is private");
        await ShouldBeGoneAsync(w.OwnCatalogUploadPdf, "a user's own upload on a catalog game stays private until they contribute it");
        await ShouldBeGoneAsync(w.UnusedCatalogPdf, "a catalog PDF that no other user uses has nobody left to keep it");
        await ShouldStayUnlinkedAsync(w.ReusedCatalogPdf, "another user reused it for the same catalog game (#4638, decision (a))");
        await ShouldStayUnlinkedAsync(w.AnsweringCatalogPdf, "it answers another user who declared to own its catalog game");
        (await ReadAsync(db => db.EntityLinks.AnyAsync(l => l.Id == w.OtherUsersReuseLinkId, Ct)))
            .Should().BeTrue("the other user's own link to the reused PDF is theirs");

        // 5. #5515: le colonne senza chiave che restavano con il suo id. Una riga per categoria della 1/3.
        (await ReadAsync(db => db.UserAiConsents.AnyAsync(c => c.Id == w.AiConsentId, Ct)))
            .Should().BeFalse("the consent was the user's: CASCADE");
        (await ReadAsync(db => db.SessionTrackingSessions.IgnoreQueryFilters().Where(s => s.Id == w.TrackingSessionId)
            .Select(s => s.UpdatedBy).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the tracking session stays for the others, without who last changed it: SET NULL");
        (await ReadAsync(db => db.PromptVersions.Where(v => v.Id == w.PromptVersionId)
            .Select(v => v.ActivatedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the trail of an admin tool stays, without the admin: SET NULL");

        // 6. #5515: i file del suo lotto di foto, che la cascata da users lasciava nello storage.
        (await PhotoPageExistsAsync(w.PhotoGameId, w.PhotoPageFileId)).Should().BeFalse("the page of the user's batch goes with it");
        (await ReadAsync(db => db.PhotoBatchUploads.IgnoreQueryFilters().AnyAsync(b => b.Id == w.OtherPhotoBatchId, Ct)))
            .Should().BeTrue("another user's batch of the same game is theirs");
        (await PhotoPageExistsAsync(w.PhotoGameId, w.OtherPhotoPageFileId))
            .Should().BeTrue("the page of another user's batch, in the same folder, is theirs");
    }

    private async Task ShouldBeGoneAsync(StoredPdf pdf, string because)
    {
        (await ReadAsync(db => db.PdfDocuments.AnyAsync(p => p.Id == pdf.Id, Ct))).Should().BeFalse(because);
        (await ReadAsync(db => db.TextChunks.AnyAsync(c => c.PdfDocumentId == pdf.Id, Ct))).Should().BeFalse("its passages go with it");
        (await ReadAsync(db => db.VectorDocuments.AnyAsync(v => v.PdfDocumentId == pdf.Id, Ct))).Should().BeFalse("its index goes with it");
        (await FileExistsAsync(pdf)).Should().BeFalse("its file goes with it");
    }

    private async Task ShouldStayUnlinkedAsync(StoredPdf pdf, string because)
    {
        (await ReadAsync(db => db.PdfDocuments.Where(p => p.Id == pdf.Id).Select(p => p.UploadedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, because);
        (await ReadAsync(db => db.TextChunks.AnyAsync(c => c.PdfDocumentId == pdf.Id, Ct))).Should().BeTrue("its passages stay with it");
        (await FileExistsAsync(pdf)).Should().BeTrue("its file stays with it");
    }

    // ---- the account ----

    private sealed record StoredPdf(Guid Id, string FilePath);

    private sealed record World(
        Guid DepartingId,
        string DepartingToken,
        Guid OtherId,
        string OtherToken,
        Guid LiveSessionId,
        Guid PlayRecordId,
        Guid TrackingSessionId,
        Guid RuleCommentId,
        Guid AgentSessionId,
        Guid PhotoBatchId,
        Guid ProcessingJobId,
        Guid ShareLinkId,
        Guid InvitationId,
        Guid DocumentCollectionId,
        Guid PrivateGameId,
        Guid ProposalMigrationId,
        Guid PromptTemplateId,
        Guid PromptVersionId,
        Guid PromptAuditLogId,
        Guid SystemConfigurationId,
        Guid CatalogSyncRunId,
        Guid EnrichmentEntryId,
        Guid MechanicRecalcJobId,
        Guid RateLimitOverrideId,
        StoredPdf PrivateGamePdf,
        StoredPdf OwnCatalogUploadPdf,
        StoredPdf UnusedCatalogPdf,
        StoredPdf ReusedCatalogPdf,
        StoredPdf AnsweringCatalogPdf,
        Guid OtherUsersReuseLinkId,
        Guid AiConsentId,
        Guid PhotoGameId,
        string PhotoPageFileId,
        Guid OtherPhotoBatchId,
        string OtherPhotoPageFileId);

    /// <summary>
    /// The departing user U and another player V. What a player creates goes through the routes (live game with V seated,
    /// play record, tracking session); V's seats on the play record and on the tracking session, and everything else, are
    /// rows written as the flows that produce them write them.
    /// </summary>
    private async Task<World> SeedWorldAsync()
    {
        var (departingId, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (otherId, otherToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        // #5447: a seat is proposed only to an account the host can find by name.
        await WithDbAsync(async db => { await TestSessionHelper.MakeFindableByNameAsync(db, otherId); return 0; });
        var (staffId, _) = await WithDbAsync(db => TestSessionHelper.CreateEditorSessionAsync(db));

        // A live game created by U, with V seated.
        var created = await SendAsync(departingToken, HttpMethod.Post, "/api/v1/live-sessions", new { gameName = "Catan" });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var liveSessionId = await created.Content.ReadFromJsonAsync<Guid>(Ct);
        var seated = await SendAsync(departingToken, HttpMethod.Post, $"/api/v1/live-sessions/{liveSessionId}/players",
            new { displayName = "Vera", color = "Red", userId = otherId });
        seated.StatusCode.Should().Be(HttpStatusCode.Created, await seated.Content.ReadAsStringAsync());
        // #5368: V's seat is a proposal until V accepts it.
        var accepted = await SendAsync(otherToken, HttpMethod.Post, $"/api/v1/live-sessions/{liveSessionId}/seat-proposal/accept");
        accepted.StatusCode.Should().Be(HttpStatusCode.NoContent, await accepted.Content.ReadAsStringAsync());

        // A play record created by U. V's seat is the one the completion of a live game writes.
        var recordResponse = await SendAsync(departingToken, HttpMethod.Post, "/api/v1/play-records",
            new { gameName = "Catan", sessionDate = DateTime.UtcNow, visibility = "Private" });
        recordResponse.StatusCode.Should().Be(HttpStatusCode.Created, await recordResponse.Content.ReadAsStringAsync());
        var playRecordId = await recordResponse.Content.ReadFromJsonAsync<Guid>(Ct);

        // A tracking session owned by U, on a catalog game whose KB is ready (a public PDF of the staff).
        var trackedGameId = await WithDbAsync(db => TestSessionHelper.SeedSharedGameAsync(db, $"Tracked {Guid.NewGuid():N}"));
        await SeedPdfAsync(staffId, trackedGameId, privateGameId: null, isPublic: true);
        var sessionResponse = await SendAsync(departingToken, HttpMethod.Post, "/api/v1/game-sessions", new
        {
            gameId = trackedGameId,
            sessionType = "Generic",
            participants = new object[] { new { displayName = "Host", isOwner = true } },
        });
        sessionResponse.StatusCode.Should().Be(HttpStatusCode.Created, await sessionResponse.Content.ReadAsStringAsync());
        using var sessionJson = JsonDocument.Parse(await sessionResponse.Content.ReadAsStringAsync(Ct));
        var trackingSessionId = sessionJson.RootElement.GetProperty("sessionId").GetGuid();

        var catalogGameId = await WithDbAsync(db => TestSessionHelper.SeedSharedGameAsync(db, $"Catalog {Guid.NewGuid():N}"));
        var reusedGameId = await WithDbAsync(db => TestSessionHelper.SeedSharedGameAsync(db, $"Reused {Guid.NewGuid():N}"));
        var answeringGameId = await WithDbAsync(db => TestSessionHelper.SeedSharedGameAsync(db, $"Answering {Guid.NewGuid():N}"));
        var unusedGameId = await WithDbAsync(db => TestSessionHelper.SeedSharedGameAsync(db, $"Unused {Guid.NewGuid():N}"));

        var privateGameId = Guid.NewGuid();
        await WithDbAsync(async db =>
        {
            db.PrivateGames.Add(new PrivateGameEntity
            {
                Id = privateGameId,
                OwnerId = departingId,
                Title = "Il gioco di casa",
                MinPlayers = 2,
                MaxPlayers = 4,
                Source = PrivateGameSource.Manual,
            });
            await db.SaveChangesAsync(Ct);
            return 0;
        });

        // PDFs: a private game's, an own upload on a catalog game, a catalog PDF another user reused, one that answers
        // another user who declared to own its game, and one nobody else uses.
        var privateGamePdf = await SeedPdfAsync(departingId, sharedGameId: null, privateGameId, isPublic: false);
        var ownCatalogUploadPdf = await SeedPdfAsync(departingId, catalogGameId, privateGameId: null, isPublic: false);
        var reusedCatalogPdf = await SeedPdfAsync(departingId, reusedGameId, privateGameId: null, isPublic: true);
        var answeringCatalogPdf = await SeedPdfAsync(departingId, answeringGameId, privateGameId: null, isPublic: true);
        var unusedCatalogPdf = await SeedPdfAsync(departingId, unusedGameId, privateGameId: null, isPublic: true);
        await WithDbAsync(async db =>
        {
            await TestSessionHelper.SeedOwnedLibraryGameAsync(db, otherId, answeringGameId);
            return 0;
        });

        var ids = await WithDbAsync(async db =>
        {
            // V's seats.
            db.RecordPlayers.Add(new RecordPlayerEntity { PlayRecordId = playRecordId, UserId = otherId, DisplayName = "Vera" });
            db.SessionTrackingParticipants.Add(new ParticipantEntity
            {
                Id = Guid.NewGuid(),
                SessionId = trackingSessionId,
                UserId = otherId,
                DisplayName = "Vera",
                JoinOrder = 2,
                CreatedAt = DateTime.UtcNow,
            });

            // The upload links (each uploader's own) and V's link from the same catalog game, as the reuse writes it.
            foreach (var (gameId, kind, pdf) in new[]
                     {
                         (privateGameId, MeepleEntityType.Game, privateGamePdf),
                         (catalogGameId, MeepleEntityType.Game, ownCatalogUploadPdf),
                         (reusedGameId, MeepleEntityType.Game, reusedCatalogPdf),
                         (answeringGameId, MeepleEntityType.Game, answeringCatalogPdf),
                         (unusedGameId, MeepleEntityType.Game, unusedCatalogPdf),
                     })
            {
                db.EntityLinks.Add(EntityLink.Create(kind, gameId, MeepleEntityType.KbCard, pdf.Id,
                    EntityLinkType.RelatedTo, EntityLinkScope.User, departingId));
            }

            var reuse = EntityLink.Create(MeepleEntityType.Game, reusedGameId, MeepleEntityType.KbCard, reusedCatalogPdf.Id,
                EntityLinkType.RelatedTo, EntityLinkScope.User, otherId);
            db.EntityLinks.Add(reuse);

            var ruleComment = new RuleSpecCommentEntity
            {
                GameId = catalogGameId,
                Version = "1.0",
                UserId = departingId,
                CommentText = "Il ladro si muove prima",
            };
            db.RuleSpecComments.Add(ruleComment);

            var gameSession = new GameSessionEntity { GameId = catalogGameId, CreatedByUserId = departingId };
            db.GameSessions.Add(gameSession);
            var agentSession = new AgentSessionEntity
            {
                AgentDefinitionId = Guid.NewGuid(),
                GameSessionId = gameSession.Id,
                UserId = departingId,
                GameId = catalogGameId,
            };
            db.AgentSessions.Add(agentSession);

            var photoBatch = PhotoBatchUpload.Create(departingId, catalogGameId, "it", totalPages: 1);
            db.PhotoBatchUploads.Add(photoBatch);
            var otherPhotoBatch = PhotoBatchUpload.Create(otherId, catalogGameId, "it", totalPages: 1);
            db.PhotoBatchUploads.Add(otherPhotoBatch);

            // #5515: a row of each category the account deletion now treats with a key.
            var aiConsent = Api.BoundedContexts.Administration.Domain.Entities.UserAiConsent.Create(
                departingId, consentedToAiProcessing: true, consentedToExternalProviders: false, consentVersion: "1.0");
            db.UserAiConsents.Add(aiConsent);

            // The job of a PDF that stays: what goes with the account is the job, not the PDF.
            var job = new ProcessingJobEntity
            {
                PdfDocumentId = reusedCatalogPdf.Id,
                UserId = departingId,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.ProcessingJobs.Add(job);

            var thread = new ChatThreadEntity { UserId = departingId, GameId = catalogGameId };
            db.ChatThreads.Add(thread);
            var shareLink = new ShareLinkEntity
            {
                Id = Guid.NewGuid(),
                ThreadId = thread.Id,
                CreatorId = departingId,
                Role = ShareLinkRole.View,
                ExpiresAt = DateTime.UtcNow.AddDays(7),
                CreatedAt = DateTime.UtcNow,
            };
            db.ShareLinks.Add(shareLink);

            var invitation = new InvitationTokenEntity
            {
                Id = Guid.NewGuid(),
                Email = $"invited-{Guid.NewGuid():N}@meepleai.test",
                Role = "User",
                TokenHash = Guid.NewGuid().ToString("N"),
                InvitedByUserId = departingId,
                ExpiresAt = DateTime.UtcNow.AddDays(7),
                CreatedAt = DateTime.UtcNow,
            };
            db.InvitationTokens.Add(invitation);

            var collection = new DocumentCollectionEntity
            {
                SharedGameId = catalogGameId,
                Name = "La mia raccolta",
                CreatedByUserId = departingId,
            };
            db.DocumentCollections.Add(collection);

            var migration = new ProposalMigrationEntity
            {
                ShareRequestId = Guid.NewGuid(),
                PrivateGameId = privateGameId,
                SharedGameId = catalogGameId,
                UserId = departingId,
                CreatedAt = DateTime.UtcNow,
            };
            db.ProposalMigrations.Add(migration);

            var template = new PromptTemplateEntity
            {
                Id = Guid.NewGuid(),
                Name = $"template-{Guid.NewGuid():N}",
                CreatedByUserId = departingId,
                CreatedBy = null!,
                CreatedAt = DateTime.UtcNow,
            };
            db.PromptTemplates.Add(template);
            var version = new PromptVersionEntity
            {
                Id = Guid.NewGuid(),
                TemplateId = template.Id,
                VersionNumber = 1,
                Content = "Sei un arbitro",
                CreatedByUserId = departingId,
                ActivatedByUserId = departingId,
                CreatedAt = DateTime.UtcNow,
                Template = null!,
                CreatedBy = null!,
            };
            db.PromptVersions.Add(version);
            var auditLog = new PromptAuditLogEntity
            {
                Id = Guid.NewGuid(),
                TemplateId = template.Id,
                VersionId = version.Id,
                Action = "created",
                ChangedByUserId = departingId,
                ChangedAt = DateTime.UtcNow,
                Template = null!,
                ChangedBy = null!,
            };
            db.PromptAuditLogs.Add(auditLog);

            var configuration = new SystemConfigurationEntity
            {
                Key = $"Test:Account:{Guid.NewGuid():N}",
                Value = "on",
                CreatedByUserId = departingId,
                UpdatedByUserId = departingId,
            };
            db.SystemConfigurations.Add(configuration);

            var syncRun = new CatalogSyncRunEntity
            {
                Id = Guid.NewGuid(),
                Provider = CatalogSyncProvider.BggApi,
                Status = CatalogSyncStatus.Success,
                Title = "Sync",
                TriggeredByUserId = departingId,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.CatalogSyncRuns.Add(syncRun);

            var enrichment = new EnrichmentQueueEntryEntity
            {
                Id = Guid.NewGuid(),
                SharedGameId = catalogGameId,
                Priority = EnrichmentPriority.Stale,
                QueuedAt = DateTimeOffset.UtcNow,
                Reason = "test",
                QueuedByUserId = departingId,
            };
            db.EnrichmentQueueEntries.Add(enrichment);

            var recalc = new MechanicRecalcJobEntity
            {
                Id = Guid.NewGuid(),
                Status = RecalcJobStatus.Completed,
                TriggeredByUserId = departingId,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.MechanicRecalcJobs.Add(recalc);

            var rateLimit = new UserRateLimitOverrideEntity
            {
                Id = Guid.NewGuid(),
                UserId = otherId,
                MaxPendingRequests = 5,
                Reason = "test",
                CreatedByAdminId = departingId,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };
            db.UserRateLimitOverrides.Add(rateLimit);

            await db.SaveChangesAsync(Ct);

            // #5515: who last changed the tracking session, as its update handlers write it.
            await db.SessionTrackingSessions.IgnoreQueryFilters()
                .Where(s => s.Id == trackingSessionId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedBy, departingId), Ct);

            return new
            {
                RuleComment = ruleComment.Id,
                Agent = agentSession.Id,
                Photo = photoBatch.Id,
                OtherPhoto = otherPhotoBatch.Id,
                AiConsent = aiConsent.Id,
                Job = job.Id,
                Share = shareLink.Id,
                Invitation = invitation.Id,
                Collection = collection.Id,
                Migration = migration.Id,
                Template = template.Id,
                Version = version.Id,
                AuditLog = auditLog.Id,
                Configuration = configuration.Id,
                SyncRun = syncRun.Id,
                Enrichment = enrichment.Id,
                Recalc = recalc.Id,
                RateLimit = rateLimit.Id,
                Reuse = reuse.Id,
            };
        });

        // #5515: a page of each batch, stored as the upload stores it, in the same folder of the game.
        var photoPageFileId = await StorePhotoPageAsync(ids.Photo, catalogGameId);
        var otherPhotoPageFileId = await StorePhotoPageAsync(ids.OtherPhoto, catalogGameId);

        return new World(
            departingId, departingToken, otherId, otherToken,
            liveSessionId, playRecordId, trackingSessionId,
            ids.RuleComment, ids.Agent, ids.Photo, ids.Job, ids.Share, ids.Invitation, ids.Collection,
            privateGameId, ids.Migration,
            ids.Template, ids.Version, ids.AuditLog, ids.Configuration, ids.SyncRun, ids.Enrichment, ids.Recalc, ids.RateLimit,
            privateGamePdf, ownCatalogUploadPdf, unusedCatalogPdf, reusedCatalogPdf, answeringCatalogPdf,
            ids.Reuse,
            ids.AiConsent, catalogGameId, photoPageFileId, ids.OtherPhoto, otherPhotoPageFileId);
    }

    /// <summary>A page of a photo batch, under the name the upload gives it (#5515, #5543).</summary>
    private async Task<string> StorePhotoPageAsync(Guid batchId, Guid gameId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        using var content = new MemoryStream([0xFF, 0xD8, 0xFF]);
        var stored = await scope.ServiceProvider.GetRequiredService<IBlobStorageService>()
            .StoreAsync(content, PhotoBatchFileName.Page(batchId, 0), BlobCategory.PhotoBatch, gameId.ToString(), Ct);
        stored.Success.Should().BeTrue(stored.ErrorMessage);
        return stored.FileId!;
    }

    private async Task<bool> PhotoPageExistsAsync(Guid gameId, string fileId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IBlobStorageService>()
            .ExistsAsync(fileId, BlobCategory.PhotoBatch, gameId.ToString(), Ct);
    }

    /// <summary>A PDF as the upload leaves it: a stored file, a passage and a completed index.</summary>
    private async Task<StoredPdf> SeedPdfAsync(Guid uploaderId, Guid? sharedGameId, Guid? privateGameId, bool isPublic)
    {
        var pdfId = Guid.NewGuid();
        await using var scope = _factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<IBlobStorageService>();
        using (var content = new MemoryStream("%PDF-1.4 #5369"u8.ToArray()))
        {
            var stored = await storage.StoreAsync(content, "rules.pdf", BlobCategory.Pdf, pdfId.ToString("N"), Ct);
            stored.Success.Should().BeTrue(stored.ErrorMessage);

            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            db.PdfDocuments.Add(new PdfDocumentEntity
            {
                Id = pdfId,
                SharedGameId = sharedGameId,
                PrivateGameId = privateGameId,
                FileName = "rules.pdf",
                FilePath = stored.FilePath!,
                FileSizeBytes = 14,
                UploadedByUserId = uploaderId,
                UploadedAt = DateTime.UtcNow,
                ProcessingState = "Ready",
                IsPublic = isPublic,
                IsActiveForRag = true,
            });
            db.VectorDocuments.Add(new VectorDocumentEntity
            {
                Id = Guid.NewGuid(),
                PdfDocumentId = pdfId,
                SharedGameId = sharedGameId,
                PrivateGameId = privateGameId,
                IndexingStatus = "completed",
                ChunkCount = 1,
                IndexedAt = DateTime.UtcNow,
            });
            db.TextChunks.Add(new TextChunkEntity
            {
                PdfDocumentId = pdfId,
                SharedGameId = sharedGameId,
                PrivateGameId = privateGameId,
                Content = "Il ladro si muove col sette.",
                ChunkIndex = 0,
                CharacterCount = 28,
            });
            await db.SaveChangesAsync(Ct);
            return new StoredPdf(pdfId, stored.FilePath!);
        }
    }

    private async Task<bool> FileExistsAsync(StoredPdf pdf)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var (fileId, resourceKey) = Api.BoundedContexts.DocumentProcessing.Application.Services.PdfStorageKey
            .Locate(pdf.Id, pdf.FilePath);
        return await scope.ServiceProvider.GetRequiredService<IBlobStorageService>()
            .ExistsAsync(fileId, BlobCategory.Pdf, resourceKey, Ct);
    }

    // ---- the deletion ----

    private async Task ShouldHaveDeletedAsync(HttpResponseMessage response, Guid userId)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        if (!response.IsSuccessStatusCode)
        {
            response.IsSuccessStatusCode.Should().BeTrue(
                $"the account must be deletable; the answer was {(int)response.StatusCode} {body}. "
                + $"The users row cannot go because: {await WhyTheUserRowCannotGoAsync(userId)}");
        }

        (await ReadAsync(db => db.Users.AnyAsync(u => u.Id == userId, Ct))).Should().BeFalse("the account is gone");
    }

    /// <summary>
    /// The constraint that refuses the delete of the users row, read from Postgres in a transaction rolled back: what
    /// turned a deletion into a 500 is named in the failure.
    /// </summary>
    private async Task<string> WhyTheUserRowCannotGoAsync(Guid userId)
    {
        await using var connection = new NpgsqlConnection(_hostFixture.CurrentConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        try
        {
            await using var command = new NpgsqlCommand("DELETE FROM users WHERE \"Id\" = @id", connection, transaction);
            command.Parameters.AddWithValue("id", userId);
            var rows = await command.ExecuteNonQueryAsync(Ct);
            return rows == 0 ? "the row is already gone" : "nothing: Postgres deletes it";
        }
        catch (PostgresException ex)
        {
            return $"{ex.SqlState} {ex.ConstraintName} on {ex.TableName}: {ex.MessageText}";
        }
        finally
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// A trigger of this test's database that refuses the delete of that users row, and only of that one: the deletion
    /// fails at its last step, after everything it deletes before the user.
    /// </summary>
    private async Task RefuseTheDeletionOfTheUserRowAsync(Guid userId)
    {
        const string trigger = """
            CREATE TABLE refused_user_deletes_5515 (id uuid PRIMARY KEY);
            CREATE FUNCTION refuse_user_delete_5515() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM refused_user_deletes_5515 r WHERE r.id = OLD."Id") THEN
                    RAISE EXCEPTION 'the test refuses the delete of this user (#5515)';
                END IF;
                RETURN OLD;
            END $$;
            CREATE TRIGGER refuse_user_delete_5515 BEFORE DELETE ON users
                FOR EACH ROW EXECUTE FUNCTION refuse_user_delete_5515();
            """;
        await using var connection = new NpgsqlConnection(_hostFixture.CurrentConnectionString);
        await connection.OpenAsync(Ct);
        await using (var create = new NpgsqlCommand(trigger, connection))
        {
            await create.ExecuteNonQueryAsync(Ct);
        }

        await using var refuse = new NpgsqlCommand("INSERT INTO refused_user_deletes_5515 (id) VALUES (@id)", connection);
        refuse.Parameters.AddWithValue("id", userId);
        await refuse.ExecuteNonQueryAsync(Ct);
    }

    // ---- plumbing ----

    private async Task<JsonElement> ReadJsonAsync(string token, string uri)
    {
        var response = await SendAsync(token, HttpMethod.Get, uri);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{uri} must stay readable for the other player: {body}");
        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }

    private async Task<T> WithDbAsync<T>(Func<MeepleAiDbContext, Task<T>> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>());
    }

    private Task<T> ReadAsync<T>(Func<MeepleAiDbContext, Task<T>> read) => WithDbAsync(read);

    private async Task<HttpResponseMessage> SendAsync(string token, HttpMethod method, string uri, object? body = null)
    {
        var client = _factory.CreateClient();
        var request = body is null
            ? TestSessionHelper.CreateAuthenticatedRequest(method, uri, token)
            : TestSessionHelper.CreateAuthenticatedRequest(method, uri, token, body);
        return await client.SendAsync(request, Ct);
    }
}
