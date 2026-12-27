using System.Net;
using System.Text.Json;
using Api.BoundedContexts.GameManagement.Application.Commands.GameNights;
using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Events;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.GameToolbox.Application.DTOs;
using Api.BoundedContexts.GameToolbox.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Application.DTOs;
using Api.Infrastructure;
using Api.Infrastructure.BackgroundJobs;
using Api.Infrastructure.DomainEventLog;
using Api.Infrastructure.DomainEventOutbox;
using Api.Infrastructure.Entities.DomainEventOutbox;
using Api.Infrastructure.Entities.GameManagement;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Services.Pdf;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// La fixture di <see cref="AccountDeletionOrganizerGameNightsIntegrationTests"/>: host per classe, database per test.
/// L'avvio di una partita dalla serata passa dal gate di prontezza della KB e lancia il warm-up del toolbox: qui sono i
/// doppi senza stato di <see cref="GameNightLiveGameBridgeIntegrationTests"/>, perché non è ciò che si prova. Lo storage
/// è quello senza stato, perché le foto della serata si leggono con URL firmati.
/// </summary>
public sealed class AccountDeletionOrganizerHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "acct_del_organizer")
{
    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddTransient<IRequestHandler<GetKbReadinessQuery, KbReadinessDto>, AlwaysReadyKbReadinessHandler>();
            services.AddTransient<IRequestHandler<GetToolboxTemplatesQuery, List<ToolboxTemplateDto>>, NoToolboxTemplatesHandler>();
            services.RemoveAll<IBlobStorageService>();
            services.AddSingleton<IBlobStorageService, StatelessBlobStorage>();
            // The outbox processor's type lookup: production registers it with the database services, which the test
            // host replaces. The tests drive the processor themselves (RunOnceAsync), as production does after a commit.
            services.TryAddSingleton<IDomainEventTypeResolver, DomainEventTypeResolver>();
        }));
}

/// <summary>
/// #5515, gruppo G: <c>game_night_events.organizer_id</c> diventa <c>SET NULL</c>, e la cancellazione dell'account
/// dell'organizzatore — da tutte e due le strade, <c>DELETE /users/me</c> e <c>DELETE /admin/users/{id}</c> — chiude prima
/// le sue serate aperte (decisioni D1a, D1b, D1c del 2026-12-27):
/// <list type="bullet">
/// <item>le sue partite live in corso si chiudono con i punteggi fin lì, e con loro la seduta della serata (D1b);</item>
/// <item>una serata in corso si conclude come con «Concludi serata» (D1a);</item>
/// <item>una serata in bozza, una futura e una passata che non è mai andata live si annullano, con le notifiche di oggi
/// agli invitati (D1c) — anche quella con una partita sua in corso, che il chiamante non potrebbe annullare (409);</item>
/// <item>le serate concluse o già annullate restano come sono, senza organizzatore, e i partecipanti le leggono ancora.</item>
/// </list>
/// </summary>
/// <remarks>
/// L'host è in <c>OutboxOnly</c>, come la produzione: gli eventi si leggono in <c>domain_event_outbox</c>, e si consegnano
/// col processore vero (<see cref="DomainEventOutboxProcessor.RunOnceAsync"/>), dopo il commit. Nella preparazione si
/// consegnano tutti: è un gestore di eventi a portare la serata «in corso» quando parte la prima partita. Dopo la
/// cancellazione si consegnano solo gli annullamenti, e gli altri eventi in coda si segnano consegnati senza consegnarli:
/// qui si contano le notifiche dell'annullamento, non gli effetti del resto della cancellazione.
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionOrganizerGameNightsIntegrationTests
    : IClassFixture<AccountDeletionOrganizerHostFixture>, IAsyncLifetime
{
    private const string CancelledNotificationType = "game_night_cancelled";

    private readonly AccountDeletionOrganizerHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;

    public AccountDeletionOrganizerGameNightsIntegrationTests(AccountDeletionOrganizerHostFixture hostFixture)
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
    public async Task DeletingTheOrganizer_ClosesTheirOpenNights_AndLeavesTheOnesThatHappenedToTheOthers(DeletionPath path)
    {
        var w = await SeedWorldAsync();

        // Precondition: the organizer could not cancel the past night under their own game being played (#4780).
        var refused = await SendAsync(w.DepartingToken, HttpMethod.Post, $"/api/v1/game-nights/{w.PastWithAGame}/cancel");
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict,
            $"precondition: a game of the night is being played: {await refused.Content.ReadAsStringAsync(Ct)}");

        await DeleteTheDepartingAccountAsync(w, path);

        // D1c: the nights that were still to happen, or that never went live, are cancelled — the one with the
        // departing user's game too, because the game closed first (D1b).
        foreach (var nightId in new[] { w.Future, w.Draft, w.PastNeverLive, w.PastWithAGame })
        {
            (await NightAsync(nightId)).Should().Be((nameof(GameNightStatus.Cancelled), (Guid?)null),
                $"night {nightId} was still open: it is cancelled, and has no organizer");
        }

        // D1b: the departing user's games being played are closed, and the sitting of the night with them.
        (await LiveStatusAsync(w.PastWithAGameLive)).Should().Be(LiveSessionStatus.Completed);
        (await LiveStatusAsync(w.InProgressLive)).Should().Be(LiveSessionStatus.Completed);
        (await LinkStatusAsync(w.InProgressTracking)).Should().Be(nameof(GameNightSessionStatus.Completed));

        // D1a: the night in progress is concluded, its tracking Session finalized.
        (await NightAsync(w.InProgress)).Should().Be((nameof(GameNightStatus.Completed), (Guid?)null));
        (await WithDbAsync(db => db.SessionTrackingSessions.AsNoTracking()
                .Where(s => s.Id == w.InProgressTracking).Select(s => s.FinalizedAt).SingleAsync(Ct)))
            .Should().NotBeNull("the night was concluded as «Concludi serata» does");

        // What already happened stays as it was, without an organizer.
        (await NightAsync(w.Completed)).Should().Be((nameof(GameNightStatus.Completed), (Guid?)null));
        (await NightAsync(w.CancelledBefore)).Should().Be((nameof(GameNightStatus.Cancelled), (Guid?)null));
        (await NightAsync(w.SomeoneElses)).Should().Be((nameof(GameNightStatus.Published), (Guid?)w.FriendId),
            "a night the departing user did not organize is not theirs to close");

        // The participants still read the past night, its photos and its games; no one inherits the organizer's actions.
        var night = await ReadJsonAsync(w.FriendToken, $"/api/v1/game-nights/{w.Completed}");
        night.GetProperty("organizerId").ValueKind.Should().Be(JsonValueKind.Null);
        night.GetProperty("organizerName").ValueKind.Should().Be(JsonValueKind.Null, "the client says «Account eliminato»");
        night.GetProperty("gameIds").EnumerateArray().Select(g => g.GetGuid()).Should().Equal(w.GameId);
        var photos = await ReadJsonAsync(w.FriendToken, $"/api/v1/game-nights/{w.Completed}/photos");
        photos.EnumerateArray().Select(p => p.GetProperty("id").GetGuid()).Should().Equal(w.CompletedPhoto);
        (await SendAsync(w.FriendToken, HttpMethod.Post, $"/api/v1/game-nights/{w.Completed}/cancel"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "a night without an organizer matches no caller");

        // One cancellation each, delivered after the commit: the invitee hears once about every night cancelled.
        (await CancellationEventsAsync()).Select(e => e.NightId).Should().BeEquivalentTo(
            new[] { w.Future, w.Draft, w.PastNeverLive, w.PastWithAGame });
        await DeliverTheCancellationsAsync();
        foreach (var nightId in new[] { w.Future, w.Draft, w.PastNeverLive, w.PastWithAGame })
        {
            (await CancellationNoticesAsync(w.FriendId, nightId)).Should().Be(1, $"the invitee of {nightId} is told once");
        }

        foreach (var nightId in new[] { w.InProgress, w.Completed, w.CancelledBefore, w.SomeoneElses })
        {
            (await CancellationNoticesAsync(w.FriendId, nightId)).Should().Be(0, $"night {nightId} was not cancelled");
        }
    }

    [Fact]
    public async Task ARerunOfTheClosing_AndARedeliveryOfItsEvent_TellTheInviteeOnce()
    {
        // The closing runs inside the deletion's transaction, which the execution strategy can replay; the outbox
        // delivers at least once. Neither may tell the invitee twice.
        var (departingId, _) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (friendId, _) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var nightId = await SeedNightAsync(departingId, GameNightStatus.Published, DateTimeOffset.UtcNow.AddDays(5),
            Guid.NewGuid(), friendId);

        await SendAsync(new CloseDepartingOrganizerGameNightsCommand(departingId));
        await SendAsync(new CloseDepartingOrganizerGameNightsCommand(departingId));

        (await NightAsync(nightId)).Status.Should().Be(nameof(GameNightStatus.Cancelled));
        (await CancellationEventsAsync()).Should().ContainSingle(e => e.NightId == nightId, "a cancelled night is not cancelled again");

        await DeliverTheCancellationsAsync();
        await RedeliverTheCancellationsAsync();

        (await CancellationNoticesAsync(friendId, nightId)).Should().Be(1, "a redelivered event is the same event");
    }

    [Fact]
    public async Task ANightWithoutAnOrganizer_ItsGameEndedOverHttp_ClosesItsSitting()
    {
        // The follow-up of «Termina partita» completed the sitting as the night's organizer; a night whose organizer
        // is gone (an orphan the migration set to NULL) has none, and the sitting stayed open for ever.
        var (playerId, playerToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (friendId, _) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var gameId = await SeedGameAsync();
        var nightId = await SeedNightAsync(playerId, GameNightStatus.Published, DateTimeOffset.UtcNow, gameId, friendId);
        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", playerId));
        var liveId = started.LiveSessionId!.Value;
        await WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE game_night_events SET organizer_id = NULL WHERE id = {nightId}", Ct));

        var response = await SendAsync(playerToken, HttpMethod.Post, $"/api/v1/live-sessions/{liveId}/complete");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        (await LinkStatusAsync(started.SessionId)).Should().Be(nameof(GameNightSessionStatus.Completed),
            "the sitting closes with the game, whoever organizes the night");
        (await NightAsync(nightId)).OrganizerId.Should().BeNull();
    }

    /// <summary>
    /// The organizer's actions on a night whose organizer is gone (an orphan the migration set to NULL, or a night left
    /// open by a deletion that failed half way): refused to the invitee, to the admin and to the former organizer, who
    /// still has an account here but is no longer the night's. The same request on the twin night, which kept its
    /// organizer, is not refused to the organizer: the 403 comes from the missing organizer, not from the night's state.
    /// </summary>
    [Theory]
    [InlineData("PUT", "", """{"title":"Nuovo titolo","scheduledAt":"{future}"}""")]
    [InlineData("POST", "/publish", null)]
    [InlineData("POST", "/cancel", null)]
    [InlineData("POST", "/invite", """{"userIds":["{third}"]}""")]
    [InlineData("POST", "/invitations", """{"email":"ospite-5515@example.com"}""")]
    [InlineData("GET", "/guest-invitations", null)]
    [InlineData("POST", "/sessions", """{"gameId":"{game}","gameTitle":"Catan"}""")]
    [InlineData("POST", "/sessions/complete", "{}")]
    [InlineData("POST", "/finalize", null)]
    [InlineData("POST", "/share-token", null)]
    [InlineData("DELETE", "/share-token", null)]
    [InlineData("POST", "/archive", """{"archived":true}""")]
    public async Task ANightWithoutAnOrganizer_RefusesTheOrganizersActionsToEveryone(
        string method, string action, string? body)
    {
        var (organizerId, organizerToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (inviteeId, inviteeToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (thirdId, _) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (_, adminToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var gameId = await SeedGameAsync();
        var when = DateTimeOffset.UtcNow.AddDays(5);
        var withOrganizer = await SeedNightAsync(organizerId, GameNightStatus.Published, when, gameId, inviteeId, accepted: true);
        var orphan = await SeedNightAsync(organizerId, GameNightStatus.Published, when, gameId, inviteeId, accepted: true);
        await WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE game_night_events SET organizer_id = NULL WHERE id = {orphan}", Ct));
        var json = body?
            .Replace("{future}", DateTimeOffset.UtcNow.AddDays(9).ToString("O"), StringComparison.Ordinal)
            .Replace("{third}", thirdId.ToString(), StringComparison.Ordinal)
            .Replace("{game}", gameId.ToString(), StringComparison.Ordinal);
        var verb = new HttpMethod(method);

        var byTheOrganizer = await SendAsync(organizerToken, verb, $"/api/v1/game-nights/{withOrganizer}{action}", json);
        byTheOrganizer.StatusCode.Should().NotBe(HttpStatusCode.Forbidden,
            $"the organizer of a night may ask: {await byTheOrganizer.Content.ReadAsStringAsync(Ct)}");

        foreach (var (who, token) in new[] { ("invitee", inviteeToken), ("admin", adminToken), ("former organizer", organizerToken) })
        {
            var response = await SendAsync(token, verb, $"/api/v1/game-nights/{orphan}{action}", json);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
                $"nobody is the organizer of a night without one, the {who} neither: {await response.Content.ReadAsStringAsync(Ct)}");
        }

        var night = await NightAsync(orphan);
        night.Should().Be((nameof(GameNightStatus.Published), (Guid?)null), "a refused action leaves the night as it was");
    }

    // ---- the world ----

    private sealed record World(
        Guid DepartingId,
        string DepartingToken,
        Guid FriendId,
        string FriendToken,
        string AdminToken,
        Guid GameId,
        Guid Future,
        Guid Draft,
        Guid PastNeverLive,
        Guid PastWithAGame,
        Guid PastWithAGameLive,
        Guid InProgress,
        Guid InProgressLive,
        Guid InProgressTracking,
        Guid Completed,
        Guid CompletedPhoto,
        Guid CancelledBefore,
        Guid SomeoneElses);

    private async Task<World> SeedWorldAsync()
    {
        var (departingId, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (friendId, friendToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (_, adminToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var gameId = await SeedGameAsync();
        var now = DateTimeOffset.UtcNow;

        var future = await SeedNightAsync(departingId, GameNightStatus.Published, now.AddDays(7), gameId, friendId);
        var draft = await SeedNightAsync(departingId, GameNightStatus.Draft, now.AddDays(3), gameId, friendId);
        var pastNeverLive = await SeedNightAsync(departingId, GameNightStatus.Published, now.AddDays(-2), gameId, friendId);
        var completed = await SeedNightAsync(departingId, GameNightStatus.Completed, now.AddDays(-10), gameId, friendId);
        var cancelledBefore = await SeedNightAsync(departingId, GameNightStatus.Cancelled, now.AddDays(1), gameId, friendId);
        var someoneElses = await SeedNightAsync(friendId, GameNightStatus.Published, now.AddDays(4), gameId, rsvpUserId: null);

        var completedPhoto = Guid.NewGuid();
        await WithDbAsync(async db =>
        {
            db.GameNightPhotos.Add(new GameNightPhotoEntity
            {
                Id = completedPhoto,
                GameNightId = completed,
                BlobUrl = $"game-night-photos/{completed:N}/{Guid.NewGuid():N}_tavolo.png",
                FileSizeBytes = 2048,
                Sha256Hash = new string('c', 64),
                Caption = "Il tavolo",
                UploadedByUserId = friendId,
                UploadedAt = DateTime.UtcNow.AddDays(-10),
            });
            return await db.SaveChangesAsync(Ct);
        });

        // A night in progress: the organizer started a game from it, and scored.
        var inProgress = await SeedNightAsync(departingId, GameNightStatus.Published, now, gameId, friendId, accepted: true);
        var started = await SendAsync(new StartGameNightSessionCommand(inProgress, gameId, "Catan", departingId));
        var inProgressLive = started.LiveSessionId!.Value;
        await RecordScoreAsync(inProgressLive, departingId, 7);
        await DeliverEveryPendingEventAsync();
        (await NightAsync(inProgress)).Status.Should().Be(nameof(GameNightStatus.InProgress),
            "precondition: the first sitting started brings the night in progress");

        // A past night still published, with a sitting the organizer opened as a live game outside the night's start.
        // The event that brings the night in progress is not delivered yet: the night is Published with a game being
        // played, the window the 409 of #4780 covers.
        var tracking = await SendAsync(new CreateSessionCommand(
            UserId: departingId,
            GameId: gameId,
            SessionType: "GameSpecific",
            SessionDate: DateTime.UtcNow,
            Location: null,
            Participants: new List<ParticipantDto>
            {
                new() { Id = Guid.NewGuid(), UserId = departingId, DisplayName = "Dario", IsOwner = true, JoinOrder = 0 },
            },
            SkipGameNightEnvelope: true,
            SkipKbReadinessGate: true));
        var pastWithAGame = await SeedNightAsync(departingId, GameNightStatus.Published, now.AddDays(-1), gameId, friendId);
        await WithDbAsync(async db =>
        {
            db.GameNightSessions.Add(new GameNightSessionEntity
            {
                Id = Guid.NewGuid(),
                GameNightEventId = pastWithAGame,
                SessionId = tracking.SessionId,
                GameId = gameId,
                GameTitle = "Catan",
                PlayOrder = 1,
                Status = nameof(GameNightSessionStatus.Pending),
            });
            return await db.SaveChangesAsync(Ct);
        });
        var pastWithAGameLive = await SendAsync(new CreateLiveSessionCommand(
            departingId, "Catan", gameId,
            ExistingTrackingSessionId: tracking.SessionId,
            InitialPlayers: new[] { new LiveSessionInitialPlayer(departingId, "Dario") },
            StartImmediately: true));
        (await LiveStatusAsync(pastWithAGameLive)).Should().Be(LiveSessionStatus.InProgress, "precondition");
        (await NightAsync(pastWithAGame)).Status.Should().Be(nameof(GameNightStatus.Published), "precondition");

        return new World(departingId, departingToken, friendId, friendToken, adminToken, gameId,
            future, draft, pastNeverLive, pastWithAGame, pastWithAGameLive,
            inProgress, inProgressLive, started.SessionId,
            completed, completedPhoto, cancelledBefore, someoneElses);
    }

    private async Task<Guid> SeedGameAsync()
    {
        var gameId = Guid.NewGuid();
        await WithDbAsync(async db =>
        {
            db.SharedGames.Add(new SharedGameEntity
            {
                Id = gameId,
                Title = $"Catan {gameId:N}",
                YearPublished = 1995,
                MinPlayers = 2,
                MaxPlayers = 4,
                PlayingTimeMinutes = 90,
                MinAge = 10,
                ImageUrl = string.Empty,
                ThumbnailUrl = string.Empty,
                Description = string.Empty,
                CreatedBy = null,
                CreatedAt = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync(Ct);
        });
        return gameId;
    }

    /// <summary>A night of <paramref name="organizerId"/>, with <paramref name="rsvpUserId"/> invited (or accepted).</summary>
    private async Task<Guid> SeedNightAsync(
        Guid organizerId,
        GameNightStatus status,
        DateTimeOffset scheduledAt,
        Guid gameId,
        Guid? rsvpUserId,
        bool accepted = false)
    {
        var nightId = Guid.NewGuid();
        var createdAt = DateTimeOffset.UtcNow.AddDays(-20);
        var entity = new GameNightEventEntity
        {
            Id = nightId,
            OrganizerId = organizerId,
            Title = $"Serata {status}",
            ScheduledAt = scheduledAt,
            GameIdsJson = JsonSerializer.Serialize(new List<Guid> { gameId }),
            Status = status.ToString(),
            CreatedAt = createdAt,
            UpdatedAt = createdAt,
        };
        if (rsvpUserId is { } invitee)
        {
            entity.Rsvps.Add(new GameNightRsvpEntity
            {
                Id = Guid.NewGuid(),
                EventId = nightId,
                UserId = invitee,
                Status = accepted || status == GameNightStatus.Completed ? "Accepted" : "Pending",
                RespondedAt = accepted ? createdAt : null,
                CreatedAt = createdAt,
            });
        }

        await WithDbAsync(async db =>
        {
            db.GameNightEvents.Add(entity);
            return await db.SaveChangesAsync(Ct);
        });
        return nightId;
    }

    private async Task RecordScoreAsync(Guid liveId, Guid userId, int score)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var live = await scope.ServiceProvider.GetRequiredService<ILiveSessionRepository>().GetByIdAsync(liveId, Ct);
        var player = live!.Players.Single(p => p.UserId == userId);
        await scope.ServiceProvider.GetRequiredService<IMediator>().Send(
            new RecordLiveSessionScoreCommand(liveId, player.Id, 1, "points", score), Ct);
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

    // ---- reads ----

    private Task<(string Status, Guid? OrganizerId)> NightAsync(Guid nightId) =>
        WithDbAsync(async db =>
        {
            var night = await db.GameNightEvents.AsNoTracking()
                .Where(e => e.Id == nightId)
                .Select(e => new { e.Status, e.OrganizerId })
                .SingleAsync(Ct);
            return (night.Status, night.OrganizerId);
        });

    private Task<LiveSessionStatus> LiveStatusAsync(Guid liveId) =>
        WithDbAsync(async db => (LiveSessionStatus)await db.LiveGameSessions.AsNoTracking()
            .Where(l => l.Id == liveId).Select(l => l.Status).SingleAsync(Ct));

    private Task<string> LinkStatusAsync(Guid trackingSessionId) =>
        WithDbAsync(db => db.GameNightSessions.AsNoTracking()
            .Where(s => s.SessionId == trackingSessionId).Select(s => s.Status).SingleAsync(Ct));

    private Task<int> CancellationNoticesAsync(Guid userId, Guid nightId)
    {
        var nightPath = nightId.ToString();
        return WithDbAsync(db => db.Notifications.AsNoTracking().CountAsync(
            n => n.UserId == userId && n.Type == CancelledNotificationType && n.Link != null && n.Link.Contains(nightPath),
            Ct));
    }

    // ---- the outbox ----

    private static string CancelledEventType =>
        EventTypeRegistry.AliasByType.TryGetValue(typeof(GameNightCancelledEvent), out var alias)
            ? alias
            : typeof(GameNightCancelledEvent).FullName!;

    private sealed record CancellationEvent(Guid RowId, Guid NightId);

    private async Task<List<CancellationEvent>> CancellationEventsAsync()
    {
        var rows = await WithDbAsync(db => db.DomainEventOutbox.AsNoTracking()
            .Where(r => r.EventType == CancelledEventType)
            .Select(r => new { r.Id, r.PayloadJson })
            .ToListAsync(Ct));
        return rows
            .Select(r => new CancellationEvent(
                r.Id,
                JsonSerializer.Deserialize<GameNightCancelledEvent>(r.PayloadJson, DomainEventJsonOptions.Default)!
                    .GameNightEventId))
            .ToList();
    }

    /// <summary>
    /// Delivers the queued cancellations with the real processor, as production does after the commit. The other
    /// queued events are marked delivered without delivering them: their effects are not what this class counts.
    /// </summary>
    private async Task DeliverTheCancellationsAsync()
    {
        await WithDbAsync(async db =>
        {
            var others = await db.DomainEventOutbox.AsTracking()
                .Where(r => r.Status == DomainEventOutboxStatus.Pending && r.EventType != CancelledEventType)
                .ToListAsync(Ct);
            foreach (var row in others)
                row.MarkSent(DateTimeOffset.UtcNow);
            return await db.SaveChangesAsync(Ct);
        });

        await Processor().RunOnceAsync(batchSize: 100, Ct);

        (await WithDbAsync(db => db.DomainEventOutbox.AsNoTracking()
                .Where(r => r.EventType == CancelledEventType)
                .Select(r => r.Status)
                .ToListAsync(Ct)))
            .Should().OnlyContain(s => s == DomainEventOutboxStatus.Sent, "every cancellation must have been delivered");
    }

    /// <summary>What production's processor does after a commit: every queued event, and the ones their handlers queue.</summary>
    private async Task DeliverEveryPendingEventAsync()
    {
        var processor = Processor();
        for (var round = 0; round < 5 && await processor.RunOnceAsync(batchSize: 100, Ct) > 0; round++)
        {
            // Each round delivers what the previous one's handlers queued.
        }
    }

    private DomainEventOutboxProcessor Processor()
    {
        var services = _factory.Services;
        return new DomainEventOutboxProcessor(
            services.GetRequiredService<IServiceScopeFactory>(),
            services.GetRequiredService<ILogger<DomainEventOutboxProcessor>>(),
            Options.Create(new DomainEventOutboxOptions()),
            services.GetRequiredService<IDomainEventOutboxHealthTracker>());
    }

    /// <summary>An at-least-once outbox can deliver the same row again: put the cancellations back and deliver them.</summary>
    private async Task RedeliverTheCancellationsAsync()
    {
        await WithDbAsync(db => db.DomainEventOutbox
            .Where(r => r.EventType == CancelledEventType)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, DomainEventOutboxStatus.Pending)
                .SetProperty(r => r.DispatchedAt, (DateTimeOffset?)null), Ct));
        await DeliverTheCancellationsAsync();
    }

    // ---- plumbing ----

    private async Task<JsonElement> ReadJsonAsync(string token, string uri)
    {
        var response = await SendAsync(token, HttpMethod.Get, uri);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{uri} must stay readable for the participants: {body}");
        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }

    private async Task<T> WithDbAsync<T>(Func<MeepleAiDbContext, Task<T>> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>());
    }

    private async Task<T> SendAsync<T>(IRequest<T> request)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request, Ct);
    }

    // Concrete TRequest on purpose: a variable typed IRequest would resolve the handler of IRequest.
    private async Task SendAsync<TRequest>(TRequest request)
        where TRequest : IRequest
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request, Ct);
    }

    private async Task<HttpResponseMessage> SendAsync(string token, HttpMethod method, string uri, string? json = null)
    {
        var client = _factory.CreateClient();
        var request = TestSessionHelper.CreateAuthenticatedRequest(method, uri, token);
        if (json is not null)
            request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        return await client.SendAsync(request, Ct);
    }
}
