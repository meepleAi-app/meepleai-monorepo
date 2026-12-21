using Api.BoundedContexts.DocumentProcessing.Infrastructure.Services;
using Api.BoundedContexts.SharedGameCatalog.Application.DTOs;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Aggregates;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Enums;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.BoundedContexts.UserLibrary.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Http;
using Api.SharedKernel.Infrastructure.Persistence;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Commands.ApproveGameProposal;

/// <summary>
/// Handler for approving NewGameProposal share requests with enhanced admin actions.
/// Issue #3667: Phase 6 - Admin Review Enhancements.
/// </summary>
internal sealed class ApproveGameProposalCommandHandler : ICommandHandler<ApproveGameProposalCommand, ApproveShareRequestResponse>
{
    private readonly IShareRequestRepository _shareRequestRepository;
    private readonly IPrivateGameRepository _privateGameRepository;
    private readonly ISharedGameRepository _sharedGameRepository;
    private readonly IShareRequestDocumentService _documentService;
    private readonly IContributorRepository _contributorRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ISharedGameCacheInvalidator _cacheInvalidator;
    private readonly ILogger<ApproveGameProposalCommandHandler> _logger;

    public ApproveGameProposalCommandHandler(
        IShareRequestRepository shareRequestRepository,
        IPrivateGameRepository privateGameRepository,
        ISharedGameRepository sharedGameRepository,
        IShareRequestDocumentService documentService,
        IContributorRepository contributorRepository,
        IUnitOfWork unitOfWork,
        ISharedGameCacheInvalidator cacheInvalidator,
        ILogger<ApproveGameProposalCommandHandler> logger)
    {
        _shareRequestRepository = shareRequestRepository ?? throw new ArgumentNullException(nameof(shareRequestRepository));
        _privateGameRepository = privateGameRepository ?? throw new ArgumentNullException(nameof(privateGameRepository));
        _sharedGameRepository = sharedGameRepository ?? throw new ArgumentNullException(nameof(sharedGameRepository));
        _documentService = documentService ?? throw new ArgumentNullException(nameof(documentService));
        _contributorRepository = contributorRepository ?? throw new ArgumentNullException(nameof(contributorRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _cacheInvalidator = cacheInvalidator ?? throw new ArgumentNullException(nameof(cacheInvalidator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<ApproveShareRequestResponse> Handle(
        ApproveGameProposalCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        _logger.LogInformation(
            "Approving game proposal {ShareRequestId} with action {Action} by admin {AdminId}",
            command.ShareRequestId, command.ApprovalAction, command.AdminId);

        // 1. Get share request for update (with tracking)
        var shareRequest = await _shareRequestRepository.GetByIdForUpdateAsync(
            command.ShareRequestId,
            cancellationToken).ConfigureAwait(false);

        if (shareRequest == null)
        {
            throw new NotFoundException("ShareRequest", command.ShareRequestId.ToString());
        }

        // 2. UpdateCover is a CoverChange approval action: it does not involve a private game
        // promotion, so it is handled separately before the NewGameProposal-specific gates below.
        if (command.ApprovalAction == ProposalApprovalAction.UpdateCover)
        {
            var coverTargetId = await ApproveCoverChangeAsync(shareRequest, command, cancellationToken)
                .ConfigureAwait(false);

            var approved = await FinalizeApprovalAsync(shareRequest, command, coverTargetId, cancellationToken)
                .ConfigureAwait(false);

            // #5100: the approval is the only write of a proposed cover, so it evicts the catalog read model the
            // PdfCoverGeneratedEvent handler used to evict at proposal time. After the save, as the invalidator wants.
            await _cacheInvalidator.EvictDetailAndListAsync(coverTargetId, cancellationToken).ConfigureAwait(false);

            return approved;
        }

        // 3. Validate request type
        if (shareRequest.ContributionType != ContributionType.NewGameProposal)
        {
            throw new ConflictException(
                $"ShareRequest {shareRequest.Id} is not a NewGameProposal (type: {shareRequest.ContributionType})");
        }

        // 4. #5076: the proposed game is the proposal's private game (ShareRequest.CreateGameProposal). This used to
        // read a UserLibraryEntry at SourceGameId, a model no producer writes: every real proposal got 404.
        if (shareRequest.SourcePrivateGameId is not { } privateGameId || privateGameId == Guid.Empty)
        {
            throw new ConflictException($"ShareRequest {shareRequest.Id} has no proposed private game");
        }

        var privateGame = await _privateGameRepository.GetByIdAsync(privateGameId, cancellationToken)
                .ConfigureAwait(false)
            ?? throw new NotFoundException("PrivateGame", privateGameId.ToString());

        // 5. Execute approval action based on type
        Guid targetSharedGameId = command.ApprovalAction switch
        {
            ProposalApprovalAction.ApproveAsNew =>
                await ApproveAsNewGameAsync(privateGame, shareRequest.UserId, cancellationToken).ConfigureAwait(false),

            ProposalApprovalAction.MergeKnowledgeBase =>
                await MergeKnowledgeBaseAsync(command.TargetSharedGameId!.Value, cancellationToken).ConfigureAwait(false),

            ProposalApprovalAction.ApproveAsVariant =>
                await ApproveAsVariantAsync(privateGame, command.TargetSharedGameId!.Value, shareRequest.UserId, cancellationToken).ConfigureAwait(false),

            _ => throw new InvalidOperationException($"Unknown approval action: {command.ApprovalAction}")
        };

        return await FinalizeApprovalAsync(shareRequest, command, targetSharedGameId, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Approves the share request (domain validates state and raises events), copies any attached documents to the
    /// target shared game, persists all changes, and builds the response. Shared tail reused by every ApprovalAction
    /// branch, including UpdateCover.
    /// </summary>
    /// <remarks>
    /// #5287: the same order and checks as approve-share-request and bulk-approve (#5131), through
    /// <see cref="ShareRequestApprovalDocuments.CopyAttachedAsync"/>. The copy used to come first, so an approval the
    /// domain refused had already written the copied files to storage; and a document the copy skipped went
    /// unnoticed, the log counting the attachments rather than the copies.
    /// </remarks>
    private async Task<ApproveShareRequestResponse> FinalizeApprovalAsync(
        ShareRequest shareRequest,
        ApproveGameProposalCommand command,
        Guid targetSharedGameId,
        CancellationToken cancellationToken)
    {
        // Approve the share request (domain validates state and raises events): first, so a refused approval copies
        // nothing.
        shareRequest.Approve(
            command.AdminId,
            targetSharedGameId,
            command.AdminNotes);

        // Copy the attached documents to the shared game, all of them or none (a missing copy is a 409).
        var copied = await ShareRequestApprovalDocuments.CopyAttachedAsync(
                _documentService, shareRequest, targetSharedGameId, command.AdminId, cancellationToken)
            .ConfigureAwait(false);
        if (copied.Count > 0)
        {
            _logger.LogInformation(
                "Copied {Count} documents from ShareRequest {ShareRequestId} to SharedGame {SharedGameId}",
                copied.Count, shareRequest.Id, targetSharedGameId);
        }

        // Update repository
        _shareRequestRepository.Update(shareRequest);

        // #5139: the author becomes a contributor of the game, saved with the approval. A new game (ApproveAsNew,
        // ApproveAsVariant) makes them its primary contributor.
        var contributions = new ShareRequestApprovalContributions(_contributorRepository);
        await contributions.RecordAsync(
                shareRequest,
                targetSharedGameId,
                command.ApprovalAction switch
                {
                    ProposalApprovalAction.ApproveAsNew or ProposalApprovalAction.ApproveAsVariant
                        => ShareRequestApprovalContributions.Kind.NewGame,
                    ProposalApprovalAction.UpdateCover => ShareRequestApprovalContributions.Kind.Cover,
                    _ => ShareRequestApprovalContributions.Kind.Content,
                },
                copied,
                cancellationToken)
            .ConfigureAwait(false);

        // Persist all changes, with the contribution
        await contributions.SaveWithTheApprovalAsync(_unitOfWork, _cacheInvalidator, cancellationToken)
            .ConfigureAwait(false);

        _logger.LogInformation(
            "Game proposal {ShareRequestId} approved successfully. Action: {Action}, Target game: {TargetSharedGameId}",
            shareRequest.Id, command.ApprovalAction, targetSharedGameId);

        // ShareRequestApprovedEvent: the repository collects it and SaveChangesAsync hands it to its handlers (#5078).
        // CreateProposalMigrationOnApprovalHandler records the ProposalMigration of the private game.

        // Verify ResolvedAt was set by Approve() (defensive programming)
        if (!shareRequest.ResolvedAt.HasValue)
        {
            throw new InvalidOperationException(
                $"ShareRequest.Approve() failed to set ResolvedAt for request {shareRequest.Id}");
        }

        return new ApproveShareRequestResponse(
            shareRequest.Id,
            shareRequest.Status,
            targetSharedGameId,
            shareRequest.ResolvedAt.Value);
    }

    /// <summary>
    /// Promotes a CoverChange proposal's pending cover image to L4 (SharedGame.PdfCoverR2Key).
    /// Task 5: Game Cover-da-PDF.
    /// </summary>
    /// <exception cref="ConflictException">
    /// I3 fix: thrown when <see cref="ApproveGameProposalCommand.TargetSharedGameId"/> is
    /// supplied AND differs from the proposal's persisted
    /// <see cref="ShareRequest.TargetSharedGameId"/>. Without this guard an admin-supplied
    /// (e.g. tampered or stale) TargetSharedGameId could silently promote the pending
    /// cover onto the wrong SharedGame instead of the one the proposal actually targets.
    /// </exception>
    private async Task<Guid> ApproveCoverChangeAsync(
        ShareRequest shareRequest,
        ApproveGameProposalCommand command,
        CancellationToken cancellationToken)
    {
        if (command.TargetSharedGameId.HasValue
            && shareRequest.TargetSharedGameId.HasValue
            && command.TargetSharedGameId.Value != shareRequest.TargetSharedGameId.Value)
        {
            throw new ConflictException(
                $"TargetSharedGameId mismatch: command specifies {command.TargetSharedGameId.Value} " +
                $"but ShareRequest {shareRequest.Id} targets {shareRequest.TargetSharedGameId.Value}.");
        }

        var targetId = shareRequest.TargetSharedGameId ?? command.TargetSharedGameId
            ?? throw new ConflictException("CoverChange senza target shared game.");

        var sharedGame = await _sharedGameRepository.GetByIdAsync(targetId, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException($"SharedGame {targetId} not found.");

        if (string.IsNullOrWhiteSpace(shareRequest.PendingCoverR2Key))
        {
            throw new ConflictException("Pending cover key mancante sulla proposal.");
        }

        sharedGame.SetPdfCoverR2Key(shareRequest.PendingCoverR2Key);
        _sharedGameRepository.Update(sharedGame);

        // #3615: this branch retargets an EXISTING game's cover, so it can carry a Social crop
        // rendered from the previous image — stale from here on, with nothing to regenerate it.
        // Unlike the other regeneration paths this method does not own the transaction (the caller
        // commits), so the targeted UPDATE lands before that commit: should the commit then fail,
        // a valid crop is lost and simply falls back to the base cover until reassigned. Preferred
        // over leaving a crop of an image the game no longer uses.
        await _sharedGameRepository
            .InvalidateGeneratedCropsAsync(targetId, CoverAssignmentSource.Pdf, cancellationToken)
            .ConfigureAwait(false);

        return targetId;
    }

    /// <summary>
    /// Creates a new SharedGame from the PrivateGame data.
    /// </summary>
    private async Task<Guid> ApproveAsNewGameAsync(
        UserLibrary.Domain.Entities.PrivateGame privateGame,
        Guid contributorId,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Creating new SharedGame from PrivateGame {PrivateGameId}",
            privateGame.Id);

        var promotionData = privateGame.ToSharedGame();

        var sharedGame = SharedGame.Create(
            title: promotionData.Title,
            yearPublished: promotionData.YearPublished,
            description: promotionData.Description,
            minPlayers: promotionData.MinPlayers,
            maxPlayers: promotionData.MaxPlayers,
            playingTimeMinutes: promotionData.PlayingTimeMinutes,
            minAge: promotionData.MinAge,
            complexityRating: promotionData.ComplexityRating,
            averageRating: null, // Not available from private game
            imageUrl: AllowedImage(promotionData.ImageUrl),
            thumbnailUrl: AllowedImage(promotionData.ThumbnailUrl),
            rules: null, // Rules will be added from documents
            createdBy: contributorId,
            bggId: promotionData.BggId);

        await _sharedGameRepository.AddAsync(sharedGame, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Created new SharedGame {SharedGameId} from PrivateGame {PrivateGameId}",
            sharedGame.Id, privateGame.Id);

        return sharedGame.Id;
    }

    /// <summary>
    /// Merges knowledge base (PDFs) into an existing SharedGame.
    /// Does not create a new SharedGame.
    /// </summary>
    private async Task<Guid> MergeKnowledgeBaseAsync(
        Guid targetSharedGameId,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Merging knowledge base into existing SharedGame {SharedGameId}",
            targetSharedGameId);

        // Validate target game exists
        var existingGame = await _sharedGameRepository.GetByIdAsync(
            targetSharedGameId,
            cancellationToken).ConfigureAwait(false);

        if (existingGame == null)
        {
            throw new NotFoundException("SharedGame", targetSharedGameId.ToString());
        }

        // No new game creation - documents will be copied by caller
        return targetSharedGameId;
    }

    /// <summary>
    /// Creates a new SharedGame as a variant of an existing game.
    /// Appends " (Variant)" suffix to the title.
    /// </summary>
    private async Task<Guid> ApproveAsVariantAsync(
        UserLibrary.Domain.Entities.PrivateGame privateGame,
        Guid baseGameId,
        Guid contributorId,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Creating variant SharedGame from PrivateGame {PrivateGameId} based on {BaseGameId}",
            privateGame.Id, baseGameId);

        // Validate base game exists
        var baseGame = await _sharedGameRepository.GetByIdAsync(
            baseGameId,
            cancellationToken).ConfigureAwait(false);

        if (baseGame == null)
        {
            throw new NotFoundException("SharedGame", baseGameId.ToString());
        }

        var promotionData = privateGame.ToSharedGame();

        // Create variant with modified title
        var variantTitle = $"{promotionData.Title} (Variant)";

        var sharedGame = SharedGame.Create(
            title: variantTitle,
            yearPublished: promotionData.YearPublished,
            description: promotionData.Description,
            minPlayers: promotionData.MinPlayers,
            maxPlayers: promotionData.MaxPlayers,
            playingTimeMinutes: promotionData.PlayingTimeMinutes,
            minAge: promotionData.MinAge,
            complexityRating: promotionData.ComplexityRating,
            averageRating: null,
            imageUrl: AllowedImage(promotionData.ImageUrl),
            thumbnailUrl: AllowedImage(promotionData.ThumbnailUrl),
            rules: null,
            createdBy: contributorId,
            bggId: null); // Variants don't use BGG ID

        await _sharedGameRepository.AddAsync(sharedGame, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Created variant SharedGame {SharedGameId} ('{Title}') from PrivateGame {PrivateGameId}",
            sharedGame.Id, variantTitle, privateGame.Id);

        return sharedGame.Id;
    }

    /// <summary>
    /// #5069: a private game's image reaches the shared catalog only if its host is allowed. A BGG URL (#2123,
    /// ADR-059 §5), which the BGG import stored before #5070, becomes "no image", the value ToSharedGame already
    /// gives a missing one; the cover then comes from the PDF flow.
    /// </summary>
    private static string AllowedImage(string url) => BggHostDenyList.IsBanned(url) ? string.Empty : url;
}
