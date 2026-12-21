using Api.SharedKernel.Domain.ValueObjects;
using Api.BoundedContexts.DocumentProcessing.Application.Commands.Queue;
using Api.BoundedContexts.DocumentProcessing.Application.DTOs;
using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.BoundedContexts.DocumentProcessing.Domain.Services;
using Api.BoundedContexts.DocumentProcessing.Infrastructure.Configuration;
using Api.BoundedContexts.DocumentProcessing.Infrastructure.External;
using Api.Constants;
using Api.Infrastructure;
using Api.Infrastructure.Persistence;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Security;
using Api.Models;
using Api.Services;
using Api.Services.Exceptions;
using Api.Services.Pdf;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Exceptions;
using Api.SharedKernel.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

#pragma warning disable MA0048 // File name must match type name - Contains Handler with related types
namespace Api.BoundedContexts.DocumentProcessing.Application.Commands;

internal partial class UploadPdfCommandHandler : ICommandHandler<UploadPdfCommand, PdfUploadResult>
{
    internal const string DuplicateContentErrorMessage = "Un file identico è già stato caricato per questo gioco.";

    private readonly MeepleAiDbContext _db;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<UploadPdfCommandHandler> _logger;
    private readonly IPdfTextExtractor _pdfTextExtractor;
    private readonly IBackgroundTaskService _backgroundTaskService;
    private readonly IAiResponseCacheService _cacheService;
    private readonly IBlobStorageService _blobStorageService;
    private readonly IPdfUploadQuotaService _quotaService;
    private readonly ITierEnforcementService _tierEnforcementService;
    private readonly TimeProvider _timeProvider;
    private readonly long _maxFileSizeBytes;
    private readonly IMediator _mediator;
    private readonly Api.BoundedContexts.UserLibrary.Domain.Repositories.IPrivateGameRepository? _privateGameRepository;

    private static readonly HashSet<string> AllowedContentTypes = new(StringComparer.Ordinal) { "application/pdf" };
    public UploadPdfCommandHandler(
        MeepleAiDbContext db,
        IServiceScopeFactory scopeFactory,
        ILogger<UploadPdfCommandHandler> logger,
        IPdfTextExtractor pdfTextExtractor,
        IBackgroundTaskService backgroundTaskService,
        IAiResponseCacheService cacheService,
        IBlobStorageService blobStorageService,
        IPdfUploadQuotaService quotaService,
        ITierEnforcementService tierEnforcementService,
        IOptions<PdfProcessingOptions> pdfOptions,
        IMediator mediator,
        Api.BoundedContexts.UserLibrary.Domain.Repositories.IPrivateGameRepository? privateGameRepository = null,
        TimeProvider? timeProvider = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _pdfTextExtractor = pdfTextExtractor ?? throw new ArgumentNullException(nameof(pdfTextExtractor));
        _backgroundTaskService = backgroundTaskService ?? throw new ArgumentNullException(nameof(backgroundTaskService));
        _cacheService = cacheService ?? throw new ArgumentNullException(nameof(cacheService));
        _blobStorageService = blobStorageService ?? throw new ArgumentNullException(nameof(blobStorageService));
        _quotaService = quotaService ?? throw new ArgumentNullException(nameof(quotaService));
        _tierEnforcementService = tierEnforcementService ?? throw new ArgumentNullException(nameof(tierEnforcementService));
        ArgumentNullException.ThrowIfNull(pdfOptions);
        _maxFileSizeBytes = pdfOptions.Value.MaxFileSizeBytes;
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
        _privateGameRepository = privateGameRepository;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }
    public async Task<PdfUploadResult> Handle(UploadPdfCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var file = command.File;
        var userId = command.UserId;

        // E2-3: Tier enforcement — check upload quota before proceeding
        var canUpload = await _tierEnforcementService
            .CanPerformAsync(userId, TierAction.UploadPdf, cancellationToken)
            .ConfigureAwait(false);

        if (!canUpload)
        {
            var usage = await _tierEnforcementService
                .GetUsageAsync(userId, cancellationToken)
                .ConfigureAwait(false);

            throw new TierLimitExceededException(
                nameof(TierAction.UploadPdf),
                usage.PdfThisMonth,
                usage.PdfThisMonthMax);
        }

        // E2-3: Tier enforcement — check file size against tier limit
        var tierLimits = await _tierEnforcementService
            .GetLimitsAsync(userId, cancellationToken)
            .ConfigureAwait(false);

        if (file.Length > tierLimits.MaxPdfSizeBytes)
        {
            var maxMb = tierLimits.MaxPdfSizeBytes / (1024 * 1024);
            throw new TierLimitExceededException(
                "PdfFileSize",
                // #5397: what happened and what to do. Not the file's size in whole MB: one byte over 50 MB
                // would read «File size (50 MB) exceeds your plan's limit (50 MB)».
                $"The file is larger than your plan's limit ({maxMb} MB). Upload a file of up to {maxMb} MB.");
        }

        // Validate file input
        var validationResult = await ValidateFileInputAsync(file, cancellationToken).ConfigureAwait(false);
        if (!validationResult.IsValid)
        {
            return new PdfUploadResult(false, validationResult.ErrorMessage!, null);
        }

        var fileName = validationResult.SanitizedFileName!;

        // #4443 R2: the processing priority is an admin control. A user who sends one gets a 403,
        // not a parameter silently dropped (the endpoint used to null it out for non-admins).
        if (command.Priority is not null)
        {
            await EnsureMayChoosePriorityAsync(userId, cancellationToken).ConfigureAwait(false);
        }

        // Issue #3664: Handle private game PDF uploads
        if (command.PrivateGameId.HasValue)
        {
            // Compute content hash and check for existing KBs with same content
            var privateContentHash = await ComputeContentHashAsync(file, cancellationToken).ConfigureAwait(false);

            // The PDF this user already uploaded to THIS private game (#4317, "strada 1"). A private game has its
            // own PDF and its own index, even for the same content: the same file on a second private game used to be
            // told "Existing KB found in your uploads", and the second game stayed without a PDF. A PDF of the
            // catalog with the same content is not reused either, which is what the second check here used to do. A
            // failed one is not a KB to point at: the upload goes on, as in the deduplication service.
            var privateGameId = command.PrivateGameId.Value;
            var failedState = nameof(PdfProcessingState.Failed);
            var privateUserMatch = await _db.PdfDocuments
                .AsNoTracking()
                .Where(p => p.ContentHash == privateContentHash && p.UploadedByUserId == userId
                            && p.PrivateGameId == privateGameId && p.ProcessingState != failedState)
                .Select(p => new
                {
                    p.Id,
                    p.FileName,
                    p.ProcessingState,
                    p.SharedGameId,
                    GameName = _db.SharedGames.Where(g => g.Id == p.SharedGameId).Select(g => g.Title).FirstOrDefault(),
                    TotalChunks = _db.VectorDocuments.Where(vd => vd.PdfDocumentId == p.Id).Select(vd => (int?)vd.ChunkCount).FirstOrDefault()
                })
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

            if (privateUserMatch != null)
            {
                var kbInfo = new ExistingKbInfoDto(
                    PdfDocumentId: privateUserMatch.Id,
                    Source: "user",
                    FileName: privateUserMatch.FileName,
                    ProcessingState: privateUserMatch.ProcessingState ?? "Pending",
                    TotalChunks: privateUserMatch.TotalChunks,
                    OriginalGameName: privateUserMatch.GameName,
                    SharedGameId: null);
                return new PdfUploadResult(true, "Existing KB found in your uploads", null, kbInfo);
            }

            return await HandlePrivateGamePdfUploadAsync(
                command.PrivateGameId.Value, userId, file, fileName, privateContentHash, cancellationToken).ConfigureAwait(false);
        }

        // Check user quota and permissions (also resolves/creates game)
        var (quotaAllowed, quotaError, _, resolvedGameId, processViaQueue, uploaderRole) = await CheckUserQuotaAsync(
            userId, command.GameId, command.Metadata, file, cancellationToken).ConfigureAwait(false);

        if (!quotaAllowed || !resolvedGameId.HasValue)
        {
            return new PdfUploadResult(false, quotaError!, null);
        }

        var gameId = resolvedGameId.Value.ToString();

        // Compute content hash and check for existing KBs with same content
        var contentHash = await ComputeContentHashAsync(file, cancellationToken).ConfigureAwait(false);

        // Check 1: User's own PDFs with same content, on THIS catalog game. A PDF the user keeps on a private game, or
        // on another catalog game, is not a document to reuse for this one (#4326): the upload was told "Existing KB
        // found in your uploads" and the game stayed without one (retrieval reads a game's documents by its own id).
        // A failed PDF is not a KB to point at: the upload goes on, as in the deduplication service.
        var catalogGameId = resolvedGameId.Value;
        var failedCatalogState = nameof(PdfProcessingState.Failed);
        // #5281: an editor's or admin's upload is catalog content, so their own PRIVATE copy of the file (one they made
        // private, or a library PDF) is not what they are uploading: only an own public PDF is reused, or the catalog
        // would stay without a public copy (review of #5294).
        var bornPublic = PdfVisibility.IsPublicAtCreation(uploaderRole, catalogGameId, null);
        var userMatch = await _db.PdfDocuments
            .AsNoTracking()
            .Where(p => p.ContentHash == contentHash && p.UploadedByUserId == userId && p.SharedGameId == catalogGameId
                        && (!bornPublic || p.IsPublic)
                        && p.ProcessingState != failedCatalogState)
            .Select(p => new
            {
                p.Id,
                p.FileName,
                p.ProcessingState,
                p.SharedGameId,
                GameName = _db.SharedGames.Where(g => g.Id == p.SharedGameId).Select(g => g.Title).FirstOrDefault(),
                TotalChunks = _db.VectorDocuments.Where(vd => vd.PdfDocumentId == p.Id).Select(vd => (int?)vd.ChunkCount).FirstOrDefault()
            })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        if (userMatch != null)
        {
            var kbInfo = new ExistingKbInfoDto(
                PdfDocumentId: userMatch.Id,
                Source: "user",
                FileName: userMatch.FileName,
                ProcessingState: userMatch.ProcessingState ?? "Pending",
                TotalChunks: userMatch.TotalChunks,
                OriginalGameName: userMatch.GameName,
                SharedGameId: null);
            return new PdfUploadResult(true, "Existing KB found in your uploads", null, kbInfo);
        }

        // Check 2: PDFs of THIS catalog game with same content, uploaded by anybody — but only the public ones (#5281).
        // Another user's private PDF is theirs: handing it over would give this user a document that never answers
        // them, and an editor or admin uploading the same file must get a public copy, not a private one.
        var sharedMatch = await _db.PdfDocuments
            .AsNoTracking()
            .Where(p => p.ContentHash == contentHash && p.SharedGameId == catalogGameId
                        && p.IsPublic
                        && p.ProcessingState != failedCatalogState)
            .Select(p => new
            {
                p.Id,
                p.FileName,
                p.ProcessingState,
                p.SharedGameId,
                GameName = _db.SharedGames.Where(sg => sg.Id == p.SharedGameId).Select(sg => sg.Title).FirstOrDefault(),
                TotalChunks = _db.VectorDocuments.Where(vd => vd.PdfDocumentId == p.Id).Select(vd => (int?)vd.ChunkCount).FirstOrDefault()
            })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        if (sharedMatch != null)
        {
            var kbInfo = new ExistingKbInfoDto(
                PdfDocumentId: sharedMatch.Id,
                Source: "shared",
                FileName: sharedMatch.FileName,
                ProcessingState: sharedMatch.ProcessingState ?? "Pending",
                TotalChunks: sharedMatch.TotalChunks,
                OriginalGameName: sharedMatch.GameName,
                SharedGameId: sharedMatch.SharedGameId);
            return new PdfUploadResult(true, "Existing KB found in shared catalog", null, kbInfo);
        }

        // Store file and create database record
        var (storageSuccess, storageResult, pdfDoc) = await StoreFileAndCreateRecordAsync(
            file, fileName, gameId, userId, null, cancellationToken, contentHash, uploaderRole).ConfigureAwait(false);

        if (!storageSuccess)
        {
            return new PdfUploadResult(false, storageResult.ErrorMessage ?? "Failed to store file", null);
        }

        // Apply priority from command (admin upload with priority override). The record keeps it for
        // ProcessPendingPdfs; the job, below, is created with it (#4443 R2 — there used to be no job
        // here to update, so the priority changed nothing).
        if (!string.IsNullOrWhiteSpace(command.Priority))
        {
            var priorityEnum = string.Equals(command.Priority, "urgent", StringComparison.OrdinalIgnoreCase)
                ? ProcessingPriority.Urgent
                : ProcessingPriority.High;

            pdfDoc!.ProcessingPriority = priorityEnum.ToString();
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (processViaQueue)
        {
            return await EnqueueForProcessingAsync(
                userId, gameId, file, storageResult, pdfDoc!, ToJobPriority(command.Priority), cancellationToken).ConfigureAwait(false);
        }

        // Reserve quota and start background processing
        return await ReserveQuotaAndStartProcessingAsync(
            userId, gameId, file, storageResult, pdfDoc!, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Job priority of an upload: «urgent» 30, otherwise normal 10 (the queue panel's values).</summary>
    internal static int ToJobPriority(string? priority) =>
        string.Equals(priority, "urgent", StringComparison.OrdinalIgnoreCase)
            ? (int)ProcessingPriority.Urgent
            : (int)ProcessingPriority.Normal;

    private async Task EnsureMayChoosePriorityAsync(Guid userId, CancellationToken cancellationToken)
    {
        var role = await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.Role)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        // TryParse fails closed: an absent or unknown role is not allowed to choose.
        if (!Role.TryParse(role, out var parsed) || !parsed.HasPermission(Role.Editor))
        {
            throw new Api.Middleware.Exceptions.ForbiddenException("Only admins and editors can set the processing priority.");
        }
    }

    /// <summary>
    /// #4443 R2 (decision A): an admin or editor upload is processed by the queue, its only owner — no
    /// background task. The panel used to get a background task here AND enqueue the same PDF, and the
    /// worker's job ended Failed («SkippedNotClaimed») while the task processed the document.
    /// </summary>
    /// <remarks>
    /// The job skips the queue cap, like the chunked upload (#4442, decision 1a): an admin uploading must
    /// not be refused because a bulk reindex filled the queue. Editors and above have unlimited quota, so
    /// there is no reservation to confirm or release; the upload count still goes up.
    /// </remarks>
    private async Task<PdfUploadResult> EnqueueForProcessingAsync(
        Guid userId,
        string gameId,
        IFormFile file,
        BlobStorageResult storageResult,
        PdfDocumentEntity pdfDoc,
        int priority,
        CancellationToken cancellationToken)
    {
        Guid jobId;
        try
        {
            jobId = await _mediator.Send(
                new EnqueuePdfCommand(pdfDoc.Id, userId, priority, BypassQueueCap: true),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not enqueue uploaded PDF {PdfId}; removing the record and the stored object", pdfDoc.Id);
            // Without a job nothing would ever process the record. CancellationToken.None: a cancelled
            // request must not leave the object behind as well.
            await CleanupStoredUploadAsync(storageResult.FileId!, gameId, pdfDoc, CancellationToken.None).ConfigureAwait(false);
            RecordUploadMetricSafely("enqueue_failed", file.Length);
            return new PdfUploadResult(false, "The PDF could not be queued for processing. Please retry the upload.", null);
        }

        await _quotaService.IncrementUploadCountAsync(userId, cancellationToken).ConfigureAwait(false);
        await InvalidateCacheSafelyAsync(gameId, "PDF upload", cancellationToken).ConfigureAwait(false);
        RecordUploadMetricSafely("success", file.Length);
        await CreateKbCardEntityLinkSafelyAsync(pdfDoc.Id, pdfDoc.SharedGameId ?? Guid.Empty, userId, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("PDF {PdfId} uploaded and queued as job {JobId} with priority {Priority}", pdfDoc.Id, jobId, priority);
        return new PdfUploadResult(true, "PDF uploaded and queued for processing", ToDocumentDto(pdfDoc), ProcessingJobId: jobId);
    }

    /// <summary>
    /// Validates file input (size, type, structure, filename).
    /// Returns validation result with sanitized filename.
    /// </summary>
    private async Task<(bool IsValid, string? ErrorMessage, string? SanitizedFileName)> ValidateFileInputAsync(
        IFormFile? file,
                CancellationToken cancellationToken)
    {
        if (file == null || file.Length == 0)
        {
            RecordUploadMetricSafely("validation_failed_empty", null);
            return (false, "No file provided. Please select a PDF file to upload.", null);
        }

        if (file.Length > _maxFileSizeBytes)
        {
            var sizeMB = file.Length / 1024.0 / 1024.0;
            var maxMB = _maxFileSizeBytes / 1024 / 1024;
            RecordUploadMetricSafely("validation_failed_size", file.Length);
            return (false, $"File is too large ({sizeMB:F1}MB). Maximum size is {maxMB}MB. Try compressing the PDF or splitting into smaller files.", null);
        }

        if (!AllowedContentTypes.Contains(file.ContentType))
        {
            RecordUploadMetricSafely("validation_failed_type", file.Length);
            return (false, $"Invalid file type ({file.ContentType}). Only PDF files are allowed. Please ensure your file has a .pdf extension.", null);
        }

        // Validate PDF file structure (Issue #1688)
        using (var validationStream = file.OpenReadStream())
        {
            var (isValid, validationError) = await ValidatePdfStructureAsync(validationStream, cancellationToken).ConfigureAwait(false);
            if (!isValid)
            {
                RecordUploadMetricSafely("validation_failed_structure", file.Length);
                return (false, validationError!, null);
            }
        }

        // SEC-738: Sanitize filename
        var fileName = Path.GetFileName(file.FileName);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return (false, "Invalid file name. The file must have a valid name.", null);
        }

        try
        {
            fileName = PathSecurity.SanitizeFilename(fileName);
        }
        catch (ArgumentException ex)
        {
            return (false, $"Invalid file name: {ex.Message}", null);
        }

        return (true, null, fileName);
    }

    /// <summary>
    /// Checks user quota and permissions for PDF upload.
    /// Returns (allowed, errorMessage, userTier, gameId).
    /// </summary>
    private async Task<(bool Allowed, string? ErrorMessage, string? UserTier, Guid? GameId, bool ProcessViaQueue, string? UploaderRole)> CheckUserQuotaAsync(
        Guid userId,
        string? gameId,
        PdfUploadMetadata? metadata,
        IFormFile file,
        CancellationToken cancellationToken)
    {
        try
        {
            // Find or create game based on input
            var (gameSuccess, gameError, resolvedGameId) = await FindOrCreateGameAsync(
                gameId, metadata, cancellationToken).ConfigureAwait(false);

            if (!gameSuccess || !resolvedGameId.HasValue)
            {
                return (false, gameError!, null, null, false, null);
            }

            // Get user and validate quota
            var user = await GetUserForQuotaCheckAsync(userId, file, cancellationToken).ConfigureAwait(false);
            if (!user.HasValue)
            {
                return (false, "User not found. Please ensure you are authenticated.", null, null, false, null);
            }

            var (uId, uTier, uRole) = user.Value;
            var (allowed, error, tier, _) = await ValidateUserQuotaAsync(uId, uTier, uRole, file, cancellationToken).ConfigureAwait(false);

            // #4443 R2: an admin or editor upload is processed by the queue (decision A).
            return (allowed, error, tier, resolvedGameId, Role.Parse(uRole).HasPermission(Role.Editor), uRole);
        }
        catch (OperationCanceledException)
        {
            throw; // Propagate cancellation
        }
        catch (Exception ex) when (ex is ObjectDisposedException or Npgsql.NpgsqlException or DbUpdateException or InvalidOperationException)
        {
            RecordUploadMetricSafely("db_unavailable", file.Length);
            _logger.LogError(ex, "Database unavailable during PDF upload");
            return (false, "Database unavailable. Please retry the upload.", null, null, false, null);
        }
    }

    private async Task<(Guid Id, string Tier, string Role)?> GetUserForQuotaCheckAsync(
        Guid userId,
        IFormFile file,
        CancellationToken cancellationToken)
    {
        var user = await _db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.Id, u.Tier, u.Role })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        if (user == null)
        {
            RecordUploadMetricSafely("user_not_found", file.Length);
            _logger.LogError("User {UserId} not found during PDF upload", userId);
            return null;
        }

        return (user.Id, user.Tier, user.Role);
    }

    private async Task<(bool Allowed, string? ErrorMessage, string? UserTier, Guid? GameId)> ValidateUserQuotaAsync(
        Guid userId,
        string tier,
        string role,
        IFormFile file,
        CancellationToken cancellationToken)
    {
        var userTier = UserTier.Parse(tier);
        var userRole = Role.Parse(role);

        var quotaResult = await _quotaService.CheckQuotaAsync(
            userId,
            userTier,
            userRole,
            cancellationToken).ConfigureAwait(false);

        if (!quotaResult.Allowed)
        {
            RecordUploadMetricSafely("quota_exceeded", file.Length);
            _logger.LogWarning(
                "PDF upload denied for user {UserId} ({Tier}): {Reason}",
                userId,
                userTier.Value,
                quotaResult.ErrorMessage);
            return (false, quotaResult.ErrorMessage!, userTier.Value, null);
        }

        _logger.LogDebug(
            "PDF upload quota check passed for user {UserId} ({Tier}): Daily {DailyUsed}/{DailyLimit}, Weekly {WeeklyUsed}/{WeeklyLimit}",
            userId,
            userTier.Value,
            quotaResult.DailyUploadsUsed,
            quotaResult.DailyLimit,
            quotaResult.WeeklyUploadsUsed,
            quotaResult.WeeklyLimit);

        return (true, null, userTier.Value, null);
    }

    /// <summary>
    /// Finds an existing game or creates a new one based on provided gameId or metadata.
    /// Returns (success, errorMessage, gameId).
    /// </summary>
    private async Task<(bool Success, string? ErrorMessage, Guid? GameId)> FindOrCreateGameAsync(
        string? gameId,
        PdfUploadMetadata? metadata,
        CancellationToken cancellationToken)
    {
        // Legacy path: gameId provided (backward compatibility)
        if (!string.IsNullOrWhiteSpace(gameId))
        {
            if (!Guid.TryParse(gameId, out var parsedGameId))
            {
                return (false, "Invalid game ID format.", null);
            }

            // Step 1: direct games.Id match (local or legacy path)
            var existingGame = await _db.SharedGames
                .FirstOrDefaultAsync(g => g.Id == parsedGameId, cancellationToken)
                .ConfigureAwait(false);

            // Step 2: if not matched by Id, look up by SharedGameId with deterministic ordering
            // (oldest games row wins to avoid non-deterministic FirstOrDefault behavior when
            // multiple rows share the same SharedGameId — e.g. different version/language entries)
            if (existingGame == null)
            {
                existingGame = await _db.SharedGames
                    .Where(g => g.Id == parsedGameId)
                    .OrderBy(g => g.CreatedAt)
                    .FirstOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            if (existingGame == null)
            {
                // Post-Phase2d: the legacy `games` auto-create path is gone. The PDF must reference
                // an existing shared_games row (which is what `existingGame` is now).
                return (false, "Game not found. Please select a valid game before uploading.", null);
            }

            _logger.LogInformation("Using existing game {GameId} for PDF upload (matched by {InputId})",
                existingGame.Id, parsedGameId);
            return (true, null, existingGame.Id);  // Return games.Id, not input SharedGameId
        }

        // New path: metadata provided (auto-create)
        if (metadata != null)
        {
            // Validate metadata
            if (string.IsNullOrWhiteSpace(metadata.GameName))
            {
                return (false, "Game name is required when using metadata.", null);
            }

            // Post-Phase2d: VersionType/Language/VersionNumber are gone with GameEntity.
            // Match by Title only against shared_games.
            var existingGame = await _db.SharedGames
                .Where(g => g.Title == metadata.GameName && !g.IsDeleted)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

            if (existingGame != null)
            {
                _logger.LogInformation(
                    "Found existing shared game {GameId} for {GameName}",
                    existingGame.Id, metadata.GameName);

                return (true, null, existingGame.Id);
            }

            // Post-Phase2d: auto-create of a SharedGame from minimal metadata is not supported
            // (SharedGameEntity has many required fields not present in PdfUploadMetadata).
            // Callers must pre-create the shared game via the catalog import flow.
            return (false, $"Game '{metadata.GameName}' not found in catalog. Please import it first via the catalog flow.", null);
        }

        // Neither gameId nor metadata provided
        return (false, "Either gameId or game metadata (gameName, versionType, language, versionNumber) must be provided.", null);
    }

    /// <summary>
    /// Stores file in blob storage and creates database record.
    /// Returns (success, storageResult, pdfDoc).
    /// </summary>
    private async Task<(bool Success, BlobStorageResult Result, PdfDocumentEntity? PdfDoc)> StoreFileAndCreateRecordAsync(
        IFormFile file,
        string fileName,
        string? gameId,
        Guid userId,
        Guid? privateGameId,
        CancellationToken cancellationToken,
        string? contentHash = null,
        string? uploaderRole = null)
    {
        try
        {
            // Resolve resourceKey early to surface validation errors with a clear message
            // instead of letting an empty string propagate to PathSecurity.ValidateIdentifier
            // and produce a misleading "Unexpected error storing file" log (review finding #1).
            var resourceKey = gameId ?? privateGameId?.ToString();
            if (string.IsNullOrWhiteSpace(resourceKey))
            {
                _logger.LogError(
                    "Cannot upload PDF '{FileName}': neither gameId nor privateGameId provided",
                    fileName);
                return (false, new BlobStorageResult(false, null, null, 0, "PDF upload requires gameId or privateGameId"), null);
            }

            // Store file in blob storage
            BlobStorageResult storageResult;
            using (var stream = file.OpenReadStream())
            {
                storageResult = await _blobStorageService.StoreAsync(stream, fileName, BlobCategory.Pdf, resourceKey, cancellationToken).ConfigureAwait(false);
            }

            if (!storageResult.Success || string.IsNullOrWhiteSpace(storageResult.FileId))
            {
                RecordUploadMetricSafely("storage_failed", file.Length);
                return (false, storageResult, null);
            }

            _logger.LogInformation("Saved PDF file to {FilePath}", storageResult.FilePath);

            // Bug #2 fix: at this point `gameId` is always a resolved games.Id
            // (FindOrCreateGameAsync returns games.Id, not an input SharedGameId).
            // Look up the games row to propagate its SharedGameId FK to the new
            // PdfDocumentEntity, enabling RAG queries by shared_games.id through
            // the downstream backfill logic.
            Guid? resolvedGameId = !string.IsNullOrEmpty(gameId) ? Guid.Parse(gameId) : null;
            Guid? resolvedSharedGameId = null;

            if (resolvedGameId.HasValue)
            {
                resolvedSharedGameId = await _db.SharedGames
                    .AsNoTracking()
                    .Where(g => g.Id == resolvedGameId.Value)
                    .Select(g => g.Id)
                    .FirstOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            // Create database record
            var pdfDoc = new PdfDocumentEntity
            {
                Id = Guid.Parse(storageResult.FileId!),
                SharedGameId = resolvedSharedGameId,
                FileName = fileName,
                FilePath = storageResult.FilePath!,
                FileSizeBytes = storageResult.FileSizeBytes,
                ContentType = file.ContentType,
                UploadedByUserId = userId,
                UploadedAt = _timeProvider.GetUtcNow().UtcDateTime,

                PrivateGameId = privateGameId, // Issue #3664
                ContentHash = contentHash,
                // #5281: an editor's or admin's upload on a catalog game is catalog content; a user's stays theirs.
                IsPublic = PdfVisibility.IsPublicAtCreation(uploaderRole, resolvedSharedGameId, privateGameId),
            };

            _db.PdfDocuments.Add(pdfDoc);
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            _logger.LogInformation("Created PDF document record {PdfId} for game {GameId}", storageResult.FileId, gameId);

            // Initialize progress tracking
            pdfDoc.ProcessingProgress = new ProcessingProgress
            {
                CurrentStep = ProcessingStep.Uploading,
                PercentComplete = 20,
                ElapsedTime = TimeSpan.Zero,
                EstimatedTimeRemaining = null,
                PagesProcessed = 0,
                TotalPages = 0,
                StartedAt = _timeProvider.GetUtcNow().UtcDateTime,
                CompletedAt = null,
                ErrorMessage = null
            };
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            return (true, storageResult, pdfDoc);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (IOException ex)
        {
            RecordUploadMetricSafely("error_io", file?.Length);
            _logger.LogError(ex, "File I/O error during PDF upload for game {GameId}", gameId);
            throw new PdfStorageException("Failed to save PDF file: I/O error occurred.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            RecordUploadMetricSafely("error_access", file?.Length);
            _logger.LogError(ex, "Access denied during PDF upload for game {GameId}", gameId);
            throw new PdfStorageException("Failed to save PDF file: Access denied to storage location.", ex);
        }
        catch (DbUpdateException ex)
        {
            RecordUploadMetricSafely("error_database", file?.Length);
            _logger.LogError(ex, "Database error during PDF upload for game {GameId}", gameId);
            throw new PdfStorageException("Failed to save PDF metadata: Database error occurred.", ex);
        }
#pragma warning disable CA1031 // Do not catch general exception types
#pragma warning disable S125 // Sections of code should not be commented out
        // CQRS HANDLER BOUNDARY: Wrap all unexpected exceptions during PDF upload
        // into domain-specific PdfStorageException for consistent error handling upstream
#pragma warning restore S125
        catch (Exception ex)
#pragma warning restore CA1031
        {
            RecordUploadMetricSafely("error_unexpected", file?.Length);
            _logger.LogError(ex, "Unexpected error during PDF upload for game {GameId}", gameId);
            throw new PdfStorageException($"Failed to upload PDF: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Reserves quota and starts background PDF processing.
    /// </summary>
    private async Task<PdfUploadResult> ReserveQuotaAndStartProcessingAsync(
        Guid userId,
        string gameId,
        IFormFile file,
        BlobStorageResult storageResult,
        PdfDocumentEntity pdfDoc,
        CancellationToken cancellationToken)
    {
        var reservationResult = await _quotaService.ReserveQuotaAsync(userId, storageResult.FileId!, cancellationToken).ConfigureAwait(false);

        if (!reservationResult.Reserved)
        {
            await CleanupStoredUploadAsync(storageResult.FileId!, gameId, pdfDoc, cancellationToken).ConfigureAwait(false);
            RecordUploadMetricSafely("quota_reservation_failed", file.Length);
            return new PdfUploadResult(false, reservationResult.ErrorMessage!, null);
        }

        _logger.LogInformation(
            "Quota reserved for user {UserId}, PDF {PdfId}, expires at {ExpiresAt}",
            userId, storageResult.FileId, reservationResult.ExpiresAt);

        // Start background processing via fire-and-forget. Only uploads by users below Editor get
        // here: admin and editor uploads are queued instead (EnqueueForProcessingAsync, ADR-100), so
        // the queue is never a second owner of this document. The task claims the document atomically
        // (ValidateAndPrepareProcessingAsync), like the worker, process-pending and recovery at
        // startup: whichever claims first processes it, the others do nothing.
        _backgroundTaskService.ExecuteWithCancellation(
            storageResult.FileId!,
            (ct) => ProcessPdfAsync(storageResult.FileId!, storageResult.FilePath!, userId, ct));

        await InvalidateCacheSafelyAsync(gameId, "PDF upload", cancellationToken).ConfigureAwait(false);

        RecordUploadMetricSafely("success", file.Length);

        // Issue #5187: Auto-create EntityLink Game → KbCard for PDF-KB association (shared games only)
        await CreateKbCardEntityLinkSafelyAsync(pdfDoc.Id, pdfDoc.SharedGameId ?? Guid.Empty, userId, cancellationToken).ConfigureAwait(false);

        return new PdfUploadResult(true, "PDF uploaded successfully", ToDocumentDto(pdfDoc));
    }

    private static PdfDocumentDto ToDocumentDto(PdfDocumentEntity pdfDoc) => new(
        Id: pdfDoc.Id,
        GameId: pdfDoc.SharedGameId,
        FileName: pdfDoc.FileName,
        FilePath: pdfDoc.FilePath,
        FileSizeBytes: pdfDoc.FileSizeBytes,

        UploadedAt: pdfDoc.UploadedAt,
        ProcessedAt: pdfDoc.ProcessedAt,
        PageCount: pdfDoc.PageCount,
        ProcessingState: pdfDoc.ProcessingState,
        ProgressPercentage: MapEntityStateToProgress(pdfDoc.ProcessingState),
        RetryCount: pdfDoc.RetryCount,
        DocumentCategory: pdfDoc.DocumentCategory,
        BaseDocumentId: pdfDoc.BaseDocumentId,
        IsActiveForRag: pdfDoc.IsActiveForRag,
        HasAcceptedDisclaimer: pdfDoc.CopyrightDisclaimerAcceptedAt.HasValue,
        VersionLabel: pdfDoc.VersionLabel
    );

    /// <summary>
    /// Removes the stored object and the database record of an upload that cannot go on: quota
    /// reservation failed, or (#4443) the job could not be enqueued.
    /// </summary>
    private async Task CleanupStoredUploadAsync(
        string fileId,
        string gameId,
        PdfDocumentEntity pdfDoc,
        CancellationToken cancellationToken)
    {
        try
        {
            await _blobStorageService.DeleteAsync(fileId, BlobCategory.Pdf, gameId, cancellationToken).ConfigureAwait(false);
            _db.PdfDocuments.Remove(pdfDoc);
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception cleanupEx)
        {
            _logger.LogWarning(cleanupEx, "Failed to clean up the stored upload of PDF {PdfId}", fileId);
        }
    }

    /// <summary>
    /// Handles PDF upload for private games (Issue #3664).
    /// Validates ownership and stores PDF linked to PrivateGame.
    /// </summary>
    private async Task<PdfUploadResult> HandlePrivateGamePdfUploadAsync(
        Guid privateGameId,
        Guid userId,
        IFormFile file,
        string fileName,
        string? contentHash,
        CancellationToken cancellationToken)
    {
        // Validate private game exists and user is owner using repository pattern
        if (_privateGameRepository == null)
        {
            _logger.LogError("PrivateGameRepository not injected for private game PDF upload");
            return new PdfUploadResult(false, "Service configuration error", null);
        }

        var privateGame = await _privateGameRepository.GetByIdAsync(privateGameId, cancellationToken).ConfigureAwait(false);

        if (privateGame == null)
        {
            _logger.LogWarning("Private game {PrivateGameId} not found for PDF upload", privateGameId);
            return new PdfUploadResult(false, "Private game not found", null);
        }

        if (privateGame.OwnerId != userId)
        {
            _logger.LogWarning(
                "User {UserId} attempted to upload PDF for private game {PrivateGameId} owned by {OwnerId}",
                userId, privateGameId, privateGame.OwnerId);
            return new PdfUploadResult(false, "You can only upload PDFs for your own private games", null);
        }

        // Private games don't have a shared GameEntity — GameId is null, PrivateGameId is set
        // Store file and create database record with PrivateGameId (GameId = null)
        var (storageSuccess, storageResult, pdfDoc) = await StoreFileAndCreateRecordAsync(
            file, fileName, null, userId, privateGameId, cancellationToken, contentHash).ConfigureAwait(false);

        if (!storageSuccess)
        {
            return new PdfUploadResult(false, storageResult.ErrorMessage ?? "Failed to store file", null);
        }

        // Start background processing (no quota needed for private game PDFs).
        // Recovery handled by RetryFailedPdfsJob — see comment in the regular path.
        _backgroundTaskService.ExecuteWithCancellation(
            pdfDoc!.Id.ToString(),
            ct => ProcessPdfAsync(pdfDoc.Id.ToString(), pdfDoc.FilePath, userId, ct));

        _logger.LogInformation(
            "PDF uploaded successfully for private game {PrivateGameId}: {FileName} ({FileSize} bytes)",
            privateGameId, fileName, file.Length);

        var documentDto = ToDocumentDto(pdfDoc);

        return new PdfUploadResult(true, "PDF upload started successfully", documentDto);
    }
}
