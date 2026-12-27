using Api.Tests.TestHelpers;
using Api.BoundedContexts.GameManagement.Application.Commands.GameNights;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.SessionTracking.Domain.Repositories;
using Api.BoundedContexts.SessionTracking.Domain.Services;
using Api.BoundedContexts.SessionTracking.Domain.ValueObjects;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.GameNight;

/// <summary>
/// #2634 C4: completing a game night session sets the GameNightSession winner AND atomically
/// finalizes the correlated tracking Session (no orphan / canonical winner), with the WinnerId
/// write-validated as a participant and concurrency mapped to 409.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
public class CompleteGameNightSessionCommandHandlerTests
{
    private readonly Mock<IGameNightEventRepository> _gameNightRepo = new();
    private readonly Mock<ISessionRepository> _sessionRepo = new();
    private readonly Mock<IMediator> _mediator = new();
    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<IAutoSaveSchedulerService> _autoSave = new();
    private readonly CompleteGameNightSessionCommandHandler _handler;

    public CompleteGameNightSessionCommandHandlerTests()
    {
        // #3636: l'handler consegna il lavoro alla UoW invece di pilotare Begin/Commit.
        // Senza questo setup il mock non esegue il delegate e nulla accade.
        _uow.SetupExecuteInTransaction<Guid>();
        _handler = new CompleteGameNightSessionCommandHandler(
            _gameNightRepo.Object, _sessionRepo.Object, _mediator.Object, _uow.Object, _autoSave.Object,
            TestDbContextFactory.CreateInMemoryDbContext());
        _mediator.Setup(m => m.Send(It.IsAny<FinalizeSessionBySystemCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinalizeSessionResult(null, new Dictionary<Guid, decimal>()));
    }

    /// <summary>Builds a started night whose current session is a tracking Session with 2 participants.</summary>
    private (GameNightEvent night, Session session) StartedNightWithTwoPlayers(Guid organizerId) =>
        StartedNightWithPlayers(organizerId, 2);

    /// <summary>Builds a started night whose current session is a tracking Session with N participants.</summary>
    private (GameNightEvent night, Session session) StartedNightWithPlayers(Guid organizerId, int playerCount)
    {
        var gameId = Guid.NewGuid();
        var session = Session.Create(organizerId, gameId, SessionType.GameSpecific); // owner participant
        for (var i = 2; i <= playerCount; i++)
            session.AddParticipant(ParticipantInfo.Create($"Player {i}", isOwner: false, joinOrder: i), Guid.NewGuid());

        var night = GameNightEvent.Create(
            organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [gameId]);
        night.Publish([]);
        night.AddSession(session.Id, gameId, "Catan");
        night.StartCurrentSession(); // InProgress

        _gameNightRepo.Setup(r => r.GetByIdAsync(night.Id, It.IsAny<CancellationToken>())).ReturnsAsync(night);
        _sessionRepo.Setup(r => r.GetByIdAsync(session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        return (night, session);
    }

    [Fact]
    public async Task Handle_NonOrganizer_ThrowsForbidden()
    {
        var (night, _) = StartedNightWithTwoPlayers(Guid.NewGuid());
        var act = () => _handler.Handle(
            new CompleteGameNightSessionCommand(night.Id, null, Guid.NewGuid()), CancellationToken.None);
        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task Handle_NightNotFound_ThrowsNotFound()
    {
        _gameNightRepo.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameNightEvent?)null);
        var act = () => _handler.Handle(
            new CompleteGameNightSessionCommand(Guid.NewGuid(), null, Guid.NewGuid()), CancellationToken.None);
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Handle_NoInProgressSession_ThrowsConflict()
    {
        var organizerId = Guid.NewGuid();
        var night = GameNightEvent.Create(organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        night.Publish([]); // no session started → no CurrentSession
        _gameNightRepo.Setup(r => r.GetByIdAsync(night.Id, It.IsAny<CancellationToken>())).ReturnsAsync(night);

        var act = () => _handler.Handle(
            new CompleteGameNightSessionCommand(night.Id, null, organizerId), CancellationToken.None);
        await act.Should().ThrowAsync<ConflictException>();
    }

    [Fact]
    public async Task Handle_WinnerNotAParticipant_ThrowsConflict_AndDoesNotFinalize()
    {
        var organizerId = Guid.NewGuid();
        var (night, _) = StartedNightWithTwoPlayers(organizerId);

        var act = () => _handler.Handle(
            new CompleteGameNightSessionCommand(night.Id, Guid.NewGuid() /* stranger */, organizerId),
            CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>();
        _mediator.Verify(m => m.Send(It.IsAny<FinalizeSessionBySystemCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithWinner_CompletesAndFinalizesWithWinnerRankOne()
    {
        var organizerId = Guid.NewGuid();
        var (night, session) = StartedNightWithTwoPlayers(organizerId);
        var winner = session.Participants.ElementAt(1); // Player Two
        var loser = session.Participants.ElementAt(0);

        await _handler.Handle(
            new CompleteGameNightSessionCommand(night.Id, winner.Id, organizerId), CancellationToken.None);

        night.Sessions[0].WinnerId.Should().Be(winner.Id);
        // #3636: Begin/Commit sono interni alla UoW. Si verifica che il lavoro sia passato da UNA
        // transazione e che l'handler non ne apra di proprie.
        _uow.Verify(
            u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Guid>>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _uow.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
        _mediator.Verify(m => m.Send(
            It.Is<FinalizeSessionBySystemCommand>(c =>
                c.SessionId == session.Id &&
                c.FinalRanks[winner.Id] == 1 &&
                c.FinalRanks[loser.Id] == 2),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_NoWinner_FinalizesWithRanksInJoinOrder_AndRecordsNoWinner()
    {
        // #4752: "everyone rank 2" is NOT 1..N, which is the one shape the finalize's validator
        // accepts, so the finalize rejected it. The ranks only order the participants; NoWinner tells the
        // finalize that rank 1 is not a winner.
        var organizerId = Guid.NewGuid();
        var (night, session) = StartedNightWithTwoPlayers(organizerId);

        await _handler.Handle(
            new CompleteGameNightSessionCommand(night.Id, null, organizerId), CancellationToken.None);

        night.Sessions[0].WinnerId.Should().BeNull();
        _mediator.Verify(m => m.Send(
            It.Is<FinalizeSessionBySystemCommand>(c =>
                c.SessionId == session.Id &&
                c.NoWinner &&
                c.FinalRanks.Count == 2 &&
                c.FinalRanks.Values.OrderBy(r => r).SequenceEqual(new[] { 1, 2 })),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WithWinnerAndManyParticipants_FinalizesWithRanksTheValidatorAccepts()
    {
        // #4752: winner = 1 and everyone else = 2 is [1,2,2] with three participants — not 1..N. The
        // handler's output must satisfy the REAL validator, not just a mocked finalize.
        var organizerId = Guid.NewGuid();
        var (night, session) = StartedNightWithPlayers(organizerId, 4);
        var winner = session.Participants.ElementAt(2);
        FinalizeSessionBySystemCommand? sent = null;
        _mediator.Setup(m => m.Send(It.IsAny<FinalizeSessionBySystemCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<FinalizeSessionResult>, CancellationToken>((c, _) => sent = (FinalizeSessionBySystemCommand)c)
            .ReturnsAsync(new FinalizeSessionResult(winner.Id, new Dictionary<Guid, decimal>()));

        await _handler.Handle(
            new CompleteGameNightSessionCommand(night.Id, winner.Id, organizerId), CancellationToken.None);

        sent.Should().NotBeNull();
        sent!.NoWinner.Should().BeFalse();
        sent.FinalRanks[winner.Id].Should().Be(1);
        sent.FinalRanks.Values.OrderBy(r => r).Should().Equal(1, 2, 3, 4);
        new FinalizeSessionBySystemCommandValidator().Validate(sent).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_NoWinnerAndManyParticipants_FinalizesWithRanksTheValidatorAccepts()
    {
        var organizerId = Guid.NewGuid();
        var (night, _) = StartedNightWithPlayers(organizerId, 3);
        FinalizeSessionBySystemCommand? sent = null;
        _mediator.Setup(m => m.Send(It.IsAny<FinalizeSessionBySystemCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<FinalizeSessionResult>, CancellationToken>((c, _) => sent = (FinalizeSessionBySystemCommand)c)
            .ReturnsAsync(new FinalizeSessionResult(null, new Dictionary<Guid, decimal>()));

        await _handler.Handle(
            new CompleteGameNightSessionCommand(night.Id, null, organizerId), CancellationToken.None);

        sent.Should().NotBeNull();
        sent!.NoWinner.Should().BeTrue();
        new FinalizeSessionBySystemCommandValidator().Validate(sent).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_ConcurrencyOnSave_RollsBackAndThrows409()
    {
        var organizerId = Guid.NewGuid();
        var (night, _) = StartedNightWithTwoPlayers(organizerId);
        // #3636: il fallimento emerge dal SaveChanges interno alla UoW.
        _uow.Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<Guid>>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateConcurrencyException());

        var act = () => _handler.Handle(
            new CompleteGameNightSessionCommand(night.Id, null, organizerId), CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>();
        // Il rollback è responsabilità della UoW: qui conta la mappatura dell'eccezione.
    }

    // #4780: the aggregate's guard still answers 409 with its message once the catch is narrowed. A night whose
    // only link is a pending draft passes the early CurrentSession check (it falls back to the first pending link)
    // and reaches CompleteCurrentSession inside the transaction, which refuses it.
    [Fact]
    public async Task Handle_OnlyAPendingDraft_TheAggregateGuardIsStillAConflict()
    {
        var organizerId = Guid.NewGuid();
        var gameId = Guid.NewGuid();
        var session = Session.Create(organizerId, gameId, SessionType.GameSpecific);
        var night = GameNightEvent.Create(organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [gameId]);
        night.Publish([]);
        night.AddSession(session.Id, gameId, "Catan"); // Pending, never started
        _gameNightRepo.Setup(r => r.GetByIdAsync(night.Id, It.IsAny<CancellationToken>())).ReturnsAsync(night);
        _sessionRepo.Setup(r => r.GetByIdAsync(session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);

        var act = () => _handler.Handle(
            new CompleteGameNightSessionCommand(night.Id, null, organizerId), CancellationToken.None);

        (await act.Should().ThrowAsync<ConflictException>()).WithMessage("No in-progress session to complete.");
        _mediator.Verify(m => m.Send(It.IsAny<FinalizeSessionBySystemCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // #4780: only the aggregate's own guard is a conflict. The catch used to wrap the whole transaction, so an
    // InvalidOperationException from EF, Npgsql or the cross-BC finalize became a 409 carrying its message.
    [Fact]
    public async Task Handle_InvalidOperationOutsideTheAggregate_IsNotTurnedIntoAConflict()
    {
        var organizerId = Guid.NewGuid();
        var (night, _) = StartedNightWithTwoPlayers(organizerId);
        _mediator.Setup(m => m.Send(It.IsAny<FinalizeSessionBySystemCommand>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The instance of entity type cannot be tracked"));

        var act = () => _handler.Handle(
            new CompleteGameNightSessionCommand(night.Id, null, organizerId), CancellationToken.None);

        var thrown = await act.Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Should().NotBeOfType<ConflictException>();
    }

    /// <summary>
    /// #5158 — the strategy runs the work again after a transient failure. The night was read before the work, so
    /// the retry found the aggregate the failed attempt had already completed, and CompleteCurrentSession refused it
    /// («no in-progress session») with a 409. Every attempt now reads the night as it is stored.
    /// </summary>
    [Fact]
    [Trait("Issue", "5158")]
    public async Task Handle_RetriedAfterATransientFailure_CompletesTheNightAsStored()
    {
        var organizerId = Guid.NewGuid();
        var gameId = Guid.NewGuid();
        var session = Session.Create(organizerId, gameId, SessionType.GameSpecific);
        _sessionRepo.Setup(r => r.GetByIdAsync(session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);

        // A repository reads the stored night again on every call: a new aggregate, still in progress.
        _gameNightRepo.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var night = GameNightEvent.Create(organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [gameId]);
                night.Publish([]);
                night.AddSession(session.Id, gameId, "Catan");
                night.StartCurrentSession();
                return night;
            });
        var saved = new List<GameNightEvent>();
        _gameNightRepo.Setup(r => r.UpdateAsync(It.IsAny<GameNightEvent>(), It.IsAny<CancellationToken>()))
            .Callback<GameNightEvent, CancellationToken>((night, _) => saved.Add(night))
            .Returns(Task.CompletedTask);
        var handler = new CompleteGameNightSessionCommandHandler(
            _gameNightRepo.Object, _sessionRepo.Object, _mediator.Object,
            new Mock<IUnitOfWork>().SetupExecuteInTransactionRetriedOnce<Guid>().Object, _autoSave.Object,
            TestDbContextFactory.CreateInMemoryDbContext());

        await handler.Handle(new CompleteGameNightSessionCommand(Guid.NewGuid(), null, organizerId), CancellationToken.None);

        saved.Should().HaveCount(2, "each attempt saves its night");
        saved[1].Should().NotBeSameAs(saved[0], "the retry works on the night read again");
        saved[1].Sessions.Should().ContainSingle().Which.Status.Should().Be(GameNightSessionStatus.Completed);
        _autoSave.Verify(a => a.RemoveAsync(session.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>#5515: a started night whose organizer deleted the account (organizer NULL, as read from the row).</summary>
    private (GameNightEvent night, Session session) StartedNightWithoutAnOrganizer()
    {
        var gameId = Guid.NewGuid();
        var session = Session.Create(Guid.NewGuid(), gameId, SessionType.GameSpecific);
        session.AddParticipant(ParticipantInfo.Create("Player 2", isOwner: false, joinOrder: 2), Guid.NewGuid());

        var night = GameNightEvent.Reconstitute(
            Guid.NewGuid(), organizerId: null, "Serata", DateTimeOffset.UtcNow.AddHours(1),
            description: null, location: null, maxPlayers: null, gameIds: [gameId], timeZoneId: null);
        night.Publish([]);
        night.AddSession(session.Id, gameId, "Catan");
        night.StartCurrentSession();

        _gameNightRepo.Setup(r => r.GetByIdAsync(night.Id, It.IsAny<CancellationToken>())).ReturnsAsync(night);
        _sessionRepo.Setup(r => r.GetByIdAsync(session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        return (night, session);
    }

    /// <summary>
    /// #5515: the system path (a live game that ends on a night without an organizer, the account deletion) completes
    /// the sitting with nobody to check, and finalizes the tracking Session by the system path too: the old
    /// <c>session.UserId ?? command.UserId</c> finalized it as its owner.
    /// </summary>
    [Fact]
    [Trait("Issue", "5515")]
    public async Task Handle_BySystem_OnANightWithoutAnOrganizer_CompletesTheSittingAndFinalizesBySystem()
    {
        var (night, session) = StartedNightWithoutAnOrganizer();

        await _handler.Handle(
            new CompleteGameNightSessionBySystemCommand(night.Id, WinnerId: null), CancellationToken.None);

        night.Sessions[0].Status.Should().Be(GameNightSessionStatus.Completed);
        _mediator.Verify(m => m.Send(
            It.Is<FinalizeSessionBySystemCommand>(c => c.SessionId == session.Id && c.NoWinner),
            It.IsAny<CancellationToken>()), Times.Once);
        _mediator.Verify(m => m.Send(It.IsAny<FinalizeSessionCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>#5515: with the organizer NULL, the organizer's command matches nobody — not even the session owner.</summary>
    [Fact]
    [Trait("Issue", "5515")]
    public async Task Handle_ByCaller_OnANightWithoutAnOrganizer_IsForbiddenToEveryone()
    {
        var (night, session) = StartedNightWithoutAnOrganizer();

        var act = () => _handler.Handle(
            new CompleteGameNightSessionCommand(night.Id, null, session.UserId!.Value), CancellationToken.None);

        await act.Should().ThrowAsync<ForbiddenException>();
        night.Sessions[0].Status.Should().Be(GameNightSessionStatus.InProgress);
        _mediator.Verify(m => m.Send(
            It.IsAny<FinalizeSessionBySystemCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
