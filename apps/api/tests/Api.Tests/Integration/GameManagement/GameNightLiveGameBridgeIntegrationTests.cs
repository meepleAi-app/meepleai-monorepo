using System.Net;
using System.Net.Http.Json;
using Api.BoundedContexts.GameManagement.Application.Commands.GameNights;
using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Application.DTOs.GameNights;
using Api.BoundedContexts.GameManagement.Application.EventHandlers;
using Api.BoundedContexts.GameManagement.Application.Queries.GameNights;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Events;
using Api.BoundedContexts.GameManagement.Domain.Exceptions;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.GameManagement.Infrastructure.Persistence;
using Api.BoundedContexts.GameToolbox.Application.DTOs;
using Api.BoundedContexts.GameToolbox.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Application.DTOs;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Configurations.GameManagement;
using Api.Infrastructure.Entities.GameManagement;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Domain.ValueObjects;
using Api.SharedKernel.Infrastructure.Persistence;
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
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// La fixture di <see cref="GameNightLiveGameBridgeIntegrationTests"/>: host condiviso per la classe,
/// database fresco per test (#4050). L'avvio di una partita dalla serata passa dal gate di prontezza
/// della KB (<c>kb_not_ready</c>): qui è un doppio SENZA stato che risponde «pronta», perché preparare
/// un PDF indicizzato non è ciò che questi test provano.
///
/// <para>L'avvio lancia anche il «warm-up» del toolbox in background (fire-and-forget, sullo STESSO
/// <c>DbContext</c> dello scope della richiesta): il test chiude lo scope appena il comando ritorna, e
/// quel warm-up in volo faceva fallire la chiusura con un errore di protocollo di Npgsql. Il suo
/// comportamento ha test propri (<c>StartGameNightSessionToolboxWarmupTests</c>): qui la query dei
/// template risponde subito, senza toccare il database.</para>
///
/// <para>Il host porta anche due guasti iniettabili (<see cref="TransactionFaultSwitch"/>), per provare su
/// un database vero che l'avvio e il go-live sono atomici: quello che lo switch non arma non cambia nulla.
/// Lo switch vive quanto il host, cioè quanto la classe: ogni test lo riporta a riposo prima di partire.</para>
/// </summary>
public sealed class GameNightLiveGameBridgeIntegrationTestsHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "night_live_bridge")
{
    public TransactionFaultSwitch Faults { get; } = new();

    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddTransient<IRequestHandler<GetKbReadinessQuery, KbReadinessDto>, AlwaysReadyKbReadinessHandler>();
            services.AddTransient<IRequestHandler<GetToolboxTemplatesQuery, List<ToolboxTemplateDto>>, NoToolboxTemplatesHandler>();

            services.AddSingleton(Faults);
            services.RemoveAll<IUnitOfWork>();
            services.AddScoped<IUnitOfWork>(sp => new FaultInjectingUnitOfWork(
                new EfCoreUnitOfWork(sp.GetRequiredService<MeepleAiDbContext>()),
                sp.GetRequiredService<MeepleAiDbContext>(),
                sp.GetRequiredService<TransactionFaultSwitch>()));
            services.RemoveAll<ILiveSessionRepository>();
            services.AddScoped<ILiveSessionRepository>(sp => new FaultInjectingLiveSessionRepository(
                ActivatorUtilities.CreateInstance<LiveSessionRepository>(sp),
                sp.GetRequiredService<TransactionFaultSwitch>()));
        }));
}

/// <summary>Dove lo switch fa fallire la richiesta che sta girando.</summary>
public enum InjectedFaultPoint
{
    None = 0,

    /// <summary>Quando il lavoro della transazione è finito: gli INSERT sono già nel database, il commit no.</summary>
    EndOfTransaction = 1,

    /// <summary>Quando la partita live sta per essere aggiunta: il tracciamento e il collegamento ci sono già.</summary>
    LiveInsert = 2,
}

/// <summary>Un guasto armato scatta UNA volta (la prima che lo incontra) e si disarma da solo.</summary>
public sealed class TransactionFaultSwitch
{
    private int _armed;

    public void Arm(InjectedFaultPoint point) => Interlocked.Exchange(ref _armed, (int)point);

    public void Disarm() => Interlocked.Exchange(ref _armed, 0);

    internal bool TryTrip(InjectedFaultPoint point) =>
        Interlocked.CompareExchange(ref _armed, 0, (int)point) == (int)point;
}

public sealed class InjectedFaultException(InjectedFaultPoint point)
    : Exception($"Injected fault at {point}");

/// <summary>
/// L'unità di lavoro vera, più un guasto a fine lavoro: prima fa arrivare a Postgres ciò che il lavoro ha
/// preparato (altrimenti il rollback non avrebbe niente da togliere), poi lancia DENTRO la transazione.
/// </summary>
internal sealed class FaultInjectingUnitOfWork(
    EfCoreUnitOfWork inner, MeepleAiDbContext db, TransactionFaultSwitch faults) : IUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        inner.SaveChangesAsync(cancellationToken);

    public Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default) =>
        inner.ExecuteInTransactionAsync(async ct =>
        {
            var result = await work(ct).ConfigureAwait(false);
            await FailIfArmedAsync(ct).ConfigureAwait(false);
            return result;
        }, cancellationToken);

    public Task ExecuteInTransactionAsync(
        Func<CancellationToken, Task> work, CancellationToken cancellationToken = default) =>
        inner.ExecuteInTransactionAsync(async ct =>
        {
            await work(ct).ConfigureAwait(false);
            await FailIfArmedAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task BeginTransactionAsync(CancellationToken cancellationToken = default) =>
        inner.BeginTransactionAsync(cancellationToken);

    public Task CommitTransactionAsync(CancellationToken cancellationToken = default) =>
        inner.CommitTransactionAsync(cancellationToken);

    public Task RollbackTransactionAsync(CancellationToken cancellationToken = default) =>
        inner.RollbackTransactionAsync(cancellationToken);

    public void Dispose() => inner.Dispose();

    private async Task FailIfArmedAsync(CancellationToken cancellationToken)
    {
        if (!faults.TryTrip(InjectedFaultPoint.EndOfTransaction))
        {
            return;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        throw new InjectedFaultException(InjectedFaultPoint.EndOfTransaction);
    }
}

/// <summary>Il repository vero, più un guasto all'aggiunta della partita live.</summary>
internal sealed class FaultInjectingLiveSessionRepository(
    ILiveSessionRepository inner, TransactionFaultSwitch faults) : ILiveSessionRepository
{
    public Task<LiveGameSession?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        inner.GetByIdAsync(id, cancellationToken);

    public Task<LiveGameSession?> GetByCodeAsync(string sessionCode, CancellationToken cancellationToken = default) =>
        inner.GetByCodeAsync(sessionCode, cancellationToken);

    public Task<LiveGameSession?> GetByTrackingSessionIdAsync(
        Guid trackingSessionId, CancellationToken cancellationToken = default) =>
        inner.GetByTrackingSessionIdAsync(trackingSessionId, cancellationToken);

    public Task<IReadOnlyList<LiveGameSession>> GetActiveByUserIdAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        inner.GetActiveByUserIdAsync(userId, cancellationToken);

    public Task<Guid?> GetActiveInProgressSessionIdAsync(Guid userId, CancellationToken cancellationToken = default) =>
        inner.GetActiveInProgressSessionIdAsync(userId, cancellationToken);

    public Task<IReadOnlyList<LiveGameSession>> GetAllActiveAsync(CancellationToken cancellationToken = default) =>
        inner.GetAllActiveAsync(cancellationToken);

    public Task AddAsync(LiveGameSession session, CancellationToken cancellationToken = default)
    {
        if (faults.TryTrip(InjectedFaultPoint.LiveInsert))
        {
            throw new InjectedFaultException(InjectedFaultPoint.LiveInsert);
        }

        return inner.AddAsync(session, cancellationToken);
    }

    public Task UpdateAsync(LiveGameSession session, CancellationToken cancellationToken = default) =>
        inner.UpdateAsync(session, cancellationToken);

    public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default) =>
        inner.ExistsAsync(id, cancellationToken);
}

internal sealed class AlwaysReadyKbReadinessHandler : IRequestHandler<GetKbReadinessQuery, KbReadinessDto>
{
    public Task<KbReadinessDto> Handle(GetKbReadinessQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(new KbReadinessDto(true, "Ready", 1, 0, Array.Empty<string>()));
}

internal sealed class NoToolboxTemplatesHandler : IRequestHandler<GetToolboxTemplatesQuery, List<ToolboxTemplateDto>>
{
    public Task<List<ToolboxTemplateDto>> Handle(GetToolboxTemplatesQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(new List<ToolboxTemplateDto>());
}

/// <summary>
/// #4752 (the game night → live game bridge) against a real PostgreSQL: starting a game from a night
/// creates the <c>LiveGameSession</c> in the same transaction — adopting the tracking Session the night
/// links to, seating the night's roster — the night exposes it, go-live gives a draft its live game
/// (idempotently), and the completion follows in both directions.
///
/// <para>Domain events are not dispatched by this host (<c>OutboxOnly</c>, no processor — see
/// <c>integration-host-never-dispatches-domain-events</c>): the night → live direction, which runs as
/// an event handler, is exercised by resolving the real handler from the container and invoking it.</para>
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "GameManagement")]
public sealed class GameNightLiveGameBridgeIntegrationTests
    : IClassFixture<GameNightLiveGameBridgeIntegrationTestsHostFixture>, IAsyncLifetime
{
    private readonly GameNightLiveGameBridgeIntegrationTestsHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;

    public GameNightLiveGameBridgeIntegrationTests(GameNightLiveGameBridgeIntegrationTestsHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    public async ValueTask InitializeAsync()
    {
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
        // The host (and its switch) outlives the test: never inherit an armed fault from a previous one.
        _hostFixture.Faults.Disarm();
    }

    // Host, client e database appartengono alla fixture.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ── Start from a night ───────────────────────────────────────────────────

    [Fact(DisplayName = "Starting a game from a night creates ONE live game on the night's tracking Session, seats the roster, and the night exposes it")]
    public async Task Start_CreatesTheLiveGame_OnTheTrackingSession_WithTheRoster_AndTheNightExposesIt()
    {
        var (organizer, friend, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();

        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));

        started.LiveSessionId.Should().NotBeNull("the start must hand back the live game, where the table plays");
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var live = await scope.ServiceProvider.GetRequiredService<ILiveSessionRepository>()
            .GetByIdAsync(started.LiveSessionId!.Value);

        live.Should().NotBeNull();
        live!.TrackingSessionId.Should().Be(started.SessionId,
            "the live game adopts the tracking Session the night's link points at");
        live.Status.Should().Be(LiveSessionStatus.InProgress,
            "nothing in the front-end starts a live game: it has to be born playable, or scoring and «Termina partita» answer 409");
        live.GameId.Should().Be(gameId);
        live.CreatedByUserId.Should().Be(organizer);
        live.Players.Select(p => p.UserId).Should().BeEquivalentTo(new Guid?[] { organizer, friend, _secondFriend });
        live.Host!.UserId.Should().Be(organizer, "the organizer sits first, and the first seat is the Host");
        // The table order is TurnOrder (the order the seats were added), not the order rows come back.
        live.GetPlayer(live.TurnOrder[0])!.UserId.Should().Be(organizer);
        live.Players.Select(p => p.DisplayName).Should().BeEquivalentTo(
            new[] { "Marta Organizzatrice", "Luca Amico", "Anna Amica" });

        // ONE live game and ONE tracking Session: no second companion was minted for the same night.
        (await db.LiveGameSessions.AsNoTracking().CountAsync(l => l.CreatedByUserId == organizer)).Should().Be(1);
        (await db.SessionTrackingSessions.AsNoTracking().CountAsync(s => s.UserId == organizer)).Should().Be(1);

        var night = await SendAsync(new GetGameNightLiveQuery(nightId, organizer));
        night.Sessions.Should().ContainSingle()
            .Which.LiveSessionId.Should().Be(started.LiveSessionId);
    }

    [Fact(DisplayName = "A second start while a game is live is a 409 and leaves no orphan live game or tracking Session")]
    public async Task Start_WhileAGameIsLive_Conflicts_AndLeavesNoOrphans()
    {
        var (organizer, _, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));

        var act = () => SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Dixit", organizer));

        await act.Should().ThrowAsync<MaxLiveSessionsExceededException>();
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await db.LiveGameSessions.AsNoTracking().CountAsync(l => l.CreatedByUserId == organizer)).Should().Be(1);
        (await db.SessionTrackingSessions.AsNoTracking().CountAsync(s => s.UserId == organizer)).Should().Be(1);
    }

    // ── Go-live of a draft ───────────────────────────────────────────────────

    [Fact(DisplayName = "Go-live gives a draft its live game from the draft's participants, and a second go-live returns the same one")]
    public async Task GoLive_CreatesTheLiveGameFromTheDraft_AndIsIdempotent()
    {
        var (organizer, friend, gameId) = await SeedUsersAndGameAsync();
        var trackingSessionId = await CreateDraftTrackingSessionAsync(organizer, friend, gameId);
        await SeedNightWithPendingDraftAsync(organizer, gameId, trackingSessionId);

        var first = await SendAsync(new GoLiveSessionCommand(trackingSessionId, organizer));
        var second = await SendAsync(new GoLiveSessionCommand(trackingSessionId, organizer));

        first.LiveSessionId.Should().NotBeNull();
        second.LiveSessionId.Should().Be(first.LiveSessionId, "go-live is idempotent: the retry must not mint a second live game");
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await db.LiveGameSessions.AsNoTracking().CountAsync(l => l.TrackingSessionId == trackingSessionId)).Should().Be(1);
        var live = await scope.ServiceProvider.GetRequiredService<ILiveSessionRepository>()
            .GetByIdAsync(first.LiveSessionId!.Value);
        live!.Players.Select(p => p.UserId).Should().BeEquivalentTo(new Guid?[] { organizer, friend });
        // #4780: the go-live copies the tracking names, and the tracking session named its owner «Owner».
        live.Players.Select(p => p.DisplayName).Should().BeEquivalentTo(new[] { "Marta Organizzatrice", "Luca Amico" });
        live.Host!.UserId.Should().Be(organizer);
        live.Status.Should().Be(LiveSessionStatus.InProgress, "going live hands over a game that can be played");
    }

    // ── Completion, live → night ─────────────────────────────────────────────

    [Fact(DisplayName = "Completing the live game completes the night's link with the winner the scores decided, and finalizes the tracking Session")]
    public async Task CompletingTheLiveGame_CompletesTheNightLink_WithTheWinner()
    {
        var (organizer, friend, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));
        var liveId = started.LiveSessionId!.Value;
        await RecordScoresAsync(liveId, (organizer, 3), (friend, 9), (_secondFriend, 1));

        await SendAsync(new CompleteLiveSessionCommand(liveId));
        await SendAsync(new CompleteNightLinkForLiveSessionCommand(liveId));
        // A retry is a no-op: the link is no longer InProgress.
        await SendAsync(new CompleteNightLinkForLiveSessionCommand(liveId));

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var link = await db.GameNightSessions.AsNoTracking().SingleAsync(s => s.SessionId == started.SessionId);
        link.Status.Should().Be(nameof(GameNightSessionStatus.Completed));
        var friendParticipant = await db.SessionTrackingParticipants.AsNoTracking()
            .SingleAsync(p => p.SessionId == started.SessionId && p.UserId == friend);
        link.WinnerId.Should().Be(friendParticipant.Id, "the first place of the live game is the night's winner");
        (await db.SessionTrackingSessions.AsNoTracking().SingleAsync(s => s.Id == started.SessionId))
            .FinalizedAt.Should().NotBeNull("the tracking Session must not stay live after the game is over");

        // «Concludi serata» is possible again: nothing is in progress.
        var night = await SendAsync(new GetGameNightLiveQuery(nightId, organizer));
        night.Sessions.Should().ContainSingle().Which.Status.Should().Be(GameNightSessionStatus.Completed);
    }

    [Fact(DisplayName = "A game started from a night is scored and ended over HTTP with no other start, and «Termina partita» closes the night's sitting too")]
    public async Task ScoringAndEndingOverHttp_WorkOnAGameStartedFromTheNight_AndCloseTheNightSitting()
    {
        // The only start of this live game is the night's own: nothing else in the app starts one. Before
        // the live game was born InProgress, both calls below answered 409. The follow-up of «Termina
        // partita» is a second command the endpoint sends: without the HTTP hop a missing Send would go
        // unseen, because every other test sends the two commands itself.
        var (organizer, friend, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));
        var liveId = started.LiveSessionId!.Value;
        var seats = await SeatsByUserAsync(liveId);

        using var client = await ClientForAsync(organizer);
        foreach (var (userId, value) in new[] { (organizer, 3), (friend, 9), (_secondFriend, 1) })
        {
            var scored = await client.PostAsJsonAsync(
                new Uri($"/api/v1/live-sessions/{liveId}/scores", UriKind.Relative),
                new { playerId = seats[userId], round = 1, dimension = "points", value });
            scored.StatusCode.Should().Be(HttpStatusCode.NoContent, "a game started from the night must accept scores at once");
        }

        var response = await client.PostAsync(new Uri($"/api/v1/live-sessions/{liveId}/complete", UriKind.Relative), content: null);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, "a game started from the night must be endable at once");
        await using var verify = _factory.Services.CreateAsyncScope();
        var verifyDb = verify.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var link = await verifyDb.GameNightSessions.AsNoTracking().SingleAsync(s => s.SessionId == started.SessionId);
        link.Status.Should().Be(nameof(GameNightSessionStatus.Completed));
        var friendParticipant = await verifyDb.SessionTrackingParticipants.AsNoTracking()
            .SingleAsync(p => p.SessionId == started.SessionId && p.UserId == friend);
        link.WinnerId.Should().Be(friendParticipant.Id);
    }

    [Fact(DisplayName = "A repeated «Termina partita» still answers 409 but repairs a night whose sitting was left open")]
    public async Task TheCompleteEndpoint_Repeated_RepairsAnOpenNightLink_AndStillAnswers409()
    {
        // The first «Termina partita» can complete the live game and then fail to close the night's sitting
        // (the follow-up is best-effort). The player taps again: the live game is already over, so the answer
        // is the 409 it always was — but the sitting stays InProgress forever unless this retry closes it,
        // and with it «Concludi serata» and «Aggiungi partita» stay off.
        var (organizer, friend, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));
        var liveId = started.LiveSessionId!.Value;
        await RecordScoresAsync(liveId, (organizer, 3), (friend, 9), (_secondFriend, 1));
        await SendAsync(new CompleteLiveSessionCommand(liveId)); // the game is over; the follow-up never ran
        (await LinkStatusAsync(started.SessionId)).Should().Be(nameof(GameNightSessionStatus.InProgress),
            "precondition: the sitting was left open");

        using var client = await ClientForAsync(organizer);
        var response = await client.PostAsync(new Uri($"/api/v1/live-sessions/{liveId}/complete", UriKind.Relative), content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict, "the live game was already completed");
        (await LinkStatusAsync(started.SessionId)).Should().Be(nameof(GameNightSessionStatus.Completed),
            "the repeat must close the sitting the first attempt left open");
    }

    [Fact(DisplayName = "A tie (or nobody scoring) completes the night's link with NO winner — and the finalize accepts the ranks")]
    public async Task CompletingTheLiveGame_WithATie_CompletesTheNightLinkWithoutAWinner()
    {
        // Before #4752 the night finalized "no winner" with every rank equal to 2, which the finalize's own
        // validator rejects (ranks must be 1..N): the night could not be completed at all.
        var (organizer, friend, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));
        var liveId = started.LiveSessionId!.Value;
        await RecordScoresAsync(liveId, (organizer, 5), (friend, 5), (_secondFriend, 1));

        await SendAsync(new CompleteLiveSessionCommand(liveId));
        await SendAsync(new CompleteNightLinkForLiveSessionCommand(liveId));

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var link = await db.GameNightSessions.AsNoTracking().SingleAsync(s => s.SessionId == started.SessionId);
        link.Status.Should().Be(nameof(GameNightSessionStatus.Completed),
            "a tie must not leave the sitting in progress: «Concludi serata» would stay disabled forever");
        link.WinnerId.Should().BeNull("two players share first place: nobody is recorded as the winner");
        (await db.SessionTrackingSessions.AsNoTracking().SingleAsync(s => s.Id == started.SessionId))
            .FinalizedAt.Should().NotBeNull();
    }

    /// <summary>
    /// #4780 — the finalize never wrote the ranks on the tracking participants («known limitation»), and three readers
    /// read that column: the history's winner (<c>FinalRank == 1</c>), the night recap's leaderboard and the export.
    /// When the game ends from the live, the participants now keep the live ranks.
    /// </summary>
    [Fact(DisplayName = "Completing the live game keeps its ranks on the tracking participants, and the history names the winner")]
    [Trait("Issue", "4780")]
    public async Task CompletingTheLiveGame_KeepsTheLiveRanks_OnTheTrackingParticipants()
    {
        var (organizer, friend, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));
        var liveId = started.LiveSessionId!.Value;
        await RecordScoresAsync(liveId, (organizer, 3), (friend, 9), (_secondFriend, 1));

        await SendAsync(new CompleteLiveSessionCommand(liveId));
        await SendAsync(new CompleteNightLinkForLiveSessionCommand(liveId));

        var participants = await TrackingParticipantsAsync(started.SessionId);
        participants.ToDictionary(p => p.UserId!.Value, p => p.FinalRank).Should().BeEquivalentTo(
            new Dictionary<Guid, int?> { [friend] = 1, [organizer] = 2, [_secondFriend] = 3 },
            "the ranks the live game's scores decided");

        var history = await SendAsync(new Api.BoundedContexts.SessionTracking.Application.Queries.GetSessionHistoryQuery(
            organizer, GameId: null, Limit: 10, Offset: 0));
        history.Single(h => h.Id == started.SessionId).WinnerName.Should()
            .Be(participants.Single(p => p.UserId == friend).DisplayName);
    }

    /// <summary>
    /// #4780 — a tie at the top is a competition ranking, 1, 1, 3, and gives no winner: not on the night's link, and
    /// not in the history, which named whichever of the two it found first.
    /// </summary>
    [Fact(DisplayName = "A tie at the top keeps 1, 1, 3 on the tracking participants, and the history names no winner")]
    [Trait("Issue", "4780")]
    public async Task CompletingTheLiveGame_WithATie_KeepsTheSharedRank_AndNamesNoWinner()
    {
        var (organizer, friend, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));
        var liveId = started.LiveSessionId!.Value;
        await RecordScoresAsync(liveId, (organizer, 5), (friend, 5), (_secondFriend, 1));

        await SendAsync(new CompleteLiveSessionCommand(liveId));
        await SendAsync(new CompleteNightLinkForLiveSessionCommand(liveId));

        var participants = await TrackingParticipantsAsync(started.SessionId);
        participants.ToDictionary(p => p.UserId!.Value, p => p.FinalRank).Should().BeEquivalentTo(
            new Dictionary<Guid, int?> { [organizer] = 1, [friend] = 1, [_secondFriend] = 3 });

        var history = await SendAsync(new Api.BoundedContexts.SessionTracking.Application.Queries.GetSessionHistoryQuery(
            organizer, GameId: null, Limit: 10, Offset: 0));
        history.Single(h => h.Id == started.SessionId).WinnerName.Should().BeNull("two players share first place");

        // The finalize's own record of the winner — the diary, and the event built from the same value — names none
        // either: «the first rank-1 participant found» picked one of the two.
        await using var scope = _factory.Services.CreateAsyncScope();
        var finalized = await scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>().SessionEvents.AsNoTracking()
            .SingleAsync(e => e.SessionId == started.SessionId && e.EventType == "session_finalized");
        // Parsed, not matched as text: jsonb gives the payload back in its own formatting.
        using var payload = System.Text.Json.JsonDocument.Parse(finalized.Payload);
        payload.RootElement.GetProperty("winnerId").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
    }

    /// <summary>
    /// #4780 — completing from the night with a chosen winner (no live ranks) keeps the ranks it always built: the
    /// winner 1, the others in join order. They used not to be written at all.
    /// </summary>
    [Fact(DisplayName = "Completing from the night with a winner writes the winner as rank 1 on the tracking participants")]
    [Trait("Issue", "4780")]
    public async Task CompletingTheGameFromTheNight_WritesTheWinnersRank()
    {
        var (organizer, friend, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));
        var friendParticipant = (await TrackingParticipantsAsync(started.SessionId)).Single(p => p.UserId == friend);

        await SendAsync(new CompleteGameNightSessionCommand(nightId, friendParticipant.Id, organizer));

        var participants = await TrackingParticipantsAsync(started.SessionId);
        participants.Single(p => p.UserId == friend).FinalRank.Should().Be(1);
        participants.Where(p => p.UserId != friend).Select(p => p.FinalRank).Should().BeEquivalentTo(new int?[] { 2, 3 });
    }

    /// <summary>
    /// #5189 — the night's winner reaches the top contributors as the account who won. <c>WinnerId</c> is a tracking
    /// participant's id, and the leaderboard grouped it as a user id: no night win ever counted. On Postgres, so the
    /// participant join is the SQL the leaderboard runs.
    /// </summary>
    [Fact(DisplayName = "A night's winner reaches the top contributors, as the account who won")]
    [Trait("Issue", "5189")]
    public async Task CompletingTheGameFromTheNight_TheWinnerReachesTheTopContributors()
    {
        var (organizer, friend, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));
        var friendParticipant = (await TrackingParticipantsAsync(started.SessionId)).Single(p => p.UserId == friend);

        await SendAsync(new CompleteGameNightSessionCommand(nightId, friendParticipant.Id, organizer));

        var top = await SendAsync(new Api.BoundedContexts.SharedGameCatalog.Application.Queries.GetTopContributors.GetTopContributorsQuery());
        top.Should().ContainSingle(c => c.UserId == friend).Which.TotalWins.Should().Be(1);
        top.Where(c => c.UserId != friend).Should().OnlyContain(c => c.TotalWins == 0, "only the winner won");
    }

    private async Task<List<Api.Infrastructure.Entities.SessionTracking.ParticipantEntity>> TrackingParticipantsAsync(Guid sessionId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>().SessionTrackingParticipants
            .AsNoTracking()
            .Where(p => p.SessionId == sessionId)
            .ToListAsync();
    }

    [Fact(DisplayName = "Completing the game from the night with a winner works for three players (ranks must be 1..N)")]
    public async Task CompletingTheGameFromTheNight_WithAWinner_WorksForThreePlayers()
    {
        var (organizer, friend, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));
        Guid friendParticipant;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            friendParticipant = (await db.SessionTrackingParticipants.AsNoTracking()
                .SingleAsync(p => p.SessionId == started.SessionId && p.UserId == friend)).Id;
        }

        await SendAsync(new CompleteGameNightSessionCommand(nightId, friendParticipant, organizer));

        await using var verify = _factory.Services.CreateAsyncScope();
        var verifyDb = verify.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var link = await verifyDb.GameNightSessions.AsNoTracking().SingleAsync(s => s.SessionId == started.SessionId);
        link.Status.Should().Be(nameof(GameNightSessionStatus.Completed));
        link.WinnerId.Should().Be(friendParticipant);
    }

    // ── Completion, night → live ─────────────────────────────────────────────

    [Fact(DisplayName = "Completing the game from the night completes the STARTED live game, through the event handler")]
    public async Task CompletingTheGameFromTheNight_CompletesTheStartedLiveGame()
    {
        var (organizer, _, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));
        (await LiveStatusAsync(started.LiveSessionId!.Value)).Should().Be(LiveSessionStatus.InProgress,
            "precondition: the start from the night is the only start");

        await SendAsync(new CompleteGameNightSessionCommand(nightId, null, organizer));
        await PublishNightGameCompletedAsync(nightId, started.SessionId, gameId);

        (await LiveStatusAsync(started.LiveSessionId.Value)).Should().Be(LiveSessionStatus.Completed);
    }

    // ── Atomicity (a real database, an injected failure) ─────────────────────

    [Theory(DisplayName = "A start that fails after the inserts leaves no tracking Session, no link and no live game — and can be retried")]
    [InlineData(InjectedFaultPoint.EndOfTransaction)]
    [InlineData(InjectedFaultPoint.LiveInsert)]
    public async Task Start_WhenItFailsPartWay_LeavesNothingBehind_AndCanBeRetried(InjectedFaultPoint point)
    {
        // EndOfTransaction: everything is written (tracking Session, link, live game) and the commit never
        // comes. LiveInsert: the tracking Session and the link are written and the live game is refused —
        // the half-made state that a live game created in ITS OWN transaction, after the commit, would leave.
        var (organizer, _, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        _hostFixture.Faults.Arm(point);

        var act = () => SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));

        (await act.Should().ThrowAsync<InjectedFaultException>()).Which.Message.Should().Contain(point.ToString());
        (await NightStateAsync(organizer, nightId)).Should().Be(
            (Tracking: 0, Links: 0, Lives: 0),
            "the failed start must leave the night exactly as it found it");

        var retried = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));

        retried.LiveSessionId.Should().NotBeNull();
        (await NightStateAsync(organizer, nightId)).Should().Be((Tracking: 1, Links: 1, Lives: 1));
    }

    [Theory(DisplayName = "A go-live that fails after the inserts leaves the draft pending with no live game — and can be retried")]
    [InlineData(InjectedFaultPoint.EndOfTransaction)]
    [InlineData(InjectedFaultPoint.LiveInsert)]
    public async Task GoLive_WhenItFailsPartWay_LeavesTheDraftPending_AndCanBeRetried(InjectedFaultPoint point)
    {
        // The promotion (link Pending → InProgress) and the live game share one transaction. Were the
        // promotion committed alone, a failed live game would leave a link InProgress with no live game
        // behind it, and the next go-live would read it InProgress and take the repair branch.
        var (organizer, friend, gameId) = await SeedUsersAndGameAsync();
        var trackingSessionId = await CreateDraftTrackingSessionAsync(organizer, friend, gameId);
        await SeedNightWithPendingDraftAsync(organizer, gameId, trackingSessionId);
        _hostFixture.Faults.Arm(point);

        var act = () => SendAsync(new GoLiveSessionCommand(trackingSessionId, organizer));

        (await act.Should().ThrowAsync<InjectedFaultException>()).Which.Message.Should().Contain(point.ToString());
        (await LinkStatusAsync(trackingSessionId)).Should().Be(nameof(GameNightSessionStatus.Pending),
            "the promotion must roll back with the live game");
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (await db.LiveGameSessions.AsNoTracking().CountAsync(l => l.TrackingSessionId == trackingSessionId)).Should().Be(0);
        }

        var retried = await SendAsync(new GoLiveSessionCommand(trackingSessionId, organizer));

        retried.LiveSessionId.Should().NotBeNull();
        (await LinkStatusAsync(trackingSessionId)).Should().Be(nameof(GameNightSessionStatus.InProgress));
        (await LiveStatusAsync(retried.LiveSessionId!.Value)).Should().Be(LiveSessionStatus.InProgress);
    }

    // ── Quota: the live game is started by the same command as POST /live-sessions/{id}/start ───────────

    [Fact(DisplayName = "A free user at the limit of active games cannot start one from a night — and nothing is left behind")]
    public async Task Start_OverTheSessionQuota_IsRefused_AndLeavesNothingBehind()
    {
        // Two quotas guard a night's game. The tracking-session one (counts tracking Sessions) passes here:
        // this user has none. The one on the ACTIVE GAMES (GameSession, by tier and role) is enforced by
        // StartLiveSessionCommand — and the night used to start its live game without it.
        var (organizer, _, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        await SeedActiveGamesAsync(organizer, gameId, count: 3);

        var act = () => SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));

        (await act.Should().ThrowAsync<ConflictException>()).Which.Message.Should().Contain("free");
        (await NightStateAsync(organizer, nightId)).Should().Be((Tracking: 0, Links: 0, Lives: 0),
            "the refused start must leave neither a tracking Session, nor a link, nor a live game");
        (await ActiveGamesAsync(organizer)).Should().Be(3, "no game record may be left behind either");
    }

    [Fact(DisplayName = "A free user under the limit starts a game from a night, and the game takes exactly ONE quota slot")]
    public async Task Start_UnderTheSessionQuota_Works_AndCountsTheGameOnce()
    {
        var (organizer, _, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        await SeedActiveGamesAsync(organizer, gameId, count: 2);

        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));

        started.LiveSessionId.Should().NotBeNull();
        (await ActiveGamesAsync(organizer)).Should().Be(3, "two before, plus the one this start created: counted once, not twice");
        await using var scope = _factory.Services.CreateAsyncScope();
        var live = await scope.ServiceProvider.GetRequiredService<ILiveSessionRepository>()
            .GetByIdAsync(started.LiveSessionId!.Value);
        live!.Status.Should().Be(LiveSessionStatus.InProgress);
        live.CorrelatedGameSessionId.Should().NotBeNull(
            "started by the same command as /live-sessions/{id}/start, the live game holds its quota slot");
    }

    [Fact(DisplayName = "The quota is the caller's tier and role: a premium user over the free limit starts a game from a night")]
    public async Task Start_OverTheFreeLimit_ButOnAPremiumTier_Works()
    {
        var (organizer, _, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        await SeedActiveGamesAsync(organizer, gameId, count: 5);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            await db.Users.Where(u => u.Id == organizer)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Tier, "premium"));
        }

        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));

        started.LiveSessionId.Should().NotBeNull();
    }

    [Fact(DisplayName = "A go-live over the session quota is refused and leaves the draft pending with no live game")]
    public async Task GoLive_OverTheSessionQuota_IsRefused_AndLeavesTheDraftPending()
    {
        var (organizer, friend, gameId) = await SeedUsersAndGameAsync();
        var trackingSessionId = await CreateDraftTrackingSessionAsync(organizer, friend, gameId);
        await SeedNightWithPendingDraftAsync(organizer, gameId, trackingSessionId);
        await SeedActiveGamesAsync(organizer, gameId, count: 3);

        var act = () => SendAsync(new GoLiveSessionCommand(trackingSessionId, organizer));

        (await act.Should().ThrowAsync<ConflictException>()).Which.Message.Should().Contain("free");
        (await LinkStatusAsync(trackingSessionId)).Should().Be(nameof(GameNightSessionStatus.Pending),
            "the promotion must roll back with the refused live game");
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await db.LiveGameSessions.AsNoTracking().CountAsync(l => l.TrackingSessionId == trackingSessionId)).Should().Be(0);
    }

    // ── Names at the table ───────────────────────────────────────────────────

    [Fact(DisplayName = "A player with no display name sits under a neutral name — never the e-mail address — and it reaches the live game")]
    public async Task Start_PlayersWithoutADisplayName_GetNeutralNames_NeverTheEmail()
    {
        var (organizer, friend, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            await db.Users.Where(u => u.Id == organizer || u.Id == friend)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.DisplayName, string.Empty));
        }

        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));

        await using var verify = _factory.Services.CreateAsyncScope();
        var verifyDb = verify.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var live = await verify.ServiceProvider.GetRequiredService<ILiveSessionRepository>()
            .GetByIdAsync(started.LiveSessionId!.Value);
        var tracked = await verifyDb.SessionTrackingParticipants.AsNoTracking()
            .Where(p => p.SessionId == started.SessionId).Select(p => p.DisplayName).ToListAsync();
        var seated = live!.Players.Select(p => p.DisplayName).ToList();

        live.GetPlayer(live.TurnOrder[0])!.DisplayName.Should().Be("Organizzatore");
        seated.Should().BeEquivalentTo(new[] { "Organizzatore", "Giocatore", "Anna Amica" });
        // #4780: the tracking Session's owner sits under the roster's name too — it was «Owner» whatever it got.
        tracked.Should().BeEquivalentTo(new[] { "Organizzatore", "Giocatore", "Anna Amica" });
        seated.Concat(tracked).Should().OnlyContain(name => !name.Contains('@') && !name.Contains("bridge-"));
    }

    /// <summary>
    /// #4780 PR 4 — an invitee who accepted an email invitation while logged in sits at the night (#4759, the same rule
    /// as the lists and the detail), but no RSVP row is written on that path, and «Avvia» read only the RSVPs: they were
    /// left out of the roster. A link forwarded to another account, and a decline, seat nobody.
    /// </summary>
    [Fact(DisplayName = "Starting a game seats the invitees who accepted an email invitation with their own account")]
    [Trait("Issue", "4780")]
    public async Task Start_SeatsTheEmailInviteesWhoAcceptedWithTheirOwnAccount()
    {
        var (organizer, friend, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        Guid emailGuest, forwardedTo, declined;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            emailGuest = SeedUser(db, "Paolo Ospite");
            forwardedTo = SeedUser(db, "Chi Ha Il Link");
            declined = SeedUser(db, "Rita Rinuncia");
            db.GameNightInvitations.Add(EmailInvitation(nightId, $"bridge-{emailGuest:N}@test.local", emailGuest, "Accepted", organizer));
            db.GameNightInvitations.Add(EmailInvitation(nightId, "someone-else@test.local", forwardedTo, "Accepted", organizer));
            db.GameNightInvitations.Add(EmailInvitation(nightId, $"bridge-{declined:N}@test.local", declined, "Declined", organizer));
            await db.SaveChangesAsync();
        }

        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));

        await using var verify = _factory.Services.CreateAsyncScope();
        var live = await verify.ServiceProvider.GetRequiredService<ILiveSessionRepository>()
            .GetByIdAsync(started.LiveSessionId!.Value);
        live!.Players.Select(p => p.UserId).Should().BeEquivalentTo(
            new Guid?[] { organizer, friend, _secondFriend, emailGuest },
            "the email invitee who accepted with their own account sits; the forwarded link and the decline do not");
        var tracked = await verify.ServiceProvider.GetRequiredService<MeepleAiDbContext>().SessionTrackingParticipants
            .AsNoTracking()
            .Where(p => p.SessionId == started.SessionId)
            .ToListAsync();
        tracked.Should().ContainSingle(p => p.UserId == emailGuest).Which.DisplayName.Should().Be("Paolo Ospite");
    }

    private static GameNightInvitationEntity EmailInvitation(
        Guid nightId, string email, Guid respondedBy, string status, Guid createdBy)
    {
        var now = DateTimeOffset.UtcNow;
        return new GameNightInvitationEntity
        {
            Id = Guid.NewGuid(),
            Token = Guid.NewGuid().ToString("N"),
            GameNightId = nightId,
            Email = email,
            Status = status,
            RespondedByUserId = respondedBy,
            RespondedAt = now,
            ExpiresAt = now.AddDays(7),
            CreatedAt = now,
            CreatedBy = createdBy,
        };
    }

    /// <summary>
    /// #4780 PR 4 — who accepted an email invitation without an account takes part in the night, but «Avvia» has no
    /// account to seat: the organizer reads who will be missing from the table, next to «Avvia». The name is free text
    /// typed by someone not logged in, so it goes through the roster's filter: an address becomes the neutral name.
    /// Nobody but the organizer sees the list.
    /// </summary>
    [Fact(DisplayName = "The organizer reads who accepted an email invitation without an account; nobody else does")]
    [Trait("Issue", "4780")]
    public async Task TheLiveNight_ListsTheGuestsWhoAcceptedWithoutAnAccount_ToTheOrganizerOnly()
    {
        var (organizer, friend, _, nightId) = await SeedNightWithAcceptedFriendAsync();
        GameNightInvitationEntity zia, nonno;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            db.GameNightInvitations.Add(zia = GuestInvitation(nightId, "zia@example.com", "Zia Pina", "Accepted", organizer, minutesAgo: 20));
            db.GameNightInvitations.Add(nonno = GuestInvitation(nightId, "nonno@example.com", "nonno@example.com", "Accepted", organizer, minutesAgo: 10));
            db.GameNightInvitations.Add(GuestInvitation(nightId, "no@example.com", "Chi Non Viene", "Declined", organizer, minutesAgo: 5));
            db.GameNightInvitations.Add(GuestInvitation(nightId, "forse@example.com", null, "Pending", organizer, minutesAgo: 1));
            await db.SaveChangesAsync();
        }

        var forOrganizer = await SendAsync(new GetGameNightLiveQuery(nightId, organizer));
        var forFriend = await SendAsync(new GetGameNightLiveQuery(nightId, friend));

        forOrganizer.AcceptedGuestsWithoutAccount.Should().Equal(
            new[] { new GameNightGuestWithoutAccountDto(zia.Id, "Zia Pina"), new GameNightGuestWithoutAccountDto(nonno.Id, "Giocatore") },
            "in the order they answered; an address typed as a name is never shown, and a decline or a pending invitation is not listed");
        forFriend.AcceptedGuestsWithoutAccount.Should().BeEmpty("the list is the organizer's");
    }

    private static GameNightInvitationEntity GuestInvitation(
        Guid nightId, string email, string? respondedByName, string status, Guid createdBy, int minutesAgo)
    {
        var now = DateTimeOffset.UtcNow;
        return new GameNightInvitationEntity
        {
            Id = Guid.NewGuid(),
            Token = Guid.NewGuid().ToString("N"),
            GameNightId = nightId,
            Email = email,
            Status = status,
            RespondedByUserId = null,
            RespondedByName = respondedByName,
            RespondedAt = status == "Pending" ? null : now.AddMinutes(-minutesAgo),
            ExpiresAt = now.AddDays(7),
            CreatedAt = now.AddHours(-1),
            CreatedBy = createdBy,
        };
    }

    /// <summary>
    /// #4780 PR 4 — the organizer ticks, among who accepted an email invitation without an account, the guests who sit.
    /// Nobody is seated on their own; the names are the typed ones through the roster's filter, made unique by the live
    /// game's rule, and the two rosters agree. An id that is not this night's accepted invitation without an account —
    /// a decline, an invitation answered by an account, another night's — seats nobody.
    /// </summary>
    [Fact(DisplayName = "Starting a game seats the guests the organizer chose, with the same names in both rosters")]
    [Trait("Issue", "4780")]
    public async Task Start_SeatsTheGuestsTheOrganizerChose_WithTheSameNamesInBothRosters()
    {
        var (organizer, _, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        GameNightInvitationEntity zia, nonno, nipote, declined, withAccount, otherNights;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            var otherNight = Guid.NewGuid();
            db.GameNightEvents.Add(NightEntity(otherNight, organizer, gameId, DateTimeOffset.UtcNow));
            var someone = SeedUser(db, "Chi Ha Il Link");
            db.GameNightInvitations.Add(zia = GuestInvitation(nightId, "zia@example.com", "Zia Pina", "Accepted", organizer, minutesAgo: 20));
            db.GameNightInvitations.Add(nonno = GuestInvitation(nightId, "nonno@example.com", "nonno@example.com", "Accepted", organizer, minutesAgo: 10));
            db.GameNightInvitations.Add(nipote = GuestInvitation(nightId, "nipote@example.com", null, "Accepted", organizer, minutesAgo: 5));
            db.GameNightInvitations.Add(GuestInvitation(nightId, "altro@example.com", "Non Scelto", "Accepted", organizer, minutesAgo: 4));
            db.GameNightInvitations.Add(declined = GuestInvitation(nightId, "no@example.com", "Chi Non Viene", "Declined", organizer, minutesAgo: 3));
            db.GameNightInvitations.Add(withAccount = GuestInvitation(nightId, "inoltrato@example.com", "Con Account", "Accepted", organizer, minutesAgo: 2));
            withAccount.RespondedByUserId = someone;
            db.GameNightInvitations.Add(otherNights = GuestInvitation(otherNight, "altra@example.com", "Altra Serata", "Accepted", organizer, minutesAgo: 1));
            await db.SaveChangesAsync();
        }

        var started = await SendAsync(new StartGameNightSessionCommand(
            nightId, gameId, "Catan", organizer,
            GuestInvitationIds: new[] { nipote.Id, declined.Id, withAccount.Id, otherNights.Id, nonno.Id, zia.Id }));

        await using var verify = _factory.Services.CreateAsyncScope();
        var live = await verify.ServiceProvider.GetRequiredService<ILiveSessionRepository>()
            .GetByIdAsync(started.LiveSessionId!.Value);
        var trackedGuests = (await TrackingParticipantsAsync(started.SessionId))
            .Where(p => p.UserId is null)
            .OrderBy(p => p.JoinOrder)
            .Select(p => p.DisplayName)
            .ToList();
        trackedGuests.Should().Equal(
            new[] { "Zia Pina", "Giocatore", "Giocatore (2)" },
            "the chosen ones in the order they answered; an address typed as a name, or none, is the neutral name, made unique");
        live!.Players.Where(p => p.UserId is null).Select(p => p.DisplayName).Should().BeEquivalentTo(
            trackedGuests, "a guest is found again by name when the game closes");
    }

    /// <summary>
    /// #4780 PR 4 — a seated guest plays and is ranked like everyone, also when two guests were both left with the neutral
    /// name; but the winner of a night is a player with an account (decision of 2026-11-25), so a guest's first place
    /// names no winner.
    /// </summary>
    [Fact(DisplayName = "Completing the live game ranks every guest, two with the same name too, and a guest first names no winner")]
    [Trait("Issue", "4780")]
    public async Task CompletingTheLiveGame_RanksEveryGuest_AndAGuestFirstNamesNoWinner()
    {
        var (organizer, friend, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        GameNightInvitationEntity nonno, nipote;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            db.GameNightInvitations.Add(nonno = GuestInvitation(nightId, "nonno@example.com", "nonno@example.com", "Accepted", organizer, minutesAgo: 10));
            db.GameNightInvitations.Add(nipote = GuestInvitation(nightId, "nipote@example.com", null, "Accepted", organizer, minutesAgo: 5));
            await db.SaveChangesAsync();
        }

        var started = await SendAsync(new StartGameNightSessionCommand(
            nightId, gameId, "Catan", organizer, GuestInvitationIds: new[] { nonno.Id, nipote.Id }));
        var liveId = started.LiveSessionId!.Value;
        await RecordScoresByNameAsync(liveId, ("Giocatore (2)", 10), ("Giocatore", 5));
        await RecordScoresAsync(liveId, (organizer, 7), (friend, 3), (_secondFriend, 1));

        await SendAsync(new CompleteLiveSessionCommand(liveId));
        await SendAsync(new CompleteNightLinkForLiveSessionCommand(liveId));

        var participants = await TrackingParticipantsAsync(started.SessionId);
        participants.ToDictionary(p => p.DisplayName, p => p.FinalRank).Should().Contain(new Dictionary<string, int?>
        {
            ["Giocatore (2)"] = 1,
            ["Giocatore"] = 3,
        });
        participants.Where(p => p.UserId.HasValue).ToDictionary(p => p.UserId!.Value, p => p.FinalRank).Should().BeEquivalentTo(
            new Dictionary<Guid, int?> { [organizer] = 2, [friend] = 4, [_secondFriend] = 5 },
            "the ranks the live game's scores decided, a guest's included");

        await using var verify = _factory.Services.CreateAsyncScope();
        var link = await verify.ServiceProvider.GetRequiredService<MeepleAiDbContext>().GameNightSessions.AsNoTracking()
            .SingleAsync(s => s.SessionId == started.SessionId);
        link.WinnerId.Should().BeNull("a guest came first, and the winner of a night is a player with an account");
    }

    /// <summary>
    /// #4780 PR 4 — the same rule on the hand-picked close: a guest is not a winner candidate, and a guest's id sent as
    /// the winner is refused, leaving the game open.
    /// </summary>
    [Fact(DisplayName = "Completing from the night: a guest is not a winner candidate, and a guest sent as the winner is refused")]
    [Trait("Issue", "4780")]
    public async Task CompletingTheGameFromTheNight_AGuestIsNotAWinnerCandidate_AndIsRefusedAsTheWinner()
    {
        var (organizer, _, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        GameNightInvitationEntity zia;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            db.GameNightInvitations.Add(zia = GuestInvitation(nightId, "zia@example.com", "Zia Pina", "Accepted", organizer, minutesAgo: 20));
            await db.SaveChangesAsync();
        }

        var started = await SendAsync(new StartGameNightSessionCommand(
            nightId, gameId, "Catan", organizer, GuestInvitationIds: new[] { zia.Id }));
        var participants = await TrackingParticipantsAsync(started.SessionId);
        var guest = participants.Single(p => p.UserId is null);

        var night = await SendAsync(new GetGameNightLiveQuery(nightId, organizer));
        night.CurrentSessionRoster.Select(m => m.ParticipantId).Should().BeEquivalentTo(
            participants.Where(p => p.UserId.HasValue).Select(p => p.Id),
            "the candidates are the players with an account");

        var completeWithTheGuest = () => SendAsync(new CompleteGameNightSessionCommand(nightId, guest.Id, organizer));
        await completeWithTheGuest.Should().ThrowAsync<ConflictException>();

        await using var verify = _factory.Services.CreateAsyncScope();
        var link = await verify.ServiceProvider.GetRequiredService<MeepleAiDbContext>().GameNightSessions.AsNoTracking()
            .SingleAsync(s => s.SessionId == started.SessionId);
        link.Status.Should().Be(nameof(GameNightSessionStatus.InProgress), "the refused close leaves the game open");
        link.WinnerId.Should().BeNull();
    }

    /// <summary>
    /// #5190 — a guest added at the table joins the tracking session, under the same name (trimmed, as the record keeps
    /// it), so the close ranks them: left out, they had no rank, and everyone after them moved up one — the second
    /// was saved first. A guest first still names no winner.
    /// </summary>
    [Fact(DisplayName = "A guest added from the live joins the tracking session, and the close ranks them")]
    [Trait("Issue", "5190")]
    public async Task AGuestAddedFromTheLive_JoinsTheTrackingSession_AndTheCloseRanksThem()
    {
        var (organizer, friend, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));
        var liveId = started.LiveSessionId!.Value;

        await SendAsync(new AddPlayerToLiveSessionCommand(
            liveId, "  Zio Tom ", PlayerColor.Yellow, RequestedByUserId: organizer));

        (await TrackingParticipantsAsync(started.SessionId)).Should()
            .ContainSingle(p => p.UserId == null).Which.DisplayName.Should().Be("Zio Tom");

        await RecordScoresByNameAsync(liveId, ("Zio Tom", 10));
        await RecordScoresAsync(liveId, (organizer, 7), (friend, 3), (_secondFriend, 1));
        await SendAsync(new CompleteLiveSessionCommand(liveId));
        await SendAsync(new CompleteNightLinkForLiveSessionCommand(liveId));

        var participants = await TrackingParticipantsAsync(started.SessionId);
        participants.Single(p => p.UserId == null).FinalRank.Should().Be(1, "the guest scored most");
        participants.Where(p => p.UserId.HasValue).ToDictionary(p => p.UserId!.Value, p => p.FinalRank).Should().BeEquivalentTo(
            new Dictionary<Guid, int?> { [organizer] = 2, [friend] = 3, [_secondFriend] = 4 },
            "nobody moves up a place for a player the record did not have");

        await using var verify = _factory.Services.CreateAsyncScope();
        var link = await verify.ServiceProvider.GetRequiredService<MeepleAiDbContext>().GameNightSessions.AsNoTracking()
            .SingleAsync(s => s.SessionId == started.SessionId);
        link.WinnerId.Should().BeNull("a guest came first, and the winner of a night is a player with an account");
    }

    /// <summary>
    /// #5190 — the same for an account added at the table: they join the record with their account, so they can win.
    /// A spectator does not play, and stays out of it. #5368: once the account has accepted the seat.
    /// </summary>
    [Fact(DisplayName = "An account added from the live joins the tracking session; a spectator does not")]
    [Trait("Issue", "5190")]
    public async Task AnAccountAddedFromTheLive_JoinsTheTrackingSession_ASpectatorDoesNot()
    {
        var (organizer, _, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();
        Guid latecomer, watcher;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            // #5447: neither sat at the night, so the organizer can propose them a seat only if they chose to be found.
            latecomer = SeedUser(db, "Arriva Tardi", findableByName: true);
            watcher = SeedUser(db, "Guarda Soltanto", findableByName: true);
            await db.SaveChangesAsync();
        }

        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));
        var liveId = started.LiveSessionId!.Value;
        await SendAsync(new AddPlayerToLiveSessionCommand(
            liveId, "Arriva Tardi", PlayerColor.Yellow, UserId: latecomer, RequestedByUserId: organizer));
        await SendAsync(new AddPlayerToLiveSessionCommand(
            liveId, "Guarda Soltanto", PlayerColor.Purple, UserId: watcher, Role: PlayerRole.Spectator, RequestedByUserId: organizer));

        // #5368: from the table another account is a proposal, so it joins the record as a guest until it accepts; then
        // that participant is the account's, under the seat's name.
        (await TrackingParticipantsAsync(started.SessionId)).Should().NotContain(p => p.UserId == latecomer)
            .And.ContainSingle(p => p.UserId == null && p.DisplayName == "Arriva Tardi");
        await SendAsync(new AcceptLiveSeatProposalCommand(liveId, latecomer));
        await SendAsync(new AcceptLiveSeatProposalCommand(liveId, watcher));

        var participants = await TrackingParticipantsAsync(started.SessionId);
        participants.Should().ContainSingle(p => p.UserId == latecomer).Which.DisplayName.Should().Be("Arriva Tardi");
        participants.Should().NotContain(p => p.UserId == watcher, "a spectator does not play");
    }

    private async Task RecordScoresByNameAsync(Guid liveId, params (string DisplayName, int Score)[] scores)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var live = await scope.ServiceProvider.GetRequiredService<ILiveSessionRepository>().GetByIdAsync(liveId);
        foreach (var (displayName, score) in scores)
        {
            var player = live!.Players.Single(p => p.UserId is null && p.DisplayName == displayName);
            await scope.ServiceProvider.GetRequiredService<IMediator>().Send(
                new RecordLiveSessionScoreCommand(liveId, player.Id, 1, "points", score));
        }
    }

    // ── Which link a start promotes (#4780) ──────────────────────────────────

    // «Avvia» adds a link and then promoted it with StartCurrentSession, which takes the FIRST pending link
    // by play order: on a night with a planned draft, the draft. The live game was created for the new tracking
    // Session, so its link stayed Pending while the draft's link went InProgress with no live game behind it.
    [Fact(DisplayName = "Starting a game on a night with a pending draft promotes the new game, not the draft")]
    public async Task Start_OnANightWithAPendingDraft_PromotesTheNewLink_AndLeavesTheDraftPending()
    {
        var (organizer, friend, gameId) = await SeedUsersAndGameAsync();
        var draftTrackingId = await CreateDraftTrackingSessionAsync(organizer, friend, gameId);
        var nightId = await SeedNightWithPendingDraftAsync(organizer, gameId, draftTrackingId);

        var started = await SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer));

        (await LinkStatusAsync(started.SessionId)).Should().Be(
            nameof(GameNightSessionStatus.InProgress), "the game just started is the one being played");
        (await LinkStatusAsync(draftTrackingId)).Should().Be(
            nameof(GameNightSessionStatus.Pending), "the planned draft was not started");
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await db.LiveGameSessions.AsNoTracking().SingleAsync(l => l.Id == started.LiveSessionId))
            .TrackingSessionId.Should().Be(started.SessionId, "the live game belongs to the link that went InProgress");
    }

    // ── Concurrency ──────────────────────────────────────────────────────────

    [Fact(DisplayName = "Two starts of the same night at once: exactly one tracking Session, link and live game")]
    public async Task TwoConcurrentStarts_LeaveExactlyOneOfEach()
    {
        var (organizer, _, gameId, nightId) = await SeedNightWithAcceptedFriendAsync();

        var attempts = await Task.WhenAll(
            AttemptAsync(() => SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer))),
            AttemptAsync(() => SendAsync(new StartGameNightSessionCommand(nightId, gameId, "Catan", organizer))));

        attempts.Count(a => a.Error is null).Should().Be(1, "only one of two concurrent starts may win");
        // The loser is told «a game is already live», never a raw DbUpdateException and never a second game.
        // Which check tells the two apart (xmin or the live-slot index) is up to the race: this test cannot pick
        // it. The 23505 mapping itself (#4780) is pinned by a unit test of the start handler.
        attempts.Where(a => a.Error is not null).Select(a => a.Error)
            .Should().AllSatisfy(e => e.Should().Match<Exception>(x =>
                x is MaxLiveSessionsExceededException || x is ConflictException));
        (await NightStateAsync(organizer, nightId)).Should().Be((Tracking: 1, Links: 1, Lives: 1));
    }

    [Fact(DisplayName = "Two go-lives of the same draft at once: one live game, and every success returns it")]
    public async Task TwoConcurrentGoLives_LeaveOneLiveGame_AndEverySuccessReturnsIt()
    {
        // Promotion and live game used to commit separately: a second go-live that read the link InProgress
        // between the two took the repair branch and created a SECOND live game for the same draft.
        var (organizer, friend, gameId) = await SeedUsersAndGameAsync();
        var trackingSessionId = await CreateDraftTrackingSessionAsync(organizer, friend, gameId);
        await SeedNightWithPendingDraftAsync(organizer, gameId, trackingSessionId);

        var attempts = await Task.WhenAll(
            AttemptAsync(() => SendAsync(new GoLiveSessionCommand(trackingSessionId, organizer))),
            AttemptAsync(() => SendAsync(new GoLiveSessionCommand(trackingSessionId, organizer))),
            AttemptAsync(() => SendAsync(new GoLiveSessionCommand(trackingSessionId, organizer))));

        var successes = attempts.Where(a => a.Error is null).Select(a => a.Result!.LiveSessionId).ToList();
        successes.Should().NotBeEmpty("at least one go-live must win");
        successes.Distinct().Should().ContainSingle("every successful go-live must hand back the same live game");
        attempts.Where(a => a.Error is not null).Select(a => a.Error)
            .Should().AllSatisfy(e => e.Should().Match<Exception>(x =>
                x is MaxLiveSessionsExceededException || x is DbUpdateException || x is ConflictException));
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await db.LiveGameSessions.AsNoTracking().CountAsync(l => l.TrackingSessionId == trackingSessionId)).Should().Be(1);
    }

    // ── One live game per tracking Session (#4780) ───────────────────────────

    [Fact(DisplayName = "The database refuses a second live game for the same tracking Session")]
    public async Task Database_RefusesASecondLiveGameForTheSameTrackingSession()
    {
        var (organizer, friend, gameId) = await SeedUsersAndGameAsync();
        var trackingSessionId = await CreateDraftTrackingSessionAsync(organizer, friend, gameId);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        db.LiveGameSessions.Add(LiveGameEntity(organizer, trackingSessionId));
        await db.SaveChangesAsync();

        db.LiveGameSessions.Add(LiveGameEntity(organizer, trackingSessionId));
        var act = () => db.SaveChangesAsync();

        var thrown = await act.Should().ThrowAsync<DbUpdateException>();
        thrown.Which.InnerException.Should().BeOfType<Npgsql.PostgresException>()
            .Which.ConstraintName.Should().Be(LiveGameSessionEntityConfiguration.TrackingSessionIdIndexName);
    }

    // The self-heal branch of go-live (a link already InProgress) writes nothing on the night, so xmin does not
    // serialize two go-lives of a link that went InProgress with no live game behind it (a gamebook campaign
    // attached to the night, or data from before the bridge): both used to create a live game. The race is not
    // forced here, so without the unique index this failed only when the two met — not every run.
    [Fact(DisplayName = "Go-lives of a link already InProgress with no live game, at once: one live game")]
    public async Task ConcurrentGoLives_OfAnInProgressLinkWithNoLiveGame_LeaveOneLiveGame()
    {
        var (organizer, friend, gameId) = await SeedUsersAndGameAsync();
        var trackingSessionId = await CreateDraftTrackingSessionAsync(organizer, friend, gameId);
        await SeedNightWithPendingDraftAsync(organizer, gameId, trackingSessionId, GameNightSessionStatus.InProgress);

        var attempts = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
            AttemptAsync(() => SendAsync(new GoLiveSessionCommand(trackingSessionId, organizer)))));

        var successes = attempts.Where(a => a.Error is null).Select(a => a.Result!.LiveSessionId).ToList();
        successes.Should().NotBeEmpty("at least one go-live must win");
        successes.Distinct().Should().ContainSingle("every successful go-live must hand back the same live game");
        attempts.Where(a => a.Error is not null).Select(a => a.Error)
            .Should().AllSatisfy(e => e.Should().Match<Exception>(x =>
                x is MaxLiveSessionsExceededException || x is ConflictException));
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await db.LiveGameSessions.AsNoTracking().CountAsync(l => l.TrackingSessionId == trackingSessionId)).Should().Be(1);
    }

    // ── Who may adopt a tracking Session ─────────────────────────────────────

    [Fact(DisplayName = "Somebody who neither owns the tracking Session nor organizes its night cannot adopt it into a live game")]
    public async Task CreateLive_AdoptingSomeoneElsesTrackingSession_IsForbidden()
    {
        var (organizer, friend, gameId) = await SeedUsersAndGameAsync();
        var trackingSessionId = await CreateDraftTrackingSessionAsync(organizer, friend, gameId);
        Guid stranger;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            stranger = SeedUser(db, "Estraneo Curioso");
            await db.SaveChangesAsync();
        }

        var act = () => SendAsync(new CreateLiveSessionCommand(
            stranger, "Catan", gameId, ExistingTrackingSessionId: trackingSessionId));

        await act.Should().ThrowAsync<ForbiddenException>();
        await using var verify = _factory.Services.CreateAsyncScope();
        var verifyDb = verify.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await verifyDb.LiveGameSessions.AsNoTracking().CountAsync(l => l.TrackingSessionId == trackingSessionId))
            .Should().Be(0, "a refused adoption must not leave a live game on somebody else's Session");
    }

    [Fact(DisplayName = "The night's organizer can go live on a draft somebody else planned")]
    public async Task GoLive_ByTheNightsOrganizer_OnADraftAnotherUserPlanned_Works()
    {
        // The tracking Session belongs to its planner, the night to its organizer: going live is the
        // organizer's act, so the ownership check must accept the night's organizer too.
        var (organizer, planner, gameId) = await SeedUsersAndGameAsync();
        var trackingSessionId = await CreateDraftTrackingSessionAsync(planner, organizer, gameId);
        await SeedNightWithPendingDraftAsync(organizer, gameId, trackingSessionId);

        var result = await SendAsync(new GoLiveSessionCommand(trackingSessionId, organizer));

        result.LiveSessionId.Should().NotBeNull();
        await using var scope = _factory.Services.CreateAsyncScope();
        var live = await scope.ServiceProvider.GetRequiredService<ILiveSessionRepository>()
            .GetByIdAsync(result.LiveSessionId!.Value);
        live!.TrackingSessionId.Should().Be(trackingSessionId);
        live.CreatedByUserId.Should().Be(organizer);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static async Task<(T? Result, Exception? Error)> AttemptAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return (await call(), null);
        }
        catch (Exception ex)
        {
            return (default, ex);
        }
    }

    private async Task<HttpClient> ClientForAsync(Guid userId)
    {
        string token;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (_, token) = await TestSessionHelper.CreateUserSessionAsync(db, userId);
        }

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{TestSessionHelper.SessionCookieName}={token}");
        client.DefaultRequestHeaders.Add("X-Test-Session-Token", token);
        return client;
    }

    /// <summary>The seat (player id) of each User at the live game's table.</summary>
    private async Task<Dictionary<Guid, Guid>> SeatsByUserAsync(Guid liveId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var live = await scope.ServiceProvider.GetRequiredService<ILiveSessionRepository>().GetByIdAsync(liveId);
        return live!.Players.Where(p => p.UserId.HasValue).ToDictionary(p => p.UserId!.Value, p => p.Id);
    }

    /// <summary>Games the user already has going: what the session quota (free tier: 3) counts.</summary>
    private async Task SeedActiveGamesAsync(Guid userId, Guid gameId, int count)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        for (var i = 0; i < count; i++)
        {
            db.GameSessions.Add(new GameSessionEntity
            {
                Id = Guid.NewGuid(),
                GameId = gameId,
                CreatedByUserId = userId,
                Status = "InProgress",
                StartedAt = DateTime.UtcNow,
                PlayersJson = "[]",
            });
        }

        await db.SaveChangesAsync();
    }

    private async Task<int> ActiveGamesAsync(Guid userId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.GameSessions.AsNoTracking().CountAsync(s =>
            s.CreatedByUserId == userId && (s.Status == "Setup" || s.Status == "InProgress" || s.Status == "Paused"));
    }

    private async Task<string> LinkStatusAsync(Guid trackingSessionId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return (await db.GameNightSessions.AsNoTracking().SingleAsync(s => s.SessionId == trackingSessionId)).Status;
    }

    /// <summary>What a start from <paramref name="nightId"/> leaves behind, counted from the database.</summary>
    /// <remarks>
    /// The night's own status is not counted: Published → InProgress is the job of a domain event, and this
    /// host dispatches none.
    /// </remarks>
    private async Task<(int Tracking, int Links, int Lives)> NightStateAsync(Guid organizer, Guid nightId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return (
            await db.SessionTrackingSessions.AsNoTracking().CountAsync(s => s.UserId == organizer),
            await db.GameNightSessions.AsNoTracking().CountAsync(s => s.GameNightEventId == nightId),
            await db.LiveGameSessions.AsNoTracking().CountAsync(l => l.CreatedByUserId == organizer));
    }

    private async Task<T> SendAsync<T>(IRequest<T> request)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request);
    }

    // Concrete TRequest on purpose: a variable typed IRequest would resolve the handler of IRequest.
    private async Task SendAsync<TRequest>(TRequest request)
        where TRequest : IRequest
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request);
    }

    private async Task RecordScoresAsync(Guid liveId, params (Guid UserId, int Score)[] scores)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var live = await scope.ServiceProvider.GetRequiredService<ILiveSessionRepository>().GetByIdAsync(liveId);
        foreach (var (userId, score) in scores)
        {
            var player = live!.Players.Single(p => p.UserId == userId);
            await scope.ServiceProvider.GetRequiredService<IMediator>().Send(
                new RecordLiveSessionScoreCommand(liveId, player.Id, 1, "points", score));
        }
    }

    private async Task<LiveSessionStatus> LiveStatusAsync(Guid liveId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var live = await scope.ServiceProvider.GetRequiredService<ILiveSessionRepository>().GetByIdAsync(liveId);
        return live!.Status;
    }

    /// <summary>
    /// The host never dispatches domain events, so the night → live handler is taken from the container
    /// (which also proves it is registered) and invoked with the event the aggregate raises.
    /// </summary>
    private async Task PublishNightGameCompletedAsync(Guid nightId, Guid trackingSessionId, Guid gameId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider
            .GetServices<INotificationHandler<GameCompletedInNightEvent>>()
            .OfType<CompleteLiveSessionOnNightGameCompletedHandler>()
            .Should().ContainSingle("the night → live handler must be registered").Subject;

        await handler.Handle(
            new GameCompletedInNightEvent(nightId, trackingSessionId, gameId, "Catan", WinnerId: null),
            CancellationToken.None);
    }

    /// <summary>
    /// A published night with THREE players: the organizer and two accepted friends. Three, not two, on
    /// purpose: the completion ranks the night sends to the finalize (winner 1, the rest 2) were 1..N only
    /// for exactly two participants, so a two-player night would not have seen the defect.
    /// </summary>
    private async Task<(Guid Organizer, Guid Friend, Guid GameId, Guid NightId)> SeedNightWithAcceptedFriendAsync()
    {
        var (organizer, friend, gameId) = await SeedUsersAndGameAsync();
        var nightId = Guid.NewGuid();
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var now = DateTimeOffset.UtcNow;
        _secondFriend = SeedUser(db, "Anna Amica");
        db.GameNightEvents.Add(NightEntity(nightId, organizer, gameId, now));
        foreach (var guest in new[] { friend, _secondFriend })
        {
            db.GameNightRsvps.Add(new GameNightRsvpEntity
            {
                Id = Guid.NewGuid(),
                EventId = nightId,
                UserId = guest,
                Status = "Accepted",
                RespondedAt = now,
                CreatedAt = now,
            });
        }

        await db.SaveChangesAsync();
        return (organizer, friend, gameId, nightId);
    }

    private Guid _secondFriend;

    private async Task<Guid> SeedNightWithPendingDraftAsync(
        Guid organizer, Guid gameId, Guid trackingSessionId,
        GameNightSessionStatus linkStatus = GameNightSessionStatus.Pending)
    {
        var nightId = Guid.NewGuid();
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        db.GameNightEvents.Add(NightEntity(nightId, organizer, gameId, DateTimeOffset.UtcNow));
        db.GameNightSessions.Add(new GameNightSessionEntity
        {
            Id = Guid.NewGuid(),
            GameNightEventId = nightId,
            SessionId = trackingSessionId,
            GameId = gameId,
            GameTitle = "Catan",
            PlayOrder = 1,
            Status = linkStatus.ToString(),
        });
        await db.SaveChangesAsync();
        return nightId;
    }

    private static LiveGameSessionEntity LiveGameEntity(Guid createdBy, Guid trackingSessionId) => new()
    {
        Id = Guid.NewGuid(),
        SessionCode = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
        GameName = "Catan",
        CreatedByUserId = createdBy,
        Status = (int)LiveSessionStatus.Created,
        TrackingSessionId = trackingSessionId,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow,
        ScoringConfigJson = "{}",
    };

    private static GameNightEventEntity NightEntity(Guid nightId, Guid organizer, Guid gameId, DateTimeOffset now) => new()
    {
        Id = nightId,
        OrganizerId = organizer,
        Title = "Serata del ponte",
        ScheduledAt = now,
        GameIdsJson = System.Text.Json.JsonSerializer.Serialize(new List<Guid> { gameId }),
        Status = nameof(GameNightStatus.Published),
        CreatedAt = now,
        UpdatedAt = now,
    };

    private async Task<Guid> CreateDraftTrackingSessionAsync(Guid organizer, Guid friend, Guid gameId)
    {
        var created = await SendAsync(new CreateSessionCommand(
            UserId: organizer,
            GameId: gameId,
            SessionType: "GameSpecific",
            SessionDate: DateTime.UtcNow,
            Location: null,
            Participants: new List<ParticipantDto>
            {
                new() { Id = Guid.NewGuid(), UserId = friend, DisplayName = "Luca Amico", IsOwner = false, JoinOrder = 1 },
                new() { Id = Guid.NewGuid(), UserId = organizer, DisplayName = "Marta Organizzatrice", IsOwner = true, JoinOrder = 0 },
            },
            SkipGameNightEnvelope: true,
            SkipKbReadinessGate: true));
        return created.SessionId;
    }

    private async Task<(Guid Organizer, Guid Friend, Guid GameId)> SeedUsersAndGameAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var organizer = SeedUser(db, "Marta Organizzatrice");
        var friend = SeedUser(db, "Luca Amico");
        var gameId = Guid.NewGuid();
        db.SharedGames.Add(new SharedGameEntity
        {
            Id = gameId,
            Title = $"Catan {gameId:N}",
            YearPublished = 1995,
            MinPlayers = 3,
            MaxPlayers = 4,
            PlayingTimeMinutes = 90,
            MinAge = 10,
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            Description = string.Empty,
            CreatedBy = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
        return (organizer, friend, gameId);
    }

    private static Guid SeedUser(MeepleAiDbContext db, string displayName, bool findableByName = false)
    {
        var userId = Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = userId,
            Email = $"bridge-{userId:N}@test.local",
            DisplayName = displayName,
            PasswordHash = "not-a-real-hash",
            Role = "user",
            Tier = "free",
            Status = "Active",
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow,
            FindableByName = findableByName,
        });
        return userId;
    }
}
