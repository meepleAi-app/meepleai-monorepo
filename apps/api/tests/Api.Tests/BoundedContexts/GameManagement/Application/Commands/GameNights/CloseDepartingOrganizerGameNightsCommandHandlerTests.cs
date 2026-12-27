using Api.BoundedContexts.GameManagement.Application.Commands;
using Api.BoundedContexts.GameManagement.Application.Commands.GameNights;
using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Commands.GameNights;

/// <summary>
/// #5515 (D1, issuecomment-8119632661): what the deletion of an account does to the nights its user organizes, and to
/// the live games they are playing. Live games first (D1b), then each open night: concluded if it is in progress (D1a),
/// cancelled if it never went live (D1c). Always through the system commands, never the organizer's.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5515")]
public sealed class CloseDepartingOrganizerGameNightsCommandHandlerTests
{
    private static readonly Guid Leaving = Guid.NewGuid();

    private readonly Mock<ILiveSessionRepository> _liveSessions = new();
    private readonly Mock<IGameNightEventRepository> _nights = new();
    private readonly Mock<IMediator> _mediator = new(MockBehavior.Strict);
    private readonly List<object> _sent = [];

    public CloseDepartingOrganizerGameNightsCommandHandlerTests()
    {
        _liveSessions
            .Setup(r => r.GetActiveByUserIdAsync(Leaving, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<LiveGameSession>());
        _nights
            .Setup(r => r.GetOpenNightIdsOrganizedByAsync(Leaving, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Guid>());

        _mediator
            .Setup(m => m.Send(It.IsAny<CompleteLiveSessionCommand>(), It.IsAny<CancellationToken>()))
            .Callback((CompleteLiveSessionCommand c, CancellationToken _) => _sent.Add(c))
            .Returns(Task.CompletedTask);
        _mediator
            .Setup(m => m.Send(It.IsAny<CompleteNightLinkForLiveSessionCommand>(), It.IsAny<CancellationToken>()))
            .Callback((CompleteNightLinkForLiveSessionCommand c, CancellationToken _) => _sent.Add(c))
            .Returns(Task.CompletedTask);
        _mediator
            .Setup(m => m.Send(It.IsAny<CancelGameNightBySystemCommand>(), It.IsAny<CancellationToken>()))
            .Callback((CancelGameNightBySystemCommand c, CancellationToken _) => _sent.Add(c))
            .Returns(Task.CompletedTask);
        _mediator
            .Setup(m => m.Send(It.IsAny<CompleteGameNightBySystemCommand>(), It.IsAny<CancellationToken>()))
            .Callback((IRequest<CompleteGameNightResult> c, CancellationToken _) => _sent.Add(c))
            .ReturnsAsync((IRequest<CompleteGameNightResult> c, CancellationToken _) =>
                new CompleteGameNightResult(((CompleteGameNightBySystemCommand)c).GameNightEventId, 0, 0, 0));
    }

    private CloseDepartingOrganizerGameNightsCommandHandler CreateHandler() =>
        new(_liveSessions.Object, _nights.Object, _mediator.Object,
            NullLogger<CloseDepartingOrganizerGameNightsCommandHandler>.Instance);

    private Task Run() => CreateHandler().Handle(new CloseDepartingOrganizerGameNightsCommand(Leaving), CancellationToken.None);

    private static LiveGameSession LiveGame(LiveSessionStatus status)
    {
        var live = LiveGameSession.Create(Guid.NewGuid(), Leaving, "Catan", TimeProvider.System);
        if (status == LiveSessionStatus.Created)
            return live;
        live.AddPlayer(Leaving, "Marta", PlayerColor.Red, TimeProvider.System);
        if (status == LiveSessionStatus.Setup)
        {
            live.MoveToSetup(TimeProvider.System);
            return live;
        }

        live.Start(TimeProvider.System);
        if (status == LiveSessionStatus.Paused)
            live.Pause(TimeProvider.System);
        return live;
    }

    private void GivenActiveGames(params LiveGameSession[] games) =>
        _liveSessions
            .Setup(r => r.GetActiveByUserIdAsync(Leaving, It.IsAny<CancellationToken>()))
            .ReturnsAsync(games);

    private void GivenOpenNights(params GameNightEvent[] nights)
    {
        _nights
            .Setup(r => r.GetOpenNightIdsOrganizedByAsync(Leaving, It.IsAny<CancellationToken>()))
            .ReturnsAsync(nights.Select(n => n.Id).ToList());
        foreach (var night in nights)
            _nights.Setup(r => r.GetByIdAsync(night.Id, It.IsAny<CancellationToken>())).ReturnsAsync(night);
    }

    private static GameNightEvent Night(GameNightStatus status, DateTimeOffset? scheduledAt = null)
    {
        var night = GameNightEvent.Create(Leaving, "Serata", scheduledAt ?? DateTimeOffset.UtcNow.AddDays(3),
            gameIds: [Guid.NewGuid()]);
        if (status == GameNightStatus.Draft)
            return night;
        night.Publish([]);
        if (status == GameNightStatus.InProgress)
        {
            var sitting = Guid.NewGuid();
            night.AddSession(sitting, night.GameIds[0], "Catan");
            night.StartSession(sitting);
            night.HandleFirstSessionStarted(sitting);
        }

        return night;
    }

    /// <summary>A published night with a sitting whose live game, somebody else's, is in <paramref name="status"/>.</summary>
    private GameNightEvent PublishedNightWithAGame(LiveSessionStatus status)
    {
        var night = Night(GameNightStatus.Published);
        var sitting = Guid.NewGuid();
        night.AddSession(sitting, night.GameIds[0], "Catan");
        var game = LiveGameSession.Create(Guid.NewGuid(), Guid.NewGuid(), "Catan", TimeProvider.System);
        game.AddPlayer(null, "Vera", PlayerColor.Blue, TimeProvider.System);
        game.Start(TimeProvider.System);
        if (status == LiveSessionStatus.Completed)
            game.Complete(TimeProvider.System);
        _liveSessions.Setup(r => r.GetByTrackingSessionIdAsync(sitting, It.IsAny<CancellationToken>())).ReturnsAsync(game);
        return night;
    }

    [Fact]
    public async Task NothingOpen_SendsNothing()
    {
        await Run();

        _sent.Should().BeEmpty();
    }

    /// <summary>D1b: each live game being played is closed with its scores, and its night sitting with it.</summary>
    [Theory]
    [InlineData(LiveSessionStatus.InProgress)]
    [InlineData(LiveSessionStatus.Paused)]
    public async Task ALiveGameBeingPlayed_IsCompleted_AndItsNightLinkWithIt(LiveSessionStatus status)
    {
        var game = LiveGame(status);
        GivenActiveGames(game);

        await Run();

        _sent.Should().Equal(
            new object[] { new CompleteLiveSessionCommand(game.Id), new CompleteNightLinkForLiveSessionCommand(game.Id) });
    }

    /// <summary>A game in setup has no score and cannot be completed: it stays, without its creator.</summary>
    [Fact]
    public async Task ALiveGameInSetup_IsLeftAlone()
    {
        GivenActiveGames(LiveGame(LiveSessionStatus.Setup));

        await Run();

        _sent.Should().BeEmpty();
    }

    /// <summary>D1a: a night in progress is concluded, by the system.</summary>
    [Fact]
    public async Task ANightInProgress_IsConcludedBySystem()
    {
        var night = Night(GameNightStatus.InProgress);
        GivenOpenNights(night);

        await Run();

        _sent.Should().ContainSingle().Which.Should().Be(new CompleteGameNightBySystemCommand(night.Id));
    }

    /// <summary>
    /// D1c: a draft, a future published night and a past published night that never went live are cancelled — the
    /// status decides, not the date.
    /// </summary>
    [Fact]
    public async Task ADraft_AFutureNight_AndAPastNightThatNeverWentLive_AreCancelledBySystem()
    {
        var draft = Night(GameNightStatus.Draft);
        var future = Night(GameNightStatus.Published);
        var past = Night(GameNightStatus.Published, DateTimeOffset.UtcNow.AddDays(-2));
        GivenOpenNights(draft, future, past);

        await Run();

        _sent.Should().Equal(
            new object[]
            {
                new CancelGameNightBySystemCommand(draft.Id),
                new CancelGameNightBySystemCommand(future.Id),
                new CancelGameNightBySystemCommand(past.Id),
            });
    }

    /// <summary>
    /// A published night with somebody else's game still being played went live (its status never caught up): it is
    /// concluded, not cancelled under them. A completed game no longer counts.
    /// </summary>
    [Theory]
    [InlineData(LiveSessionStatus.InProgress, true)]
    [InlineData(LiveSessionStatus.Completed, false)]
    public async Task APublishedNight_IsConcludedOnlyIfAGameIsStillBeingPlayed(LiveSessionStatus status, bool concluded)
    {
        var night = PublishedNightWithAGame(status);
        GivenOpenNights(night);

        await Run();

        object expected = concluded
            ? new CompleteGameNightBySystemCommand(night.Id)
            : new CancelGameNightBySystemCommand(night.Id);
        _sent.Should().ContainSingle().Which.Should().Be(expected);
    }

    /// <summary>
    /// The order of the decision: the user's own live game closes before the nights are looked at, so that the night of
    /// that game is cancelled afterwards instead of meeting the 409 of a game being played.
    /// </summary>
    [Fact]
    public async Task TheLiveGamesCloseBeforeTheNights()
    {
        var game = LiveGame(LiveSessionStatus.InProgress);
        GivenActiveGames(game);
        var night = Night(GameNightStatus.Published);
        GivenOpenNights(night);
        _nights
            .Setup(r => r.GetOpenNightIdsOrganizedByAsync(Leaving, It.IsAny<CancellationToken>()))
            .Callback(() => _sent.Add("nights read"))
            .ReturnsAsync(new List<Guid> { night.Id });

        await Run();

        _sent.Select(c => c is string s ? s : c.GetType().Name).Should().Equal(
            nameof(CompleteLiveSessionCommand),
            nameof(CompleteNightLinkForLiveSessionCommand),
            "nights read",
            nameof(CancelGameNightBySystemCommand));
    }

    /// <summary>A night that disappears between the list and its read is skipped, not a failed deletion.</summary>
    [Fact]
    public async Task ANightThatIsGoneWhenRead_IsSkipped()
    {
        var gone = Guid.NewGuid();
        var night = Night(GameNightStatus.Draft);
        GivenOpenNights(night);
        _nights
            .Setup(r => r.GetOpenNightIdsOrganizedByAsync(Leaving, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Guid> { gone, night.Id });
        _nights.Setup(r => r.GetByIdAsync(gone, It.IsAny<CancellationToken>())).ReturnsAsync((GameNightEvent?)null);

        await Run();

        _sent.Should().ContainSingle().Which.Should().Be(new CancelGameNightBySystemCommand(night.Id));
    }

    /// <summary>
    /// Never the organizer's commands: they check the caller. The strict mediator would throw on any of them; this
    /// says it in words.
    /// </summary>
    [Fact]
    public async Task NeverSendsTheCommandsThatCheckTheCaller()
    {
        GivenActiveGames(LiveGame(LiveSessionStatus.InProgress));
        GivenOpenNights(Night(GameNightStatus.Draft), Night(GameNightStatus.InProgress));

        await Run();

        _sent.Should().NotContain(c => c is CancelGameNightCommand || c is CompleteGameNightCommand);
        _sent.Should().HaveCount(4);
    }
}
