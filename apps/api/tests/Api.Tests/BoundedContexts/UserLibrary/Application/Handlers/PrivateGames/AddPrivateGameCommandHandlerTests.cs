using Api.BoundedContexts.SharedGameCatalog.Domain.Aggregates;
using Api.BoundedContexts.SystemConfiguration.Domain.ValueObjects;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.BoundedContexts.UserLibrary.Application.Commands.PrivateGames;
using Api.BoundedContexts.UserLibrary.Domain.Entities;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.BoundedContexts.UserLibrary.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Domain.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.SharedKernel.Services;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.UserLibrary.Application.Handlers.PrivateGames;

/// <summary>
/// Comprehensive unit tests for AddPrivateGameCommandHandler.
/// Issue #3670: Phase 9 - Testing &amp; Polish.
/// Tests: Manual/BGG creation, auto-redirect, duplicate prevention, validation.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "UserLibrary")]
public sealed class AddPrivateGameCommandHandlerTests
{
    private readonly Mock<IPrivateGameRepository> _privateGameRepositoryMock;
    private readonly Mock<IUserLibraryRepository> _userLibraryRepositoryMock;
    private readonly Mock<ISharedGameRepository> _sharedGameRepositoryMock;
    private readonly Mock<ITierEnforcementService> _tierEnforcementServiceMock;
    private readonly Mock<IUnitOfWork> _unitOfWorkMock;
    private readonly Mock<ILogger<AddPrivateGameCommandHandler>> _loggerMock;
    private readonly AddPrivateGameCommandHandler _handler;

    public AddPrivateGameCommandHandlerTests()
    {
        _privateGameRepositoryMock = new Mock<IPrivateGameRepository>();
        _userLibraryRepositoryMock = new Mock<IUserLibraryRepository>();
        _sharedGameRepositoryMock = new Mock<ISharedGameRepository>();
        _tierEnforcementServiceMock = new Mock<ITierEnforcementService>();
        _unitOfWorkMock = new Mock<IUnitOfWork>();
        // #4978: a free-tier user with no private games, unless a test says otherwise (the count mock answers 0).
        _tierEnforcementServiceMock
            .Setup(s => s.GetLimitsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TierLimits.FreeTier);
        // #5020: the count and the insert run in one transaction (PrivateGameQuota); the mock runs the work.
        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task> work, CancellationToken ct) => work(ct));
        _loggerMock = new Mock<ILogger<AddPrivateGameCommandHandler>>();

        _handler = new AddPrivateGameCommandHandler(
            _privateGameRepositoryMock.Object,
            _userLibraryRepositoryMock.Object,
            _sharedGameRepositoryMock.Object,
            _tierEnforcementServiceMock.Object,
            _unitOfWorkMock.Object,
            _loggerMock.Object);
    }

    #region Constructor Tests

    [Fact]
    public void Constructor_NullPrivateGameRepository_ThrowsArgumentNullException()
    {
        // Act & Assert
        var act = () =>
            new AddPrivateGameCommandHandler(
                null!,
                _userLibraryRepositoryMock.Object,
                _sharedGameRepositoryMock.Object,
                _tierEnforcementServiceMock.Object,
                _unitOfWorkMock.Object,
                _loggerMock.Object);
        var exception = act.Should().Throw<ArgumentNullException>().Which;

        exception.ParamName.Should().Be("privateGameRepository");
    }

    [Fact]
    public void Constructor_NullUserLibraryRepository_ThrowsArgumentNullException()
    {
        // Act & Assert
        var act2 = () =>
            new AddPrivateGameCommandHandler(
                _privateGameRepositoryMock.Object,
                null!,
                _sharedGameRepositoryMock.Object,
                _tierEnforcementServiceMock.Object,
                _unitOfWorkMock.Object,
                _loggerMock.Object);
        var exception = act2.Should().Throw<ArgumentNullException>().Which;

        exception.ParamName.Should().Be("userLibraryRepository");
    }

    [Fact]
    public void Constructor_NullSharedGameRepository_ThrowsArgumentNullException()
    {
        // Act & Assert
        var act3 = () =>
            new AddPrivateGameCommandHandler(
                _privateGameRepositoryMock.Object,
                _userLibraryRepositoryMock.Object,
                null!,
                _tierEnforcementServiceMock.Object,
                _unitOfWorkMock.Object,
                _loggerMock.Object);
        var exception = act3.Should().Throw<ArgumentNullException>().Which;

        exception.ParamName.Should().Be("sharedGameRepository");
    }

    [Fact]
    public void Constructor_NullUnitOfWork_ThrowsArgumentNullException()
    {
        // Act & Assert
        var act4 = () =>
            new AddPrivateGameCommandHandler(
                _privateGameRepositoryMock.Object,
                _userLibraryRepositoryMock.Object,
                _sharedGameRepositoryMock.Object,
                _tierEnforcementServiceMock.Object,
                null!,
                _loggerMock.Object);
        var exception = act4.Should().Throw<ArgumentNullException>().Which;

        exception.ParamName.Should().Be("unitOfWork");
    }

    [Fact]
    public void Constructor_NullTierEnforcementService_ThrowsArgumentNullException()
    {
        // Act & Assert
        var act = () =>
            new AddPrivateGameCommandHandler(
                _privateGameRepositoryMock.Object,
                _userLibraryRepositoryMock.Object,
                _sharedGameRepositoryMock.Object,
                null!,
                _unitOfWorkMock.Object,
                _loggerMock.Object);
        var exception = act.Should().Throw<ArgumentNullException>().Which;

        exception.ParamName.Should().Be("tierEnforcementService");
    }

    [Fact]
    public void Constructor_NullLogger_ThrowsArgumentNullException()
    {
        // Act & Assert
        var act5 = () =>
            new AddPrivateGameCommandHandler(
                _privateGameRepositoryMock.Object,
                _userLibraryRepositoryMock.Object,
                _sharedGameRepositoryMock.Object,
                _tierEnforcementServiceMock.Object,
                _unitOfWorkMock.Object,
                null!);
        var exception = act5.Should().Throw<ArgumentNullException>().Which;

        exception.ParamName.Should().Be("logger");
    }

    #endregion

    #region Private Game Quota Tests (#4978)

    private static AddPrivateGameCommand ManualCommand(Guid userId) => new(
        UserId: userId,
        Source: "Manual",
        BggId: null,
        Title: "Quota Game",
        MinPlayers: 2,
        MaxPlayers: 4);

    [Theory]
    [InlineData(3)] // exactly the free-tier limit
    [InlineData(4)] // over it: a limit lowered after the games were created
    public async Task Handle_UserAtOrOverTheTierLimit_ThrowsPrivateGameQuotaExceededAndCreatesNothing(int owned)
    {
        // Arrange
        var userId = Guid.NewGuid();
        _privateGameRepositoryMock
            .Setup(r => r.CountByOwnerIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(owned);

        // Act
        var act = () => _handler.Handle(ManualCommand(userId), CancellationToken.None);

        // Assert
        var exception = (await act.Should().ThrowAsync<PrivateGameQuotaExceededException>()).Which;
        exception.StatusCode.Should().Be(402);
        exception.ErrorCode.Should().Be("PRIVATE_GAME_QUOTA_EXCEEDED");
        exception.MaxAllowed.Should().Be(TierLimits.FreeTier.MaxPrivateGames);
        // #5397 (#5286): the reason says what to do and offers no plan.
        exception.Message.Should().EndWith("the maximum on your current plan. Delete one to add another.")
            .And.NotContainEquivalentOf("upgrade").And.NotContainEquivalentOf("premium");
        _privateGameRepositoryMock.Verify(
            r => r.AddAsync(It.IsAny<PrivateGame>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _userLibraryRepositoryMock.Verify(
            r => r.AddForPrivateGameAsync(It.IsAny<UserLibraryEntry>(), It.IsAny<CancellationToken>()),
            Times.Never);
        // #5020: the count that refused is the one under the owner's lock.
        _privateGameRepositoryMock.Verify(r => r.LockOwnerQuotaAsync(userId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_UserOneBelowTheTierLimit_CreatesTheGame()
    {
        // Arrange
        var userId = Guid.NewGuid();
        _privateGameRepositoryMock
            .Setup(r => r.CountByOwnerIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TierLimits.FreeTier.MaxPrivateGames - 1);

        // Act
        var result = await _handler.Handle(ManualCommand(userId), CancellationToken.None);

        // Assert
        result.Title.Should().Be("Quota Game");
        _privateGameRepositoryMock.Verify(
            r => r.AddAsync(It.IsAny<PrivateGame>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_TheLimitComesFromTheUsersTier_NotFromTheFreeTier()
    {
        // Arrange: as many games as the free tier allows, on a tier that allows more.
        var userId = Guid.NewGuid();
        _tierEnforcementServiceMock
            .Setup(s => s.GetLimitsAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TierLimits.PremiumTier);
        _privateGameRepositoryMock
            .Setup(r => r.CountByOwnerIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TierLimits.FreeTier.MaxPrivateGames);

        // Act
        var result = await _handler.Handle(ManualCommand(userId), CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        _privateGameRepositoryMock.Verify(
            r => r.AddAsync(It.IsAny<PrivateGame>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region Manual Game Creation Tests

    [Fact]
    public async Task Handle_ManualGameWithRequiredFields_CreatesSuccessfully()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var command = new AddPrivateGameCommand(
            UserId: userId,
            Source: "Manual",
            BggId: null,
            Title: "My Custom Game",
            MinPlayers: 2,
            MaxPlayers: 4);

        _privateGameRepositoryMock
            .Setup(r => r.AddAsync(It.IsAny<PrivateGame>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Title.Should().Be("My Custom Game");
        result.Source.Should().Be("Manual");
        result.MinPlayers.Should().Be(2);
        result.MaxPlayers.Should().Be(4);
        result.BggId.Should().BeNull();
        result.OwnerId.Should().Be(userId);
        result.CanProposeToCatalog.Should().BeFalse(); // Manual games can't be proposed

        _privateGameRepositoryMock.Verify(
            r => r.AddAsync(It.IsAny<PrivateGame>(), It.IsAny<CancellationToken>()),
            Times.Once);
        // #5020: saved by the transaction that also counted, not by a SaveChangesAsync of its own.
        _unitOfWorkMock.Verify(
            u => u.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_ManualGameWithAllOptionalFields_CreatesSuccessfully()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var command = new AddPrivateGameCommand(
            UserId: userId,
            Source: "Manual",
            BggId: null,
            Title: "Detailed Custom Game",
            MinPlayers: 1,
            MaxPlayers: 6,
            YearPublished: 2023,
            Description: "A detailed description",
            PlayingTimeMinutes: 90,
            MinAge: 12,
            ComplexityRating: 3.5m);

        _privateGameRepositoryMock
            .Setup(r => r.AddAsync(It.IsAny<PrivateGame>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.YearPublished.Should().Be(2023);
        result.Description.Should().Be("A detailed description");
        result.PlayingTimeMinutes.Should().Be(90);
        result.MinAge.Should().Be(12);
        result.ComplexityRating.Should().Be(3.5m);
        result.ImageUrl.Should().BeNull(); // BGG freeze #2123: no external URL input; cover is null at creation
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("MANUAL")]
    [InlineData("Manual")]
    public async Task Handle_ManualSourceCaseInsensitive_CreatesSuccessfully(string source)
    {
        // Arrange
        var command = new AddPrivateGameCommand(
            UserId: Guid.NewGuid(),
            Source: source,
            BggId: null,
            Title: "Test Game",
            MinPlayers: 2,
            MaxPlayers: 4);

        _privateGameRepositoryMock
            .Setup(r => r.AddAsync(It.IsAny<PrivateGame>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Source.Should().Be("Manual");
    }

    #endregion

    #region BGG Game Creation Tests

    [Fact]
    public async Task Handle_BggGameWithAllFields_CreatesSuccessfully()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var command = new AddPrivateGameCommand(
            UserId: userId,
            Source: "BoardGameGeek",
            BggId: 12345,
            Title: "Imported BGG Game",
            MinPlayers: 2,
            MaxPlayers: 5,
            YearPublished: 2020,
            Description: "A game from BGG",
            PlayingTimeMinutes: 120,
            MinAge: 14,
            ComplexityRating: 4.2m);

        _sharedGameRepositoryMock
            .Setup(r => r.GetByBggIdAsync(12345, It.IsAny<CancellationToken>()))
            .ReturnsAsync((SharedGame?)null);

        _privateGameRepositoryMock
            .Setup(r => r.ExistsByOwnerAndBggIdAsync(userId, 12345, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        _privateGameRepositoryMock
            .Setup(r => r.AddAsync(It.IsAny<PrivateGame>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Title.Should().Be("Imported BGG Game");
        result.Source.Should().Be("BoardGameGeek");
        result.BggId.Should().Be(12345);
        result.ThumbnailUrl.Should().BeNull(); // BGG freeze #2123: no external URL input; cover is null at creation
        result.CanProposeToCatalog.Should().BeTrue(); // BGG games can be proposed
    }

    [Theory]
    [InlineData("boardgamegeek")]
    [InlineData("BOARDGAMEGEEK")]
    [InlineData("BoardGameGeek")]
    public async Task Handle_BggSourceCaseInsensitive_CreatesSuccessfully(string source)
    {
        // Arrange
        var command = new AddPrivateGameCommand(
            UserId: Guid.NewGuid(),
            Source: source,
            BggId: 99999,
            Title: "Test BGG Game",
            MinPlayers: 2,
            MaxPlayers: 4);

        _sharedGameRepositoryMock
            .Setup(r => r.GetByBggIdAsync(99999, It.IsAny<CancellationToken>()))
            .ReturnsAsync((SharedGame?)null);

        _privateGameRepositoryMock
            .Setup(r => r.ExistsByOwnerAndBggIdAsync(It.IsAny<Guid>(), 99999, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        _privateGameRepositoryMock
            .Setup(r => r.AddAsync(It.IsAny<PrivateGame>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Source.Should().Be("BoardGameGeek");
    }

    #endregion

    #region Auto-Redirect Tests (BggId exists in SharedCatalog)

    [Fact]
    public async Task Handle_BggIdExistsInSharedCatalog_ThrowsConflictException()
    {
        // Arrange
        var existingSharedGameId = Guid.NewGuid();
        var command = new AddPrivateGameCommand(
            UserId: Guid.NewGuid(),
            Source: "BoardGameGeek",
            BggId: 12345,
            Title: "Already in Catalog",
            MinPlayers: 2,
            MaxPlayers: 4);

        var existingSharedGame = SharedGame.Create(
            title: "Existing Shared Game",
            yearPublished: 2020,
            description: "Test description",
            minPlayers: 2,
            maxPlayers: 4,
            playingTimeMinutes: 60,
            minAge: 10,
            complexityRating: 2.5m,
            averageRating: 7.5m,
            imageUrl: "https://example.com/image.jpg",
            thumbnailUrl: "https://example.com/thumb.jpg",
            rules: null,
            createdBy: Guid.NewGuid(),
            bggId: 12345);

        _sharedGameRepositoryMock
            .Setup(r => r.GetByBggIdAsync(12345, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingSharedGame);

        // Act & Assert
        var act6 = () =>
            _handler.Handle(command, CancellationToken.None);
        var exception = (await act6.Should().ThrowAsync<ConflictException>()).Which;

        exception.Message.Should().Contain("already exists in the shared catalog");
        exception.Message.Should().Contain("12345");

        _privateGameRepositoryMock.Verify(
            r => r.AddAsync(It.IsAny<PrivateGame>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    #endregion

    #region Duplicate Prevention Tests

    [Fact]
    public async Task Handle_DuplicateBggIdForSameUser_ThrowsConflictException()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var command = new AddPrivateGameCommand(
            UserId: userId,
            Source: "BoardGameGeek",
            BggId: 12345,
            Title: "Duplicate Game",
            MinPlayers: 2,
            MaxPlayers: 4);

        _sharedGameRepositoryMock
            .Setup(r => r.GetByBggIdAsync(12345, It.IsAny<CancellationToken>()))
            .ReturnsAsync((SharedGame?)null);

        _privateGameRepositoryMock
            .Setup(r => r.ExistsByOwnerAndBggIdAsync(userId, 12345, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true); // Already exists

        // Act & Assert
        var act7 = () =>
            _handler.Handle(command, CancellationToken.None);
        var exception = (await act7.Should().ThrowAsync<ConflictException>()).Which;

        exception.Message.Should().Contain("already have a private game");
        exception.Message.Should().Contain("12345");

        _privateGameRepositoryMock.Verify(
            r => r.AddAsync(It.IsAny<PrivateGame>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_SameBggIdDifferentUser_CreatesSuccessfully()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var command = new AddPrivateGameCommand(
            UserId: userId,
            Source: "BoardGameGeek",
            BggId: 12345,
            Title: "Same BGG Different User",
            MinPlayers: 2,
            MaxPlayers: 4);

        _sharedGameRepositoryMock
            .Setup(r => r.GetByBggIdAsync(12345, It.IsAny<CancellationToken>()))
            .ReturnsAsync((SharedGame?)null);

        // Different user has this BggId, but current user doesn't
        _privateGameRepositoryMock
            .Setup(r => r.ExistsByOwnerAndBggIdAsync(userId, 12345, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        _privateGameRepositoryMock
            .Setup(r => r.AddAsync(It.IsAny<PrivateGame>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.BggId.Should().Be(12345);
    }

    #endregion

    #region Validation Error Tests

    [Fact]
    public async Task Handle_InvalidSource_ThrowsDomainException()
    {
        // Arrange
        var command = new AddPrivateGameCommand(
            UserId: Guid.NewGuid(),
            Source: "InvalidSource",
            BggId: null,
            Title: "Test Game",
            MinPlayers: 2,
            MaxPlayers: 4);

        // Act & Assert
        var act8 = () =>
            _handler.Handle(command, CancellationToken.None);
        var exception = (await act8.Should().ThrowAsync<DomainException>()).Which;

        exception.Message.Should().Contain("Invalid source");
        exception.Message.Should().Contain("InvalidSource");
    }

    [Fact]
    public async Task Handle_BggSourceWithoutBggId_ThrowsDomainException()
    {
        // Arrange
        var command = new AddPrivateGameCommand(
            UserId: Guid.NewGuid(),
            Source: "BoardGameGeek",
            BggId: null, // Missing BggId
            Title: "Test Game",
            MinPlayers: 2,
            MaxPlayers: 4);

        // Act & Assert
        var act9 = () =>
            _handler.Handle(command, CancellationToken.None);
        var exception = (await act9.Should().ThrowAsync<DomainException>()).Which;

        exception.Message.Should().Contain("BoardGameGeek source requires BggId");
    }

    [Fact]
    public async Task Handle_NullCommand_ThrowsArgumentNullException()
    {
        // Act & Assert
        var act10 = () =>
            _handler.Handle(null!, CancellationToken.None);
        await act10.Should().ThrowAsync<ArgumentNullException>();
    }

    #endregion

    #region DTO Mapping Tests

    [Fact]
    public async Task Handle_CreatedGame_MapsAllFieldsToDto()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var command = new AddPrivateGameCommand(
            UserId: userId,
            Source: "BoardGameGeek",
            BggId: 55555,
            Title: "Complete Mapping Test",
            MinPlayers: 1,
            MaxPlayers: 8,
            YearPublished: 2021,
            Description: "Full description for mapping test",
            PlayingTimeMinutes: 180,
            MinAge: 10,
            ComplexityRating: 2.8m);

        _sharedGameRepositoryMock
            .Setup(r => r.GetByBggIdAsync(55555, It.IsAny<CancellationToken>()))
            .ReturnsAsync((SharedGame?)null);

        _privateGameRepositoryMock
            .Setup(r => r.ExistsByOwnerAndBggIdAsync(userId, 55555, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        _privateGameRepositoryMock
            .Setup(r => r.AddAsync(It.IsAny<PrivateGame>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert - Verify all fields are mapped correctly
        result.Should().NotBeNull();
        result.Id.Should().NotBeEmpty();
        result.OwnerId.Should().Be(userId);
        result.Source.Should().Be("BoardGameGeek");
        result.BggId.Should().Be(55555);
        result.Title.Should().Be("Complete Mapping Test");
        result.YearPublished.Should().Be(2021);
        result.Description.Should().Be("Full description for mapping test");
        result.MinPlayers.Should().Be(1);
        result.MaxPlayers.Should().Be(8);
        result.PlayingTimeMinutes.Should().Be(180);
        result.MinAge.Should().Be(10);
        result.ComplexityRating.Should().Be(2.8m);
        result.ImageUrl.Should().BeNull(); // BGG freeze #2123: no external URL input; cover is null at creation
        result.ThumbnailUrl.Should().BeNull(); // BGG freeze #2123: no external URL input; cover is null at creation
        result.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
        result.UpdatedAt.Should().BeNull();
        result.BggSyncedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5)); // BGG games have sync time
        result.CanProposeToCatalog.Should().BeTrue();
    }

    #endregion

    #region Command Record Tests

    [Fact]
    public void AddPrivateGameCommand_Manual_CreatesWithRequiredProperties()
    {
        // Arrange
        var userId = Guid.NewGuid();

        // Act
        var command = new AddPrivateGameCommand(
            UserId: userId,
            Source: "Manual",
            BggId: null,
            Title: "My Custom Game",
            MinPlayers: 2,
            MaxPlayers: 4);

        // Assert
        command.UserId.Should().Be(userId);
        command.Source.Should().Be("Manual");
        command.BggId.Should().BeNull();
        command.Title.Should().Be("My Custom Game");
        command.MinPlayers.Should().Be(2);
        command.MaxPlayers.Should().Be(4);
        command.YearPublished.Should().BeNull();
        command.Description.Should().BeNull();
    }

    [Fact]
    public void AddPrivateGameCommand_Manual_CreatesWithAllOptionalProperties()
    {
        // Arrange
        var userId = Guid.NewGuid();

        // Act
        var command = new AddPrivateGameCommand(
            UserId: userId,
            Source: "Manual",
            BggId: null,
            Title: "Detailed Custom Game",
            MinPlayers: 1,
            MaxPlayers: 6,
            YearPublished: 2023,
            Description: "A custom game with full details",
            PlayingTimeMinutes: 90,
            MinAge: 12,
            ComplexityRating: 3.5m);

        // Assert
        command.YearPublished.Should().Be(2023);
        command.Description.Should().Be("A custom game with full details");
        command.PlayingTimeMinutes.Should().Be(90);
        command.MinAge.Should().Be(12);
        command.ComplexityRating.Should().Be(3.5m);
    }

    [Fact]
    public void AddPrivateGameCommand_BoardGameGeek_CreatesWithBggId()
    {
        // Arrange
        var userId = Guid.NewGuid();

        // Act
        var command = new AddPrivateGameCommand(
            UserId: userId,
            Source: "BoardGameGeek",
            BggId: 12345,
            Title: "BGG Imported Game",
            MinPlayers: 2,
            MaxPlayers: 5);

        // Assert
        command.Source.Should().Be("BoardGameGeek");
        command.BggId.Should().Be(12345);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 4)]
    [InlineData(1, 100)]
    public void AddPrivateGameCommand_ValidPlayerCounts_CreatesSuccessfully(int minPlayers, int maxPlayers)
    {
        // Act
        var command = new AddPrivateGameCommand(
            UserId: Guid.NewGuid(),
            Source: "Manual",
            BggId: null,
            Title: "Test Game",
            MinPlayers: minPlayers,
            MaxPlayers: maxPlayers);

        // Assert
        command.MinPlayers.Should().Be(minPlayers);
        command.MaxPlayers.Should().Be(maxPlayers);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(2.5)]
    [InlineData(5.0)]
    public void AddPrivateGameCommand_ValidComplexityRating_CreatesSuccessfully(decimal rating)
    {
        // Act
        var command = new AddPrivateGameCommand(
            UserId: Guid.NewGuid(),
            Source: "Manual",
            BggId: null,
            Title: "Test Game",
            MinPlayers: 2,
            MaxPlayers: 4,
            ComplexityRating: rating);

        // Assert
        command.ComplexityRating.Should().Be(rating);
    }

    #endregion
}
