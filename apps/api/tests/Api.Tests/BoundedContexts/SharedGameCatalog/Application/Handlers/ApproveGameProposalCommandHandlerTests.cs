using Api.BoundedContexts.DocumentProcessing.Infrastructure.Services;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands.ApproveGameProposal;
using Api.BoundedContexts.SharedGameCatalog.Application.DTOs;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Aggregates;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Enums;
using Api.BoundedContexts.SharedGameCatalog.Domain.Exceptions;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.BoundedContexts.UserLibrary.Domain.Entities;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.BoundedContexts.UserLibrary.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using FluentAssertions;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Application.Handlers;

[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
public class ApproveGameProposalCommandHandlerTests
{
    private readonly Mock<IShareRequestRepository> _shareRequestRepoMock;
    private readonly Mock<IPrivateGameRepository> _privateGameRepoMock;
    private readonly Mock<ISharedGameRepository> _sharedGameRepoMock;
    private readonly Mock<IShareRequestDocumentService> _documentServiceMock;
    private readonly Mock<IUnitOfWork> _unitOfWorkMock;
    private readonly Mock<IContributorRepository> _contributorRepoMock = new();
    private readonly List<Contributor> _recordedContributors = [];
    private readonly Mock<ILogger<ApproveGameProposalCommandHandler>> _loggerMock;
    private readonly ApproveGameProposalCommandHandler _handler;

    private static readonly Guid TestAdminId = Guid.NewGuid();
    private static readonly Guid TestUserId = Guid.NewGuid();
    private static readonly Guid TestPrivateGameId = Guid.NewGuid();

    public ApproveGameProposalCommandHandlerTests()
    {
        _shareRequestRepoMock = new Mock<IShareRequestRepository>();
        _privateGameRepoMock = new Mock<IPrivateGameRepository>();
        _sharedGameRepoMock = new Mock<ISharedGameRepository>();
        _documentServiceMock = new Mock<IShareRequestDocumentService>();
        _unitOfWorkMock = new Mock<IUnitOfWork>();
        _loggerMock = new Mock<ILogger<ApproveGameProposalCommandHandler>>();
        // #5139: the contributor the approval records, new in these tests (no contributor exists).
        _contributorRepoMock
            .Setup(r => r.AddAsync(It.IsAny<Contributor>(), It.IsAny<CancellationToken>()))
            .Callback<Contributor, CancellationToken>((c, _) => _recordedContributors.Add(c))
            .Returns(Task.CompletedTask);

        _handler = new ApproveGameProposalCommandHandler(
            _shareRequestRepoMock.Object,
            _privateGameRepoMock.Object,
            _sharedGameRepoMock.Object,
            _documentServiceMock.Object,
            _contributorRepoMock.Object,
            _unitOfWorkMock.Object,
            Mock.Of<ISharedGameCacheInvalidator>(),
            _loggerMock.Object);
    }

    [Fact]
    public void Constructor_CreatesCommandWithAllProperties()
    {
        // Arrange & Act
        var command = new ApproveGameProposalCommand(
            ShareRequestId: Guid.NewGuid(),
            AdminId: TestAdminId,
            ApprovalAction: ProposalApprovalAction.ApproveAsNew,
            TargetSharedGameId: null,
            AdminNotes: "Test notes");

        // Assert
        command.ShareRequestId.Should().NotBe(Guid.Empty);
        command.AdminId.Should().Be(TestAdminId);
        command.ApprovalAction.Should().Be(ProposalApprovalAction.ApproveAsNew);
        command.TargetSharedGameId.Should().BeNull();
        command.AdminNotes.Should().Be("Test notes");
    }

    [Fact]
    public async Task Handle_WithNonExistentShareRequest_ThrowsNotFoundException()
    {
        // Arrange
        var command = new ApproveGameProposalCommand(
            ShareRequestId: Guid.NewGuid(),
            AdminId: TestAdminId,
            ApprovalAction: ProposalApprovalAction.ApproveAsNew,
            TargetSharedGameId: null,
            AdminNotes: null);

        _shareRequestRepoMock
            .Setup(r => r.GetByIdForUpdateAsync(command.ShareRequestId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ShareRequest?)null);

        // Act & Assert
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Handle_WithNonProposalShareRequest_ThrowsConflictException()
    {
        // Arrange
        var shareRequest = ShareRequest.Create(
            TestUserId,
            TestPrivateGameId,
            ContributionType.NewGame, // Not a NewGameProposal
            "Test notes");
        shareRequest.StartReview(TestAdminId);

        var command = new ApproveGameProposalCommand(
            ShareRequestId: shareRequest.Id,
            AdminId: TestAdminId,
            ApprovalAction: ProposalApprovalAction.ApproveAsNew,
            TargetSharedGameId: null,
            AdminNotes: null);

        _shareRequestRepoMock
            .Setup(r => r.GetByIdForUpdateAsync(command.ShareRequestId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(shareRequest);

        // Act & Assert - Handler throws ConflictException (409) for non-proposal requests
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ConflictException>();
    }

    [Fact]
    public async Task Handle_ProposalWithoutAPrivateGame_ThrowsConflictException()
    {
        // #5076: a NewGameProposal written by ShareRequest.Create carries a SourceGameId and no private game. The
        // handler used to read that id as a UserLibraryEntry; there is nothing to approve, so it is a conflict.
        var shareRequest = ShareRequest.Create(TestUserId, Guid.NewGuid(), ContributionType.NewGameProposal);
        shareRequest.StartReview(TestAdminId);
        _shareRequestRepoMock
            .Setup(r => r.GetByIdForUpdateAsync(shareRequest.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(shareRequest);

        var act = () => _handler.Handle(
            new ApproveGameProposalCommand(shareRequest.Id, TestAdminId, ProposalApprovalAction.ApproveAsNew, null, null),
            TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ConflictException>().WithMessage("*no proposed private game*");
        _privateGameRepoMock.Verify(
            r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithNonExistentPrivateGame_ThrowsNotFoundException()
    {
        // The proposal's private game is gone (deleted after the proposal was sent): nothing is approved.
        var shareRequest = CreateShareRequestInReview();
        _shareRequestRepoMock
            .Setup(r => r.GetByIdForUpdateAsync(shareRequest.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(shareRequest);
        _privateGameRepoMock
            .Setup(r => r.GetByIdAsync(TestPrivateGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((PrivateGame?)null);

        var act = () => _handler.Handle(
            new ApproveGameProposalCommand(shareRequest.Id, TestAdminId, ProposalApprovalAction.ApproveAsNew, null, null),
            TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<NotFoundException>();
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithApproveAsNew_CreatesNewSharedGameAndApprovesRequest()
    {
        // Arrange
        var shareRequest = CreateShareRequestInReview();
        var privateGame = CreatePrivateGame();

        var command = new ApproveGameProposalCommand(
            ShareRequestId: shareRequest.Id,
            AdminId: TestAdminId,
            ApprovalAction: ProposalApprovalAction.ApproveAsNew,
            TargetSharedGameId: null,
            AdminNotes: "Looks great!");

        _shareRequestRepoMock
            .Setup(r => r.GetByIdForUpdateAsync(command.ShareRequestId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(shareRequest);

        _privateGameRepoMock
            .Setup(r => r.GetByIdAsync(TestPrivateGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(privateGame);

        SharedGame? capturedSharedGame = null;
        _sharedGameRepoMock
            .Setup(r => r.AddAsync(It.IsAny<SharedGame>(), It.IsAny<CancellationToken>()))
            .Callback<SharedGame, CancellationToken>((g, _) => capturedSharedGame = g)
            .Returns(Task.CompletedTask);

        ShareRequest? capturedRequest = null;
        _shareRequestRepoMock
            .Setup(r => r.Update(It.IsAny<ShareRequest>()))
            .Callback<ShareRequest>(r => capturedRequest = r);

        // Act
        var response = await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert
        response.Should().NotBeNull();
        response.ShareRequestId.Should().Be(shareRequest.Id);
        response.Status.Should().Be(ShareRequestStatus.Approved);

        // Verify new SharedGame was created
        _sharedGameRepoMock.Verify(r => r.AddAsync(It.IsAny<SharedGame>(), It.IsAny<CancellationToken>()), Times.Once);
        capturedSharedGame.Should().NotBeNull();
        capturedSharedGame.Title.Should().Be(privateGame.Title);
        capturedSharedGame.BggId.Should().Be(privateGame.BggId);

        // Verify ShareRequest was approved
        _shareRequestRepoMock.Verify(r => r.Update(It.IsAny<ShareRequest>()), Times.Once);
        capturedRequest.Should().NotBeNull();
        capturedRequest.Status.Should().Be(ShareRequestStatus.Approved);
        capturedRequest.TargetSharedGameId.Should().Be(capturedSharedGame.Id);

        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WithMergeKnowledgeBase_DoesNotCreateNewGame()
    {
        // Arrange
        var shareRequest = CreateShareRequestInReview();
        var privateGame = CreatePrivateGame();
        var existingGame = SharedGame.Create("Existing Game", 2020, "An existing game", 2, 4, 60, 10, 2.5m, null, "https://example.com/image.jpg", "https://example.com/thumb.jpg", null, TestUserId, null);

        var command = new ApproveGameProposalCommand(
            ShareRequestId: shareRequest.Id,
            AdminId: TestAdminId,
            ApprovalAction: ProposalApprovalAction.MergeKnowledgeBase,
            TargetSharedGameId: existingGame.Id,
            AdminNotes: "Merging PDFs");

        _shareRequestRepoMock
            .Setup(r => r.GetByIdForUpdateAsync(command.ShareRequestId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(shareRequest);

        _privateGameRepoMock
            .Setup(r => r.GetByIdAsync(TestPrivateGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(privateGame);

        _sharedGameRepoMock
            .Setup(r => r.GetByIdAsync(existingGame.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingGame);

        ShareRequest? capturedRequest = null;
        _shareRequestRepoMock
            .Setup(r => r.Update(It.IsAny<ShareRequest>()))
            .Callback<ShareRequest>(r => capturedRequest = r);

        // Act
        var response = await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert
        response.Should().NotBeNull();
        response.TargetSharedGameId.Should().Be(existingGame.Id);

        // Verify NO new SharedGame was created
        _sharedGameRepoMock.Verify(r => r.AddAsync(It.IsAny<SharedGame>(), It.IsAny<CancellationToken>()), Times.Never);

        // Verify ShareRequest was approved with existing game ID
        capturedRequest.Should().NotBeNull();
        capturedRequest.Status.Should().Be(ShareRequestStatus.Approved);
        capturedRequest.TargetSharedGameId.Should().Be(existingGame.Id);

        // #5139: merging into an existing game is a contribution to it, not its authorship.
        var contributor = _recordedContributors.Should().ContainSingle().Subject;
        contributor.SharedGameId.Should().Be(existingGame.Id);
        contributor.IsPrimaryContributor.Should().BeFalse();
        contributor.Contributions.Should().ContainSingle()
            .Which.Type.Should().NotBe(ContributionRecordType.InitialSubmission);
    }

    [Fact]
    public async Task Handle_WithMergeKnowledgeBase_NonExistentTargetGame_ThrowsNotFoundException()
    {
        // Arrange
        var shareRequest = CreateShareRequestInReview();
        var privateGame = CreatePrivateGame();

        var command = new ApproveGameProposalCommand(
            ShareRequestId: shareRequest.Id,
            AdminId: TestAdminId,
            ApprovalAction: ProposalApprovalAction.MergeKnowledgeBase,
            TargetSharedGameId: Guid.NewGuid(), // Non-existent game
            AdminNotes: null);

        _shareRequestRepoMock
            .Setup(r => r.GetByIdForUpdateAsync(command.ShareRequestId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(shareRequest);

        _privateGameRepoMock
            .Setup(r => r.GetByIdAsync(TestPrivateGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(privateGame);

        _sharedGameRepoMock
            .Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SharedGame?)null);

        // Act & Assert
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Handle_WithApproveAsVariant_CreatesGameWithVariantSuffix()
    {
        // Arrange
        var shareRequest = CreateShareRequestInReview();
        var privateGame = CreatePrivateGame();
        var baseGame = SharedGame.Create("Base Game", 2020, "A base game", 2, 4, 60, 10, 2.5m, null, "https://example.com/image.jpg", "https://example.com/thumb.jpg", null, TestUserId, null);

        var command = new ApproveGameProposalCommand(
            ShareRequestId: shareRequest.Id,
            AdminId: TestAdminId,
            ApprovalAction: ProposalApprovalAction.ApproveAsVariant,
            TargetSharedGameId: baseGame.Id,
            AdminNotes: "Variant edition");

        _shareRequestRepoMock
            .Setup(r => r.GetByIdForUpdateAsync(command.ShareRequestId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(shareRequest);

        _privateGameRepoMock
            .Setup(r => r.GetByIdAsync(TestPrivateGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(privateGame);

        _sharedGameRepoMock
            .Setup(r => r.GetByIdAsync(baseGame.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(baseGame);

        SharedGame? capturedSharedGame = null;
        _sharedGameRepoMock
            .Setup(r => r.AddAsync(It.IsAny<SharedGame>(), It.IsAny<CancellationToken>()))
            .Callback<SharedGame, CancellationToken>((g, _) => capturedSharedGame = g)
            .Returns(Task.CompletedTask);

        // Act
        var response = await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert
        capturedSharedGame.Should().NotBeNull();
        capturedSharedGame.Title.Should().EndWith(" (Variant)");
        capturedSharedGame.Title.Should().Be($"{privateGame.Title} (Variant)");
        capturedSharedGame.BggId.Should().BeNull(); // Variants don't use BGG ID

        // #5139: a variant is a new game, and its proposer its primary contributor.
        var contributor = _recordedContributors.Should().ContainSingle().Subject;
        contributor.SharedGameId.Should().Be(capturedSharedGame.Id);
        contributor.IsPrimaryContributor.Should().BeTrue();
        contributor.Contributions.Should().ContainSingle()
            .Which.Type.Should().Be(ContributionRecordType.InitialSubmission);

        _sharedGameRepoMock.Verify(r => r.AddAsync(It.IsAny<SharedGame>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WithApproveAsVariant_NonExistentBaseGame_ThrowsNotFoundException()
    {
        // Arrange
        var shareRequest = CreateShareRequestInReview();
        var privateGame = CreatePrivateGame();

        var command = new ApproveGameProposalCommand(
            ShareRequestId: shareRequest.Id,
            AdminId: TestAdminId,
            ApprovalAction: ProposalApprovalAction.ApproveAsVariant,
            TargetSharedGameId: Guid.NewGuid(), // Non-existent base game
            AdminNotes: null);

        _shareRequestRepoMock
            .Setup(r => r.GetByIdForUpdateAsync(command.ShareRequestId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(shareRequest);

        _privateGameRepoMock
            .Setup(r => r.GetByIdAsync(TestPrivateGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(privateGame);

        _sharedGameRepoMock
            .Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SharedGame?)null);

        // Act & Assert
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<NotFoundException>();
    }

    // #5069: a private game imported from BGG before #5070 carries BGG's image URLs; approving it must not copy
    // them into the shared catalog (#2123, ADR-059 §5). An allowed image is still copied.
    private const string BggImage = "https://cf.geekdo-images.com/abc/pic123.jpg";
    private const string BggThumb = "https://cf.geekdo-images.com/abc/pic123_t.jpg";

    [Theory]
    [InlineData(ProposalApprovalAction.ApproveAsNew)]
    [InlineData(ProposalApprovalAction.ApproveAsVariant)]
    public async Task Handle_PrivateGameWithBggImages_DoesNotCopyThemToTheSharedGame(ProposalApprovalAction action)
    {
        var shared = await ApproveAsync(action, CreatePrivateGame(BggImage, BggThumb));

        shared.ImageUrl.Should().BeNullOrEmpty();
        shared.ThumbnailUrl.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task Handle_PrivateGameWithBggThumbnailOnly_KeepsTheAllowedImage()
    {
        var shared = await ApproveAsync(
            ProposalApprovalAction.ApproveAsNew, CreatePrivateGame("https://example.com/image.jpg", BggThumb));

        shared.ImageUrl.Should().Be("https://example.com/image.jpg");
        shared.ThumbnailUrl.Should().BeNullOrEmpty();
    }

    [Theory]
    [InlineData(ProposalApprovalAction.ApproveAsNew)]
    [InlineData(ProposalApprovalAction.ApproveAsVariant)]
    public async Task Handle_PrivateGameWithoutImages_CreatesTheSharedGame(ProposalApprovalAction action)
    {
        // Since #5070 a private game imported from BGG has no image (the fixture is one, with a description). Approving
        // its proposal answered 400: SharedGame.Create required the image URLs. A game created by hand without a
        // description stops here on the description: Handle_ManualGameWithoutDescription_StopsOnTheDescription.
        var shared = await ApproveAsync(action, CreatePrivateGame(imageUrl: null, thumbnailUrl: null));

        shared.ImageUrl.Should().BeEmpty();
        shared.ThumbnailUrl.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ProposalApprovalAction.ApproveAsNew)]
    [InlineData(ProposalApprovalAction.ApproveAsVariant)]
    public async Task Handle_ManualGameWithoutDescription_StopsOnTheDescription(ProposalApprovalAction action)
    {
        // #5074, decision (b) of 2026-11-19: the catalog keeps requiring a description, and the proposal of a game
        // without one does not start (ProposePrivateGameCommandHandlerTests). A proposal stored before that, if
        // any, still stops here on the description, and no shared game is created.
        var manual = PrivateGame.CreateManual(TestUserId, "Hand-made", 2, 4);

        var act = () => ApproveAsync(action, manual);

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*Description is required*");
        _sharedGameRepoMock.Verify(
            r => r.AddAsync(It.IsAny<SharedGame>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_PrivateGameWithAllowedImages_CopiesThem()
    {
        var shared = await ApproveAsync(ProposalApprovalAction.ApproveAsNew, CreatePrivateGame());

        shared.ImageUrl.Should().Be("https://example.com/image.jpg");
        shared.ThumbnailUrl.Should().Be("https://example.com/thumb.jpg");
    }

    /// <summary>Approves a proposal of <paramref name="privateGame"/> and returns the shared game it created.</summary>
    private async Task<SharedGame> ApproveAsync(ProposalApprovalAction action, PrivateGame privateGame)
    {
        var shareRequest = CreateShareRequestInReview();
        var baseGame = SharedGame.Create("Base Game", 2020, "A base game", 2, 4, 60, 10, 2.5m, null, "https://example.com/image.jpg", "https://example.com/thumb.jpg", null, TestUserId, null);

        _shareRequestRepoMock
            .Setup(r => r.GetByIdForUpdateAsync(shareRequest.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(shareRequest);
        _privateGameRepoMock
            .Setup(r => r.GetByIdAsync(TestPrivateGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(privateGame);
        _sharedGameRepoMock
            .Setup(r => r.GetByIdAsync(baseGame.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(baseGame);
        SharedGame? captured = null;
        _sharedGameRepoMock
            .Setup(r => r.AddAsync(It.IsAny<SharedGame>(), It.IsAny<CancellationToken>()))
            .Callback<SharedGame, CancellationToken>((g, _) => captured = g)
            .Returns(Task.CompletedTask);

        await _handler.Handle(
            new ApproveGameProposalCommand(
                ShareRequestId: shareRequest.Id,
                AdminId: TestAdminId,
                ApprovalAction: action,
                TargetSharedGameId: action == ProposalApprovalAction.ApproveAsVariant ? baseGame.Id : null,
                AdminNotes: null),
            TestContext.Current.CancellationToken);

        captured.Should().NotBeNull();
        return captured!;
    }

    // Note: Document copying is tested in integration tests where we can properly seed the database

    // #5279: the attached documents are copied into the new shared game, from the contributor, and the copies'
    // processing jobs are queued in the name of the admin who approves.
    [Fact]
    public async Task Handle_ApproveAsNewWithAnAttachedDocument_CopiesIt_QueuedInTheApproversName()
    {
        var documentId = Guid.NewGuid();
        var shareRequest = ShareRequest.CreateGameProposal(TestUserId, TestPrivateGameId, "Proposing new game");
        shareRequest.AttachDocument(documentId, "rules.pdf", "application/pdf", 1024);
        shareRequest.StartReview(TestAdminId);
        _shareRequestRepoMock
            .Setup(r => r.GetByIdForUpdateAsync(shareRequest.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(shareRequest);
        _privateGameRepoMock
            .Setup(r => r.GetByIdAsync(TestPrivateGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreatePrivateGame());
        SharedGame? created = null;
        _sharedGameRepoMock
            .Setup(r => r.AddAsync(It.IsAny<SharedGame>(), It.IsAny<CancellationToken>()))
            .Callback<SharedGame, CancellationToken>((g, _) => created = g)
            .Returns(Task.CompletedTask);
        _documentServiceMock
            .Setup(d => d.CopyDocumentsToSharedGame(
                It.IsAny<List<Guid>>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Guid.NewGuid()]);

        await _handler.Handle(
            new ApproveGameProposalCommand(shareRequest.Id, TestAdminId, ProposalApprovalAction.ApproveAsNew, null, null),
            TestContext.Current.CancellationToken);

        created.Should().NotBeNull();
        _documentServiceMock.Verify(d => d.CopyDocumentsToSharedGame(
            It.Is<List<Guid>>(ids => ids.SequenceEqual(new[] { documentId })),
            created!.Id,
            TestUserId,
            TestAdminId,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // #5287: the copy came before ShareRequest.Approve, so an approval the domain refused had already written the
    // copied files to storage. Approve first, as approve-share-request and bulk-approve do (#5131).
    [Fact]
    public async Task Handle_AnApprovalTheDomainRefuses_CopiesNothing()
    {
        var shareRequest = ShareRequest.CreateGameProposal(TestUserId, TestPrivateGameId, "Proposing new game");
        shareRequest.AttachDocument(Guid.NewGuid(), "rules.pdf", "application/pdf", 1024);
        // Not taken into review: Approve refuses the transition.
        SetUpTheProposal(shareRequest);

        var act = () => _handler.Handle(
            new ApproveGameProposalCommand(shareRequest.Id, TestAdminId, ProposalApprovalAction.ApproveAsNew, null, null),
            TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidShareRequestStateException>();
        _documentServiceMock.Verify(
            d => d.CopyDocumentsToSharedGame(
                It.IsAny<List<Guid>>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // #5287: CopyDocumentsToSharedGame logs and skips a document it cannot copy. The proposal closed without it, and
    // the log counted the attachments, so nobody saw it: a missing copy is a conflict, and nothing is saved.
    [Fact]
    public async Task Handle_ADocumentThatCouldNotBeCopied_IsAConflict_AndNothingIsSaved()
    {
        var shareRequest = ShareRequest.CreateGameProposal(TestUserId, TestPrivateGameId, "Proposing new game");
        shareRequest.AttachDocument(Guid.NewGuid(), "rules.pdf", "application/pdf", 1024);
        shareRequest.AttachDocument(Guid.NewGuid(), "faq.pdf", "application/pdf", 512);
        shareRequest.StartReview(TestAdminId);
        SetUpTheProposal(shareRequest);
        _documentServiceMock
            .Setup(d => d.CopyDocumentsToSharedGame(
                It.IsAny<List<Guid>>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Guid.NewGuid()]);

        var act = () => _handler.Handle(
            new ApproveGameProposalCommand(shareRequest.Id, TestAdminId, ProposalApprovalAction.ApproveAsNew, null, null),
            TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ConflictException>();
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    private void SetUpTheProposal(ShareRequest shareRequest)
    {
        _shareRequestRepoMock
            .Setup(r => r.GetByIdForUpdateAsync(shareRequest.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(shareRequest);
        _privateGameRepoMock
            .Setup(r => r.GetByIdAsync(TestPrivateGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreatePrivateGame());
        _sharedGameRepoMock
            .Setup(r => r.AddAsync(It.IsAny<SharedGame>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    private static ShareRequest CreateShareRequestInReview()
    {
        // #5076: the proposal as its only producer writes it (ProposePrivateGameCommandHandler).
        var shareRequest = ShareRequest.CreateGameProposal(TestUserId, TestPrivateGameId, "Proposing new game");
        shareRequest.StartReview(TestAdminId);
        return shareRequest;
    }

    private static PrivateGame CreatePrivateGame(
        string? imageUrl = "https://example.com/image.jpg",
        string? thumbnailUrl = "https://example.com/thumb.jpg")
    {
        return PrivateGame.CreateFromBgg(
            ownerId: TestUserId,
            bggId: 12345,
            title: "Test Private Game",
            description: "A test game",
            yearPublished: 2020,
            imageUrl: imageUrl,
            thumbnailUrl: thumbnailUrl,
            minPlayers: 2,
            maxPlayers: 4,
            playingTimeMinutes: 60,
            minAge: 10,
            complexityRating: 2.5m);
    }
}
