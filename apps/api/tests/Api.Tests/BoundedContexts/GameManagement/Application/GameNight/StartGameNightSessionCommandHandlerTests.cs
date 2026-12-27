using Api.Tests.TestHelpers;
using Api.BoundedContexts.Authentication.Application.DTOs;
using Api.BoundedContexts.Authentication.Application.Queries;
using Api.BoundedContexts.GameManagement.Application.Commands.GameNights;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Application.DTOs;
using Api.BoundedContexts.SessionTracking.Domain.Services;
using Api.BoundedContexts.GameManagement.Domain.Exceptions;
using Api.Infrastructure.EntityConfigurations.GameManagement;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.GameNight;

/// <summary>
/// Unit tests for StartGameNightSessionCommandHandler.
/// Validates cross-BC session creation via MediatR and game night aggregate linking.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
public class StartGameNightSessionCommandHandlerTests
{
    private readonly Mock<IGameNightEventRepository> _mockRepository;
    private readonly Mock<IMediator> _mockMediator;
    private readonly Mock<IUnitOfWork> _mockUnitOfWork;
    private readonly Mock<IAutoSaveSchedulerService> _mockAutoSaveScheduler;
    private readonly StartGameNightSessionCommandHandler _handler;

    public StartGameNightSessionCommandHandlerTests()
    {
        _mockRepository = new Mock<IGameNightEventRepository>();
        _mockRepository.Setup(r => r.GetAcceptedEmailGuestUserIdsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<Guid>()); // #4780: no email guests unless a test says so
        _mockMediator = new Mock<IMediator>();
        _mockUnitOfWork = new Mock<IUnitOfWork>();
        // #3636: l'handler consegna il lavoro alla UoW invece di pilotare Begin/Commit. Senza
        // questo setup il mock non eseguirebbe il delegate e l'handler vedrebbe solo null.
        _mockUnitOfWork.SetupExecuteInTransaction<StartGameNightSessionResult>();
        _mockAutoSaveScheduler = new Mock<IAutoSaveSchedulerService>();
        _handler = new StartGameNightSessionCommandHandler(
            _mockRepository.Object,
            _mockMediator.Object,
            _mockUnitOfWork.Object,
            _mockAutoSaveScheduler.Object);
    }

    private static GameNightEvent CreatePublishedEvent(Guid? organizerId = null)
    {
        var orgId = organizerId ?? Guid.NewGuid();
        var evt = GameNightEvent.Create(
            orgId, "Friday Night", DateTimeOffset.UtcNow.AddHours(1),
            gameIds: [Guid.NewGuid(), Guid.NewGuid()]);
        evt.Publish([]);
        return evt;
    }

    private static UserDto CreateOrganizerDto(Guid organizerId, string displayName = "Test Organizer")
    {
        return new UserDto(
            Id: organizerId,
            Email: "organizer@example.com",
            DisplayName: displayName,
            Role: "User",
            Tier: "Free",
            CreatedAt: DateTime.UtcNow,
            IsTwoFactorEnabled: false,
            TwoFactorEnabledAt: null,
            Level: 1,
            ExperiencePoints: 0,
            EmailVerified: true,
            EmailVerifiedAt: DateTime.UtcNow,
            VerificationGracePeriodEndsAt: null,
            OnboardingCompleted: true,
            OnboardingSkipped: false);
    }

    [Fact]
    public async Task Handle_CreatesSessionAndLinksToGameNight()
    {
        // Arrange
        var gameNight = CreatePublishedEvent();
        var gameId = gameNight.GameIds[0];
        var newSessionId = Guid.NewGuid();

        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gameNight);

        _mockMediator.Setup(m => m.Send(It.IsAny<GetUserByIdQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateOrganizerDto(gameNight.OrganizerId!.Value));

        _mockMediator.Setup(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateSessionResult(
                newSessionId,
                "ABC123",
                [],
                GameNightEventId: gameNight.Id,
                GameNightWasCreated: false,
                AgentDefinitionId: null,
                ToolkitId: null));

        var command = new StartGameNightSessionCommand(
            gameNight.Id, gameId, "Catan", gameNight.OrganizerId!.Value);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        Assert.Equal(newSessionId, result.SessionId);
        Assert.Equal("ABC123", result.SessionCode);
        Assert.Equal(1, result.PlayOrder);
        Assert.Single(gameNight.Sessions);

        _mockRepository.Verify(r => r.UpdateAsync(gameNight, It.IsAny<CancellationToken>()), Times.Once);
        // #3636: il SaveChanges è ora dentro ExecuteInTransactionAsync (lo esegue la UoW insieme al
        // commit), quindi l'handler non lo chiama più direttamente. Si verifica che il lavoro sia
        // passato dalla transazione, che è il contratto vero.
        _mockUnitOfWork.Verify(
            u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<StartGameNightSessionResult>>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_NonOrganizer_ThrowsForbidden()
    {
        // Arrange
        var gameNight = CreatePublishedEvent();
        var differentUserId = Guid.NewGuid();

        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gameNight);

        var command = new StartGameNightSessionCommand(
            gameNight.Id, Guid.NewGuid(), "Catan", differentUserId);

        // Act & Assert
        await Assert.ThrowsAsync<ForbiddenException>(
            () => _handler.Handle(command, CancellationToken.None));

        _mockMediator.Verify(
            m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_GameNightNotFound_ThrowsNotFound()
    {
        // Arrange
        var gameNightId = Guid.NewGuid();

        _mockRepository.Setup(r => r.GetByIdAsync(gameNightId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameNightEvent?)null);

        var command = new StartGameNightSessionCommand(
            gameNightId, Guid.NewGuid(), "Catan", Guid.NewGuid());

        // Act & Assert
        await Assert.ThrowsAsync<NotFoundException>(
            () => _handler.Handle(command, CancellationToken.None));
    }

    [Fact]
    public async Task Handle_DispatchesCreateSessionCommandWithAutoSeededOrganizer()
    {
        // Arrange
        var gameNight = CreatePublishedEvent();
        var gameId = gameNight.GameIds[0];

        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gameNight);

        _mockMediator.Setup(m => m.Send(It.IsAny<GetUserByIdQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateOrganizerDto(gameNight.OrganizerId!.Value, displayName: "Alice Organizer"));

        _mockMediator.Setup(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateSessionResult(
                Guid.NewGuid(),
                "XYZ789",
                [],
                GameNightEventId: gameNight.Id,
                GameNightWasCreated: false,
                AgentDefinitionId: null,
                ToolkitId: null));

        var command = new StartGameNightSessionCommand(
            gameNight.Id, gameId, "Catan", gameNight.OrganizerId!.Value);

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert — auto-seeded organizer becomes sole owner
        _mockMediator.Verify(m => m.Send(
            It.Is<CreateSessionCommand>(c =>
                c.UserId == gameNight.OrganizerId &&
                c.GameId == gameId &&
                c.SessionType == "GameSpecific" &&
                c.Participants.Count == 1 &&
                c.Participants[0].IsOwner &&
                c.Participants[0].UserId == gameNight.OrganizerId &&
                c.Participants[0].DisplayName == "Alice Organizer"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// #4780 — no address reaches the table: the account's, a name that contains it, or another one. The old address
    /// of a user without a name, kept as one after it changed, is not the account's — and the live game's seats,
    /// which judge by the shape, would have called the same organizer «Giocatore» (review of #5161).
    /// </summary>
    [Theory]
    [Trait("Issue", "4780")]
    [InlineData("DJ@Home.TV", "Organizzatore")]
    [InlineData("vecchio@example.com", "Organizzatore")]
    [InlineData("organizer@example.com", "Organizzatore")]
    [InlineData("Alice (organizer@example.com)", "Organizzatore")]
    public async Task Handle_TheOrganizersNameIsComparedWithTheirAddress(string profileName, string seated)
    {
        var gameNight = CreatePublishedEvent();
        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>())).ReturnsAsync(gameNight);
        _mockMediator.Setup(m => m.Send(It.IsAny<GetUserByIdQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateOrganizerDto(gameNight.OrganizerId!.Value, displayName: profileName)); // address organizer@example.com
        _mockMediator.Setup(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateSessionResult(Guid.NewGuid(), "XYZ789", [], GameNightEventId: gameNight.Id,
                GameNightWasCreated: false, AgentDefinitionId: null, ToolkitId: null));

        await _handler.Handle(
            new StartGameNightSessionCommand(gameNight.Id, gameNight.GameIds[0], "Catan", gameNight.OrganizerId!.Value),
            CancellationToken.None);

        _mockMediator.Verify(m => m.Send(
            It.Is<CreateSessionCommand>(c => c.Participants.Single().DisplayName == seated),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// #5150 review — a profile name reaches 128 characters and the tracking session takes 50
    /// (<c>CreateSessionCommandValidator</c>): seeded whole, it made the start of the whole night answer 422.
    /// </summary>
    [Fact]
    [Trait("Issue", "5150")]
    public async Task Handle_AnOrganizerWithAProfileNameOverTheLimit_IsSeatedWithTheNameCut()
    {
        var gameNight = CreatePublishedEvent();
        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>())).ReturnsAsync(gameNight);
        _mockMediator.Setup(m => m.Send(It.IsAny<GetUserByIdQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateOrganizerDto(gameNight.OrganizerId!.Value, displayName: new string('a', 49) + " " + new string('b', 78)));
        _mockMediator.Setup(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateSessionResult(Guid.NewGuid(), "XYZ789", [], GameNightEventId: gameNight.Id,
                GameNightWasCreated: false, AgentDefinitionId: null, ToolkitId: null));

        await _handler.Handle(
            new StartGameNightSessionCommand(gameNight.Id, gameNight.GameIds[0], "Catan", gameNight.OrganizerId!.Value),
            CancellationToken.None);

        _mockMediator.Verify(m => m.Send(
            It.Is<CreateSessionCommand>(c => c.Participants.Single().DisplayName == new string('a', 49)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_NoParticipants_SeedsOrganizerOwnerPlusAcceptedRsvpPlayers()
    {
        // #2634 C4: when the start command carries no explicit roster, seed from the night —
        // the organizer as owner + every ACCEPTED-RSVP player (Pending/Declined excluded).
        var organizerId = Guid.NewGuid();
        var player2 = Guid.NewGuid();
        var player3 = Guid.NewGuid();
        var pendingPlayer = Guid.NewGuid();
        var gameNight = GameNightEvent.Create(
            organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        gameNight.Publish([player2, player3, pendingPlayer]); // 3 invited → Pending RSVPs
        gameNight.GetRsvp(player2)!.Accept();
        gameNight.GetRsvp(player3)!.Accept();
        // pendingPlayer stays Pending → excluded from the seeded roster

        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gameNight);
        _mockMediator.Setup(m => m.Send(It.IsAny<GetUserByIdQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GetUserByIdQuery q, CancellationToken _) =>
                CreateOrganizerDto(q.UserId, $"User-{q.UserId.ToString()[..4]}"));
        _mockMediator.Setup(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateSessionResult(
                Guid.NewGuid(), "ABC123", [], GameNightEventId: gameNight.Id,
                GameNightWasCreated: false, AgentDefinitionId: null, ToolkitId: null));

        var command = new StartGameNightSessionCommand(
            gameNight.Id, gameNight.GameIds[0], "Catan", organizerId);

        await _handler.Handle(command, CancellationToken.None);

        _mockMediator.Verify(m => m.Send(
            It.Is<CreateSessionCommand>(c =>
                c.Participants.Count == 3 &&
                c.Participants.Count(p => p.IsOwner) == 1 &&
                c.Participants.Any(p => p.UserId == organizerId && p.IsOwner) &&
                c.Participants.Any(p => p.UserId == player2 && !p.IsOwner) &&
                c.Participants.Any(p => p.UserId == player3 && !p.IsOwner) &&
                c.Participants.All(p => p.UserId != pendingPlayer)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WithProvidedParticipants_UsesThemDirectly()
    {
        // Arrange
        var gameNight = CreatePublishedEvent();
        var customParticipants = new List<ParticipantDto>
        {
            new() {
                Id = Guid.NewGuid(),
                UserId = gameNight.OrganizerId,
                DisplayName = "Host Bob",
                IsOwner = true,
                JoinOrder = 0
            },
            new() {
                Id = Guid.NewGuid(),
                DisplayName = "Guest Charlie",
                IsOwner = false,
                JoinOrder = 1
            }
        };

        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gameNight);

        _mockMediator.Setup(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateSessionResult(
                Guid.NewGuid(),
                "ABC123",
                [],
                GameNightEventId: gameNight.Id,
                GameNightWasCreated: false,
                AgentDefinitionId: null,
                ToolkitId: null));

        var command = new StartGameNightSessionCommand(
            gameNight.Id, gameNight.GameIds[0], "Catan",
            gameNight.OrganizerId!.Value, customParticipants);

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert — provided participants are passed through, no user lookup performed
        _mockMediator.Verify(m => m.Send(It.IsAny<GetUserByIdQuery>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _mockMediator.Verify(m => m.Send(
            It.Is<CreateSessionCommand>(c =>
                c.Participants.Count == 2 &&
                c.Participants.Any(p => p.DisplayName == "Host Bob" && p.IsOwner) &&
                c.Participants.Any(p => p.DisplayName == "Guest Charlie" && !p.IsOwner)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WithProvidedParticipantsLackingOwner_ThrowsConflict()
    {
        // Arrange
        var gameNight = CreatePublishedEvent();
        var noOwnerParticipants = new List<ParticipantDto>
        {
            new() { Id = Guid.NewGuid(), DisplayName = "NonOwner", IsOwner = false, JoinOrder = 0 }
        };

        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gameNight);

        var command = new StartGameNightSessionCommand(
            gameNight.Id, gameNight.GameIds[0], "Catan",
            gameNight.OrganizerId!.Value, noOwnerParticipants);

        // Act & Assert
        await Assert.ThrowsAsync<ConflictException>(
            () => _handler.Handle(command, CancellationToken.None));

        _mockMediator.Verify(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_OrganizerNotFoundInUserQuery_ThrowsNotFound()
    {
        // Arrange
        var gameNight = CreatePublishedEvent();

        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gameNight);

        _mockMediator.Setup(m => m.Send(It.IsAny<GetUserByIdQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserDto?)null);

        var command = new StartGameNightSessionCommand(
            gameNight.Id, gameNight.GameIds[0], "Catan", gameNight.OrganizerId!.Value);

        // Act & Assert
        await Assert.ThrowsAsync<NotFoundException>(
            () => _handler.Handle(command, CancellationToken.None));

        _mockMediator.Verify(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_HappyPath_WrapsWorkInCommittedTransaction()
    {
        // Arrange — the cross-BC Session INSERT + the aggregate link must be ONE atomic tx so a
        // later failure cannot leave the Session orphaned (WS1 DEC-5 hardening).
        var gameNight = CreatePublishedEvent();

        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gameNight);
        _mockMediator.Setup(m => m.Send(It.IsAny<GetUserByIdQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateOrganizerDto(gameNight.OrganizerId!.Value));
        _mockMediator.Setup(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateSessionResult(
                Guid.NewGuid(), "ABC123", [], GameNightEventId: gameNight.Id,
                GameNightWasCreated: false, AgentDefinitionId: null, ToolkitId: null));

        var command = new StartGameNightSessionCommand(
            gameNight.Id, gameNight.GameIds[0], "Catan", gameNight.OrganizerId!.Value);

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert — #3636: il lavoro passa da UN SOLO ExecuteInTransactionAsync. Verificare
        // "Begin una volta, Commit una volta" non direbbe più nulla: quella sequenza è interna alla
        // UoW ed è coperta dai suoi test. Qui conta che l'handler non apra transazioni per conto
        // suo (lo farebbe fallire sotto la retry strategy) e che il lavoro sia avvenuto.
        _mockUnitOfWork.Verify(
            u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<StartGameNightSessionResult>>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _mockUnitOfWork.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
        _mockRepository.Verify(r => r.UpdateAsync(It.IsAny<GameNightEvent>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_ConcurrentXminLoser_RollsBackTransaction_Throws409()
    {
        // Arrange — two concurrent starts both pass the in-memory guard; the xmin loser's aggregate
        // SaveChanges throws DbUpdateConcurrencyException. The whole tx (incl. the cross-BC Session
        // INSERT) must roll back so no orphan Session survives, then map to the blocked-modal 409.
        var gameNight = CreatePublishedEvent();

        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gameNight);
        _mockMediator.Setup(m => m.Send(It.IsAny<GetUserByIdQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateOrganizerDto(gameNight.OrganizerId!.Value));
        _mockMediator.Setup(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateSessionResult(
                Guid.NewGuid(), "ABC123", [], GameNightEventId: gameNight.Id,
                GameNightWasCreated: false, AgentDefinitionId: null, ToolkitId: null));
        // #3636: il conflitto xmin emerge dal SaveChanges che ora è DENTRO la UoW, quindi si simula
        // facendo fallire ExecuteInTransactionAsync. Mockare SaveChangesAsync non avrebbe più
        // effetto: l'handler non lo chiama più direttamente.
        _mockUnitOfWork.Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<StartGameNightSessionResult>>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateConcurrencyException());

        var command = new StartGameNightSessionCommand(
            gameNight.Id, gameNight.GameIds[0], "Catan", gameNight.OrganizerId!.Value);

        // Act & Assert
        await Assert.ThrowsAsync<MaxLiveSessionsExceededException>(
            () => _handler.Handle(command, CancellationToken.None));

        // Il rollback è responsabilità della UoW (e testato lì): qui conta che l'handler mappi
        // l'eccezione al 409 e non prosegua con gli effetti post-commit.
        // The blocked start must NOT open live mode on a rolled-back session.
        _mockMediator.Verify(m => m.Send(It.IsAny<OpenSessionLiveModeCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // #4780: two starts that both pass the in-memory guard can also be told apart by the partial-unique
    // live-slot index (one InProgress link per night) instead of the xmin check. The loser then saw a raw
    // DbUpdateException (500) where go-live already answered the blocked-modal 409.
    [Fact]
    public async Task Handle_ConcurrentStartMeetsTheLiveSlotIndex_Throws409()
    {
        var gameNight = SetupStartableNight();
        _mockUnitOfWork.Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<StartGameNightSessionResult>>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(UniqueViolation(GameNightSessionEntityConfiguration.UniqueActiveIndexName));

        var command = new StartGameNightSessionCommand(
            gameNight.Id, gameNight.GameIds[0], "Catan", gameNight.OrganizerId!.Value);

        await Assert.ThrowsAsync<MaxLiveSessionsExceededException>(
            () => _handler.Handle(command, CancellationToken.None));
        _mockMediator.Verify(m => m.Send(It.IsAny<OpenSessionLiveModeCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // #4780: two starts can also meet at the per-night play-order index: both add a link with the same
    // PlayOrder, and that INSERT can fail before the xmin check or the live slot. Measured: with only the
    // live-slot catch the integration test of two concurrent starts got this raw DbUpdateException.
    [Fact]
    public async Task Handle_ConcurrentStartMeetsThePlayOrderIndex_ThrowsARetryableConflict()
    {
        var gameNight = SetupStartableNight();
        _mockUnitOfWork.Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<StartGameNightSessionResult>>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(UniqueViolation(GameNightSessionEntityConfiguration.PlayOrderIndexName));

        var command = new StartGameNightSessionCommand(
            gameNight.Id, gameNight.GameIds[0], "Catan", gameNight.OrganizerId!.Value);

        var thrown = await Assert.ThrowsAsync<ConflictException>(() => _handler.Handle(command, CancellationToken.None));
        Assert.Contains("Please retry", thrown.Message, StringComparison.Ordinal);
        _mockMediator.Verify(m => m.Send(It.IsAny<OpenSessionLiveModeCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_AnotherUniqueViolation_IsNotReadAsAGameAlreadyLive()
    {
        // Only the live-slot index means «a game is already live»: any other unique violation is a defect,
        // and must not reach the player as that message.
        var gameNight = SetupStartableNight();
        _mockUnitOfWork.Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<StartGameNightSessionResult>>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(UniqueViolation("ix_some_other_index"));

        var command = new StartGameNightSessionCommand(
            gameNight.Id, gameNight.GameIds[0], "Catan", gameNight.OrganizerId!.Value);

        await Assert.ThrowsAsync<DbUpdateException>(() => _handler.Handle(command, CancellationToken.None));
    }

    private GameNightEvent SetupStartableNight()
    {
        var gameNight = CreatePublishedEvent();
        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gameNight);
        _mockMediator.Setup(m => m.Send(It.IsAny<GetUserByIdQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateOrganizerDto(gameNight.OrganizerId!.Value));
        return gameNight;
    }

    private static DbUpdateException UniqueViolation(string constraintName) =>
        new("An error occurred while saving the entity changes.",
            new Npgsql.PostgresException(
                messageText: "duplicate key value violates unique constraint",
                severity: "ERROR",
                invariantSeverity: "ERROR",
                sqlState: Npgsql.PostgresErrorCodes.UniqueViolation,
                constraintName: constraintName));

    [Fact]
    public async Task Handle_SessionStartedAfterAdding()
    {
        // Arrange
        var gameNight = CreatePublishedEvent();
        var sessionId = Guid.NewGuid();

        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gameNight);

        _mockMediator.Setup(m => m.Send(It.IsAny<GetUserByIdQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateOrganizerDto(gameNight.OrganizerId!.Value));

        _mockMediator.Setup(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateSessionResult(
                sessionId,
                "DEF456",
                [],
                GameNightEventId: gameNight.Id,
                GameNightWasCreated: false,
                AgentDefinitionId: null,
                ToolkitId: null));

        var command = new StartGameNightSessionCommand(
            gameNight.Id, gameNight.GameIds[0], "Catan", gameNight.OrganizerId!.Value);

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert — session should be in InProgress status after Start
        var gns = gameNight.Sessions[0];
        Assert.Equal(GameNightSessionStatus.InProgress, gns.Status);
    }

    [Fact]
    public async Task Handle_NightWithAPendingDraft_StartsTheNewGame_AndLeavesTheDraftPending()
    {
        // #4780: StartCurrentSession took the FIRST pending link by play order — the planned draft, not the
        // game just added — while the live game was created for the new tracking Session.
        var gameNight = CreatePublishedEvent();
        var draftSessionId = Guid.NewGuid();
        gameNight.AddSession(draftSessionId, gameNight.GameIds[0], "Bozza pianificata");
        var sessionId = Guid.NewGuid();

        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gameNight);
        _mockMediator.Setup(m => m.Send(It.IsAny<GetUserByIdQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateOrganizerDto(gameNight.OrganizerId!.Value));
        _mockMediator.Setup(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateSessionResult(
                sessionId, "GHI789", [], GameNightEventId: gameNight.Id,
                GameNightWasCreated: false, AgentDefinitionId: null, ToolkitId: null));

        var result = await _handler.Handle(
            new StartGameNightSessionCommand(gameNight.Id, gameNight.GameIds[0], "Catan", gameNight.OrganizerId!.Value),
            CancellationToken.None);

        Assert.Equal(GameNightSessionStatus.InProgress, gameNight.Sessions.Single(s => s.SessionId == sessionId).Status);
        Assert.Equal(GameNightSessionStatus.Pending, gameNight.Sessions.Single(s => s.SessionId == draftSessionId).Status);
        Assert.Equal(2, result.PlayOrder);
    }

    [Fact]
    public async Task Handle_SecondSittingOnInProgressNight_Succeeds()
    {
        // SI-4 (#2635): a night already InProgress (first game played & completed) resuming for a 2nd
        // game. Before the AddSession relax this failed with 409 (Published-only guard) — the WS1
        // latent multi-game bug. EnsureCanStartSession passes (no live session), AddSession now
        // accepts an InProgress night, and the aggregate stays InProgress.
        var gameNight = CreatePublishedEvent();
        var firstSessionId = Guid.NewGuid();
        gameNight.AddSession(firstSessionId, gameNight.GameIds[0], "Catan");
        gameNight.StartCurrentSession();
        gameNight.HandleFirstSessionStarted(firstSessionId); // Published → InProgress (async #15 in prod)
        gameNight.CompleteCurrentSession(winnerId: null);     // first game done → no live session
        Assert.Equal(GameNightStatus.InProgress, gameNight.Status);

        var secondSessionId = Guid.NewGuid();
        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gameNight);
        _mockMediator.Setup(m => m.Send(It.IsAny<GetUserByIdQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateOrganizerDto(gameNight.OrganizerId!.Value));
        _mockMediator.Setup(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateSessionResult(
                secondSessionId, "SND222", [], GameNightEventId: gameNight.Id,
                GameNightWasCreated: false, AgentDefinitionId: null, ToolkitId: null));

        var command = new StartGameNightSessionCommand(
            gameNight.Id, gameNight.GameIds[1], "Dixit", gameNight.OrganizerId!.Value);

        var result = await _handler.Handle(command, CancellationToken.None);

        Assert.Equal(secondSessionId, result.SessionId);
        Assert.Equal(2, result.PlayOrder);
        Assert.Equal(2, gameNight.Sessions.Count);
        Assert.Equal(GameNightStatus.InProgress, gameNight.Status);
    }

    [Fact]
    public async Task Handle_SecondStartWhileFirstStillLive_Throws409MaxLive_NoSessionCreated()
    {
        // AC5: max-1-live holds on resume. A 2nd start while the first session is still InProgress is
        // rejected by EnsureCanStartSession (guard-before-create) — no cross-BC Session is minted.
        var gameNight = CreatePublishedEvent();
        var firstSessionId = Guid.NewGuid();
        gameNight.AddSession(firstSessionId, gameNight.GameIds[0], "Catan");
        gameNight.StartCurrentSession();                     // first session InProgress
        gameNight.HandleFirstSessionStarted(firstSessionId); // night InProgress

        _mockRepository.Setup(r => r.GetByIdAsync(gameNight.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gameNight);

        var command = new StartGameNightSessionCommand(
            gameNight.Id, gameNight.GameIds[1], "Dixit", gameNight.OrganizerId!.Value);

        await Assert.ThrowsAsync<MaxLiveSessionsExceededException>(
            () => _handler.Handle(command, CancellationToken.None));

        _mockMediator.Verify(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// #5158 — the strategy runs the work again after a transient failure. The night was read before the work, so
    /// the retry found the aggregate the failed attempt had already given an in-progress session, and StartSession
    /// refused the new one (MaxLiveSessionsExceeded, a 409). Every attempt now reads the night as it is stored.
    /// </summary>
    [Fact]
    [Trait("Issue", "5158")]
    public async Task Handle_RetriedAfterATransientFailure_StartsOnTheNightAsStored()
    {
        var organizerId = Guid.NewGuid();
        var gameId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();

        // A repository reads the stored night again on every call: a new aggregate, with nothing in progress.
        _mockRepository.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => CreatePublishedEvent(organizerId));
        var saved = new List<GameNightEvent>();
        _mockRepository.Setup(r => r.UpdateAsync(It.IsAny<GameNightEvent>(), It.IsAny<CancellationToken>()))
            .Callback<GameNightEvent, CancellationToken>((night, _) => saved.Add(night))
            .Returns(Task.CompletedTask);
        _mockMediator.Setup(m => m.Send(It.IsAny<GetUserByIdQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateOrganizerDto(organizerId));
        _mockMediator.Setup(m => m.Send(It.IsAny<CreateSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateSessionResult(sessionId, "ABC123", [], Guid.Empty, false, null, null));
        var unitOfWork = new Mock<IUnitOfWork>().SetupExecuteInTransactionRetriedOnce<StartGameNightSessionResult>();
        var handler = new StartGameNightSessionCommandHandler(
            _mockRepository.Object, _mockMediator.Object, unitOfWork.Object, _mockAutoSaveScheduler.Object);

        var result = await handler.Handle(
            new StartGameNightSessionCommand(Guid.NewGuid(), gameId, "Catan", organizerId), CancellationToken.None);

        Assert.Equal(sessionId, result.SessionId);
        Assert.Equal(2, saved.Count);
        Assert.NotSame(saved[0], saved[1]);
        Assert.Equal(GameNightSessionStatus.InProgress, Assert.Single(saved[1].Sessions).Status);
    }
}
