using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.BoundedContexts.DocumentProcessing.Domain.Events;
using Api.BoundedContexts.DocumentProcessing.Domain.ValueObjects;
using Api.SharedKernel.Domain.Entities;

namespace Api.BoundedContexts.DocumentProcessing.Domain.Entities;

/// <summary>
/// PdfDocument aggregate root representing an uploaded PDF with extraction metadata.
/// Issue #2029: Added Language support for PDF language filtering
/// Issue #4215: Added granular 7-state processing pipeline
/// </summary>
internal sealed class PdfDocument : AggregateRoot<Guid>
{
    public Guid GameId { get; private set; }
    public FileName FileName { get; private set; }
    public string FilePath { get; private set; }
    public FileSize FileSize { get; private set; }
    public string ContentType { get; private set; }

    /// <summary>
    /// Chi ha caricato il PDF. <c>null</c> quando il suo account è stato cancellato e il PDF è rimasto perché un altro
    /// utente lo usa (#5369, #4638 decisione (a)): un <c>null</c> non è l'uploader di nessuno.
    /// </summary>
    public Guid? UploadedByUserId { get; private set; }
    public DateTime UploadedAt { get; private set; }

    // Issue #4215: New granular state tracking (7 states)
    public PdfProcessingState ProcessingState { get; private set; }

    public DateTime? ProcessedAt { get; private set; }
    public int? PageCount { get; private set; }
    public string? ProcessingError { get; private set; }

    // Issue #4216: Retry mechanism and error categorization
    public int RetryCount { get; private set; }
    public int MaxRetries => 3;
    public ErrorCategory? ErrorCategory { get; private set; }
    public PdfProcessingState? FailedAtState { get; private set; }

    // Issue #2029: Language detection for PDF filtering
    public LanguageCode Language { get; private set; }

    // E5-1: Language confidence from detection and manual override
    public double? LanguageConfidence { get; private set; }
    public string? LanguageOverride { get; private set; }
    public string? EffectiveLanguage => LanguageOverride ?? Language?.Value;

    // Issue #2051: Multi-document collection support
    public Guid? CollectionId { get; private set; }
    public DocumentType DocumentType { get; private set; }
    public int SortOrder { get; private set; }

    // Admin Wizard: Public library visibility (visible to all registered users)
    public bool IsPublic { get; private set; }

    // Issue #2732: Shared game document support
    public Guid? SharedGameId { get; private set; }
    public Guid? ContributorId { get; private set; }
    public Guid? SourceDocumentId { get; private set; }

    // Issue #3664: Private game PDF support
    public Guid? PrivateGameId { get; private set; }

    // PDF deduplication: SHA-256 hash of file content
    public string? ContentHash { get; private set; }

    // Issue #5443: Document classification for pipeline routing
    public DocumentCategory DocumentCategory { get; private set; }

    // Issue #5444: Self-referential FK for expansion/errata linkage to base rulebook
    public Guid? BaseDocumentId { get; private set; }

    // Issue #5446: Copyright disclaimer and RAG active toggle
    public DateTime? CopyrightDisclaimerAcceptedAt { get; private set; }
    public Guid? CopyrightDisclaimerAcceptedBy { get; private set; }
    public bool IsActiveForRag { get; private set; } = true;

    // RAG Copyright KB Cards: license tier for citation rendering
    public LicenseType LicenseType { get; private set; } = LicenseType.Copyrighted;

    // Issue #5447: User-editable version label (e.g., "2nd Edition", "v1.3 Errata")
    public string? VersionLabel { get; private set; }

    // Issue #1687: User-editable display title (distinct from immutable FileName).
    // Null = fall back to FileName for FE display.
    public string? Title { get; private set; }

    // Issue #1687: User-curated tags. Read-only collection; mutated only via SetTags.
    private readonly List<string> _tags = new();
    public IReadOnlyList<string> Tags => _tags.AsReadOnly();

    // Issue #1687: Audit columns recording the last user-driven metadata edit (D-3 last-write-wins).
    public DateTime? UpdatedAt { get; private set; }
    public Guid? UpdatedBy { get; private set; }

    // Issue #1852: L4 PDF cover extraction state (mirrors PdfDocumentEntity columns).
    public string? CoverR2Key { get; private set; }
    public PdfCoverGenerationStatus CoverGenerationStatus { get; private set; } = PdfCoverGenerationStatus.Pending;
    /// <summary>
    /// Zero-based index of the PDF page the cover was rendered from (or heuristically
    /// rejected/attempted, per <see cref="CoverGenerationStatus"/>). Mirrors the
    /// zero-based convention of <c>ShareRequest.CoverPageIndex</c>. Callers passing a
    /// 1-based page number (e.g. <c>MaterializePdfCoverCommand.PageNumber</c>) must
    /// convert before calling <see cref="MarkCoverGenerated"/>.
    /// </summary>
    public int? CoverPageIndex { get; private set; }
    public string? CoverGenerationError { get; private set; }

    /// <summary>
    /// #3373 D1 / #3401: transient-failure retry budget counter, mirrored from
    /// <c>PdfDocumentEntity.CoverGenerationAttempts</c>. Managed by the cover jobs
    /// directly on the entity; carried on the aggregate purely so the repository
    /// round-trip (<c>UpdateAsync</c> rebuilds + <c>DbSet.Update</c> the whole row)
    /// does not silently zero it.
    /// </summary>
    public int CoverGenerationAttempts { get; private set; }

    // Issue #4219: Per-state timing tracking for metrics and ETA
    public DateTime? UploadingStartedAt { get; private set; }
    public DateTime? ExtractingStartedAt { get; private set; }
    public DateTime? ChunkingStartedAt { get; private set; }
    public DateTime? EmbeddingStartedAt { get; private set; }
    public DateTime? IndexingStartedAt { get; private set; }

    // Issue #4219: Progress tracking and ETA calculation
    public int ProgressPercentage => CalculateProgressPercentage();

    /// <summary>
    /// Token di concorrenza ottimistica (colonna di sistema PostgreSQL <c>xmin</c>, ADR-060).
    /// <para>
    /// #3694 — deve attraversare l'aggregato perché <c>PdfDocumentRepository.UpdateAsync</c>
    /// persiste un grafo <b>detached</b> (<c>MapToPersistence</c> + <c>DbSet.Update()</c>): EF non
    /// ha una riga tracciata da cui ricavare l'<i>original value</i> del token e usa quello sulla
    /// proprietà. Senza questo trasporto valeva sempre <c>0</c> — mai un xid reale — quindi ogni
    /// UPDATE emetteva <c>WHERE xmin = 0</c>, colpiva 0 righe e falliva con
    /// <c>DbUpdateConcurrencyException</c> <b>anche senza concorrenza</b>.
    /// </para>
    /// <para>
    /// Il difetto è arrivato in produzione con #3658 (conversione da <c>bytea</c> a <c>xmin</c>)
    /// perché prima la coincidenza lo mascherava: <c>RowVersion</c> era NULL sull'entità e sulla
    /// riga, quindi EF generava <c>row_version IS NULL</c>, sempre vero.
    /// </para>
    /// <para>
    /// Vale <c>0</c> per un documento appena creato: quel percorso è un INSERT, dove il token non
    /// si usa ed è Postgres a valorizzarlo.
    /// </para>
    /// </summary>
    public uint XminVersion { get; private set; }
    public TimeSpan? EstimatedTimeRemaining { get; private set; }
    public TimeSpan? TotalDuration => ProcessedAt.HasValue ? ProcessedAt.Value - UploadedAt : null;

#pragma warning disable CS8618
    private PdfDocument() : base() { }
#pragma warning restore CS8618

    public PdfDocument(
        Guid id,
        Guid gameId,
        FileName fileName,
        string filePath,
        FileSize fileSize,
        Guid uploadedByUserId,
        LanguageCode? language = null,
        Guid? collectionId = null,
        DocumentType? documentType = null,
        int sortOrder = 0,
        DocumentCategory documentCategory = DocumentCategory.Rulebook) : base(id)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("File path cannot be empty", nameof(filePath));

        if (sortOrder < 0)
            throw new ArgumentException("Sort order cannot be negative", nameof(sortOrder));

        GameId = gameId;
        // Post-Phase 2d (issue #1320 + #1345): GameEntity is gone and the
        // canonical PdfDocument FK to shared_games is SharedGameId. Repositories
        // (FindByGameIdAsync, …) filter on SharedGameId, so the legacy ctor
        // mirrors GameId into SharedGameId to keep them in sync when the caller
        // is constructing a shared-game PDF. Private-game PDFs go through the
        // Create() factory which sets sharedGameId/privateGameId explicitly.
        SharedGameId = gameId;
        FileName = fileName;
        FilePath = filePath;
        FileSize = fileSize;
        ContentType = "application/pdf";
        UploadedByUserId = uploadedByUserId;
        UploadedAt = DateTime.UtcNow;

        // Issue #4215: Initialize with new granular state
        ProcessingState = PdfProcessingState.Pending;
        // Issue #4216: Initialize retry tracking
        RetryCount = 0;

        Language = language ?? LanguageCode.English; // Default to English
        CollectionId = collectionId;
        DocumentType = documentType ?? ValueObjects.DocumentType.Base; // Default to base
        SortOrder = sortOrder;

        // Issue #5443: Document classification for pipeline routing
        DocumentCategory = documentCategory;
    }

    /// <summary>
    /// Reconstitutes a PdfDocument from persistence.
    /// Issue #2140: Replaces reflection-based property mutation
    /// Issue #2732: Added SharedGameId, ContributorId, SourceDocumentId
    /// Issue #3664: Added PrivateGameId
    /// Issue #4215: Added ProcessingState enum support
    /// Issue #4216: Added retry tracking fields
    /// Issue #4219: Added per-state timing fields and ETA
    /// </summary>
    public static PdfDocument Reconstitute(
        Guid id,
        Guid gameId,
        FileName fileName,
        string filePath,
        FileSize fileSize,
        Guid? uploadedByUserId,
        DateTime uploadedAt,
        DateTime? processedAt,
        int? pageCount,
        string? processingError,
        LanguageCode language,
        Guid? collectionId = null,
        DocumentType? documentType = null,
        int sortOrder = 0,
        bool isPublic = false,
        Guid? sharedGameId = null,
        Guid? contributorId = null,
        Guid? sourceDocumentId = null,
        Guid? privateGameId = null,
        PdfProcessingState? processingState = null,
        int retryCount = 0,
        ErrorCategory? errorCategory = null,
        PdfProcessingState? failedAtState = null,
        DateTime? uploadingStartedAt = null,
        DateTime? extractingStartedAt = null,
        DateTime? chunkingStartedAt = null,
        DateTime? embeddingStartedAt = null,
        DateTime? indexingStartedAt = null,
        string? contentHash = null,
        DocumentCategory? documentCategory = null,
        Guid? baseDocumentId = null,
        DateTime? copyrightDisclaimerAcceptedAt = null,
        Guid? copyrightDisclaimerAcceptedBy = null,
        bool isActiveForRag = true,
        string? versionLabel = null,
        double? languageConfidence = null,
        string? languageOverride = null,
        string? title = null,
        IReadOnlyList<string>? tags = null,
        DateTime? updatedAt = null,
        Guid? updatedBy = null,
        string? coverR2Key = null,
        string? coverGenerationStatus = null,
        int? coverPageIndex = null,
        string? coverGenerationError = null,
        int coverGenerationAttempts = 0,
        uint xminVersion = 0,
        LicenseType licenseType = LicenseType.Copyrighted)
    {
        var document = new PdfDocument
        {
            XminVersion = xminVersion,
            Id = id,
            GameId = gameId,
            FileName = fileName,
            FilePath = filePath,
            FileSize = fileSize,
            ContentType = "application/pdf",
            UploadedByUserId = uploadedByUserId,
            UploadedAt = uploadedAt,

            // Issue #4215: Use enum state, default to Pending
            ProcessingState = processingState ?? PdfProcessingState.Pending,

            ProcessedAt = processedAt,
            PageCount = pageCount,
            ProcessingError = processingError,

            // Issue #4216: Retry tracking
            RetryCount = retryCount,
            ErrorCategory = errorCategory,
            FailedAtState = failedAtState,

            Language = language,
            CollectionId = collectionId,
            DocumentType = documentType ?? ValueObjects.DocumentType.Base,
            SortOrder = sortOrder,
            IsPublic = isPublic,
            SharedGameId = sharedGameId,
            ContributorId = contributorId,
            SourceDocumentId = sourceDocumentId,
            PrivateGameId = privateGameId,

            // Issue #4219: Timing fields
            UploadingStartedAt = uploadingStartedAt,
            ExtractingStartedAt = extractingStartedAt,
            ChunkingStartedAt = chunkingStartedAt,
            EmbeddingStartedAt = embeddingStartedAt,
            IndexingStartedAt = indexingStartedAt,

            // PDF deduplication
            ContentHash = contentHash,

            // Issue #5443: Document classification for pipeline routing
            DocumentCategory = documentCategory ?? DocumentCategory.Rulebook,

            // Issue #5444: Base document linkage
            BaseDocumentId = baseDocumentId,

            // Issue #5446: Copyright disclaimer and RAG toggle
            CopyrightDisclaimerAcceptedAt = copyrightDisclaimerAcceptedAt,
            CopyrightDisclaimerAcceptedBy = copyrightDisclaimerAcceptedBy,
            IsActiveForRag = isActiveForRag,

            // Issue #5447: Version label
            VersionLabel = versionLabel,

            // E5-1: Language confidence and override
            LanguageConfidence = languageConfidence,
            LanguageOverride = languageOverride,

            // Issue #1687: editable metadata + audit columns
            Title = title,
            UpdatedAt = updatedAt,
            UpdatedBy = updatedBy,

            // Issue #1852: cover state round-trip
            CoverR2Key = coverR2Key,
            CoverGenerationStatus = string.IsNullOrEmpty(coverGenerationStatus)
                ? PdfCoverGenerationStatus.Pending
                : Enum.Parse<PdfCoverGenerationStatus>(coverGenerationStatus, ignoreCase: true),
            CoverPageIndex = coverPageIndex,
            CoverGenerationError = coverGenerationError,
            CoverGenerationAttempts = coverGenerationAttempts,

            // #4347: dalla riga. Senza, l'aggregato diceva Copyrighted qualunque licenza avesse il PDF.
            LicenseType = licenseType
        };

        if (tags is { Count: > 0 })
        {
            document._tags.AddRange(tags);
        }

        // Issue #4219: Calculate ETA after reconstitution
        document.UpdateETA();

        return document;
    }

    /// <summary>
    /// Records the moment when the document finished processing (transition to Ready).
    /// Pure audit field setter — does NOT raise a domain event because:
    /// (1) ProcessedAt is metadata, not a state-change consumers care about beyond the
    ///     Ready transition itself; (2) TransitionTo(Ready) already raises
    ///     PdfStateChangedEvent + KbDocIndexedEvent which carry the meaningful signal.
    ///
    /// Invariant: caller MUST call this only after the aggregate has transitioned to
    /// Ready (i.e., the pipeline's structural finalization is complete). Throws if
    /// called from any other state.
    ///
    /// #2284 follow-up: replaces the legacy `pdfDoc.ProcessedAt = now` EF mutation
    /// that survived PR #2297 in FinalizeProcessingAsync.
    /// </summary>
    /// <param name="processedAt">The wall-clock time when processing completed.</param>
    public void MarkProcessed(DateTime processedAt)
    {
        if (ProcessingState != PdfProcessingState.Ready)
        {
            throw new InvalidOperationException(
                $"MarkProcessed can only be called after TransitionTo(Ready); current state is {ProcessingState}.");
        }
        ProcessedAt = processedAt;
    }

    // Issue #4215: Deprecated methods - use TransitionTo() instead
    // Deprecated: Use TransitionTo() instead (remove in Issue #4216)
    public void MarkAsProcessing()
    {
        if (ProcessingState == PdfProcessingState.Ready)
            throw new InvalidOperationException("Cannot reprocess completed document");

        // Fix: Pending → Uploading (not Extracting) to match state machine
        TransitionTo(PdfProcessingState.Uploading);
    }

    // Deprecated: Use TransitionTo() instead (remove in Issue #4216)
    public void MarkAsCompleted(int pageCount)
    {
        if (pageCount < 1)
            throw new ArgumentException("Page count must be at least 1", nameof(pageCount));

        // Complete the pipeline from current state to Ready
        while (ProcessingState != PdfProcessingState.Ready)
        {
            var nextState = ProcessingState switch
            {
                PdfProcessingState.Pending => PdfProcessingState.Uploading,
                PdfProcessingState.Uploading => PdfProcessingState.Extracting,
                PdfProcessingState.Extracting => PdfProcessingState.Chunking,
                PdfProcessingState.Chunking => PdfProcessingState.Embedding,
                PdfProcessingState.Embedding => PdfProcessingState.Indexing,
                PdfProcessingState.Indexing => PdfProcessingState.Ready,
                _ => throw new InvalidOperationException($"Cannot complete from state {ProcessingState}")
            };
            TransitionTo(nextState);
        }

        PageCount = pageCount;
        ProcessingError = null;
        ProcessedAt = DateTime.UtcNow;
    }

    // Deprecated: Use MarkAsFailed(error, category, state) instead (remove in Issue #4216)
    public void MarkAsFailed(string error)
    {
        MarkAsFailed(error, Enums.ErrorCategory.Unknown, ProcessingState);
    }

    /// <summary>
    /// Marks the document as failed with error categorization.
    /// Issue #4216: Enhanced failure tracking with category and recovery point.
    /// </summary>
    /// <param name="error">The error message.</param>
    /// <param name="category">The error category for retry strategy.</param>
    /// <param name="failedAtState">The state where failure occurred.</param>
    public void MarkAsFailed(string error, ErrorCategory category, PdfProcessingState failedAtState)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);

        ProcessingError = error;
        ErrorCategory = category;
        FailedAtState = failedAtState;
        TransitionTo(PdfProcessingState.Failed);
        ProcessedAt = DateTime.UtcNow;

        // Issue #4220: Emit event for notification system
        AddDomainEvent(new PdfFailedEvent(Id, category, failedAtState, error, UploadedByUserId));
    }

    /// <summary>
    /// Determines if the document can be retried after failure.
    /// Issue #4216: Retry eligibility check.
    /// </summary>
    /// <returns>True if retry is allowed, false otherwise.</returns>
    public bool CanRetry()
    {
        return RetryCount < MaxRetries && ProcessingState == PdfProcessingState.Failed;
    }

    /// <summary>
    /// Retries processing from the failed state.
    /// Issue #4216: Manual retry mechanism.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when retry is not allowed.</exception>
    public void Retry()
    {
        if (!CanRetry())
        {
            throw new InvalidOperationException(
                $"Cannot retry: RetryCount={RetryCount}, MaxRetries={MaxRetries}, State={ProcessingState}");
        }

        RetryCount++;

        // Reset to Pending so the pipeline re-claims and re-runs the document from the start.
        // The pipeline has NO true mid-pipeline resume (ProcessAsync always restarts from Extract),
        // and only a Pending PDF is claimable by IPdfClaimService.TryClaimPendingAsync. The old
        // "resume from FailedAtState ?? Extracting" left the document in a non-Pending state that
        // no runtime rail could claim, so a retry never actually reprocessed (bug-hunt B11, #3269).
        // Failed → Pending is permitted by ValidateStateTransition (Failed → any recovery state).
        TransitionTo(PdfProcessingState.Pending);

        // Clear error state
        ProcessingError = null;
        ProcessedAt = null;

        // Emit event to trigger the retry notification. The actual pipeline resumption is driven by
        // the EnqueuePdfCommand dispatched by RetryPdfProcessingCommandHandler after this returns.
        AddDomainEvent(new PdfRetryInitiatedEvent(Id, RetryCount, UploadedByUserId));
    }

    /// <summary>
    /// Transitions the document to a new processing state with validation.
    /// Issue #4215: Granular state machine for 7-state pipeline.
    /// </summary>
    /// <param name="newState">The target state.</param>
    /// <exception cref="InvalidOperationException">Thrown when transition is not allowed.</exception>
    public void TransitionTo(PdfProcessingState newState)
    {
        var previousState = ProcessingState;

        // Validate state transition
        ValidateStateTransition(previousState, newState);

        // Update state
        ProcessingState = newState;

        // Issue #4219: Record timing when entering a new state
        RecordStateStartTime(newState);

        // Emit domain event for real-time updates (Issue #4218)
        AddDomainEvent(new PdfStateChangedEvent(Id, previousState, newState, UploadedByUserId));

        // BE-3 #1590 B2: when entering Ready, also raise a dedicated KbDocIndexedEvent for the
        // activity log. PdfStateChangedEvent stays for internal handlers (cache, metrics, UI
        // real-time); KbDocIndexedEvent is the user-meaningful "doc indexed" milestone for the
        // activity rail. gameName is null — resolved query-time by the activity endpoint via
        // SharedGameRepository (pure domain method has no repository access).
        if (newState == PdfProcessingState.Ready)
        {
            AddDomainEvent(new KbDocIndexedEvent(
                aggregateId: Id,
                userId: UploadedByUserId,
                fileName: FileName.Value,
                gameId: SharedGameId,
                gameName: null,
                pageCount: PageCount
            ));
        }
    }

    /// <summary>
    /// Validates that a state transition is allowed.
    /// Issue #4215: Prevent invalid state transitions.
    /// </summary>
    private void ValidateStateTransition(PdfProcessingState current, PdfProcessingState next)
    {
        // Terminal states cannot transition (except Failed can retry)
        if (current == PdfProcessingState.Ready)
            throw new InvalidOperationException("Cannot transition from Ready state");

        // Allow retry: Failed → any recovery state
        if (current == PdfProcessingState.Failed)
            return; // Retry mechanism (Issue #4216) handles this

        // Validate forward progression only (no backwards except retry)
        var validTransitions = current switch
        {
            PdfProcessingState.Pending => new[] { PdfProcessingState.Uploading, PdfProcessingState.Failed },
            PdfProcessingState.Uploading => new[] { PdfProcessingState.Extracting, PdfProcessingState.Failed },
            PdfProcessingState.Extracting => new[] { PdfProcessingState.Chunking, PdfProcessingState.Failed },
            PdfProcessingState.Chunking => new[] { PdfProcessingState.Embedding, PdfProcessingState.Failed },
            PdfProcessingState.Embedding => new[] { PdfProcessingState.Indexing, PdfProcessingState.Failed },
            PdfProcessingState.Indexing => new[] { PdfProcessingState.Ready, PdfProcessingState.Failed },
            _ => Array.Empty<PdfProcessingState>()
        };

        if (!validTransitions.Contains(next))
        {
            throw new InvalidOperationException(
                $"Invalid state transition: {current} → {next}. Allowed: {string.Join(", ", validTransitions)}");
        }
    }

    /// <summary>
    /// Calculates progress percentage based on current processing state.
    /// Issue #4219: Progress tracking for UI display.
    /// </summary>
    /// <returns>Progress percentage (0-100)</returns>
    private int CalculateProgressPercentage()
    {
        return ProcessingState switch
        {
            PdfProcessingState.Pending => 0,
            PdfProcessingState.Uploading => 10,
            PdfProcessingState.Extracting => 30,
            PdfProcessingState.Chunking => 50,
            PdfProcessingState.Embedding => 70,
            PdfProcessingState.Indexing => 90,
            PdfProcessingState.Ready => 100,
            PdfProcessingState.Failed => 0,
            _ => 0
        };
    }

    /// <summary>
    /// Updates the estimated time remaining based on current progress.
    /// Issue #4219: ETA calculation for user expectation management.
    /// MVP: Static calculation (2 seconds per page per remaining state).
    /// Future: ML-based predictor using historical data (Phase 2).
    /// </summary>
    public void UpdateETA()
    {
        // Terminal states have no remaining time
        if (ProcessingState == PdfProcessingState.Ready || ProcessingState == PdfProcessingState.Failed)
        {
            EstimatedTimeRemaining = TimeSpan.Zero;
            return;
        }

        // MVP: Static calculation
        // Assumptions:
        // - 2 seconds per page per state
        // - Remaining states = 6 - current state index
        var stateIndex = (int)ProcessingState; // Pending=0, Uploading=1, ..., Indexing=5
        var remainingStates = 6 - stateIndex;
        var avgSecondsPerState = 2 * (PageCount ?? 10); // Default to 10 pages if unknown

        EstimatedTimeRemaining = TimeSpan.FromSeconds(avgSecondsPerState * remainingStates);
    }

    /// <summary>
    /// Records the start time for the current state transition.
    /// Issue #4219: Per-state timing tracking.
    /// </summary>
    /// <param name="state">The state being transitioned to</param>
    private void RecordStateStartTime(PdfProcessingState state)
    {
        var now = DateTime.UtcNow;

        switch (state)
        {
            case PdfProcessingState.Uploading:
                UploadingStartedAt = now;
                break;
            case PdfProcessingState.Extracting:
                ExtractingStartedAt = now;
                break;
            case PdfProcessingState.Chunking:
                ChunkingStartedAt = now;
                break;
            case PdfProcessingState.Embedding:
                EmbeddingStartedAt = now;
                break;
            case PdfProcessingState.Indexing:
                IndexingStartedAt = now;
                break;
        }

        // Update ETA after state change
        UpdateETA();
    }

    /// <summary>
    /// Sets the SHA-256 content hash for deduplication.
    /// </summary>
    public void SetContentHash(string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        ContentHash = hash;
    }

    /// <summary>
    /// Links this document to a base rulebook document.
    /// Issue #5444: Expansion/errata documents can reference their base rulebook.
    /// </summary>
    public void LinkToBaseDocument(Guid baseDocumentId)
    {
        if (baseDocumentId == Guid.Empty)
            throw new ArgumentException("Base document ID cannot be empty", nameof(baseDocumentId));

        if (baseDocumentId == Id)
            throw new ArgumentException("A document cannot reference itself as base document", nameof(baseDocumentId));

        BaseDocumentId = baseDocumentId;
    }

    /// <summary>
    /// Removes the link to a base document.
    /// Issue #5444: Allows unlinking from base rulebook.
    /// </summary>
    public void UnlinkBaseDocument()
    {
        BaseDocumentId = null;
    }

    /// <summary>
    /// Accepts the copyright disclaimer for this document.
    /// Issue #5446: Required before processing starts.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the disclaimer has already been accepted.</exception>
    public void AcceptCopyrightDisclaimer(Guid userId)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("User ID cannot be empty", nameof(userId));

        if (CopyrightDisclaimerAcceptedAt.HasValue)
            throw new InvalidOperationException("Copyright disclaimer has already been accepted");

        CopyrightDisclaimerAcceptedAt = DateTime.UtcNow;
        CopyrightDisclaimerAcceptedBy = userId;
    }

    /// <summary>
    /// Sets whether this document is active for RAG search.
    /// Issue #5446: Deactivated docs remain in pgvector but excluded from search.
    /// </summary>
    public void SetActiveForRag(bool isActive)
    {
        IsActiveForRag = isActive;
    }

    /// <summary>
    /// Checks if the copyright disclaimer has been accepted.
    /// Issue #5446: Upload blocked until disclaimer accepted (admin exempt).
    /// </summary>
    public bool HasAcceptedDisclaimer => CopyrightDisclaimerAcceptedAt.HasValue;

    /// <summary>
    /// Sets the user-editable version label.
    /// Issue #5447: e.g., "2nd Edition", "v1.3 Errata".
    /// </summary>
    public void SetVersionLabel(string? versionLabel)
    {
        if (versionLabel is not null && versionLabel.Length > 100)
            throw new ArgumentException("Version label cannot exceed 100 characters", nameof(versionLabel));

        VersionLabel = versionLabel?.Trim();
    }

    /// <summary>
    /// Reclassifies the document with new category, base document link, and version label.
    /// Issue #5447: Admin can reclassify documents post-upload.
    /// </summary>
    public void Reclassify(DocumentCategory category, Guid? baseDocumentId, string? versionLabel)
    {
        DocumentCategory = category;

        if (baseDocumentId.HasValue)
            LinkToBaseDocument(baseDocumentId.Value);
        else
            UnlinkBaseDocument();

        SetVersionLabel(versionLabel);
    }

    // ── Issue #1687: editable metadata mutators (KbEditorDesktop PATCH endpoint) ──

    /// <summary>
    /// Sets the user-editable display title. Null, empty, or whitespace input clears the title.
    /// Issue #1687 D-5: distinct from immutable FileName.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when the editor id is empty, or the trimmed title exceeds 200 characters.</exception>
    public void SetTitle(string? title, Guid editorId)
    {
        EnsureValidEditorId(editorId);

        if (string.IsNullOrWhiteSpace(title))
        {
            Title = null;
        }
        else
        {
            var trimmed = title.Trim();
            if (trimmed.Length > 200)
                throw new ArgumentException("Title cannot exceed 200 characters", nameof(title));

            Title = trimmed;
        }

        StampAudit(editorId);
    }

    /// <summary>
    /// Sets the user-curated tags. Normalizes (trim + lowercase + filter-empty + dedup + sort)
    /// before storage so equality semantics are deterministic.
    /// Issue #1687 D-8: max 20 tags / 50 chars each.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when the editor id is empty, more than 20 tags are supplied, or any tag exceeds 50 chars after trim.</exception>
    public void SetTags(IEnumerable<string> tags, Guid editorId)
    {
        ArgumentNullException.ThrowIfNull(tags);
        EnsureValidEditorId(editorId);

        var raw = tags.ToList();
        if (raw.Count > 20)
            throw new ArgumentException("Tags cannot contain more than 20 items", nameof(tags));

        var normalized = new List<string>(raw.Count);
        foreach (var tag in raw)
        {
            if (string.IsNullOrWhiteSpace(tag))
                continue;

            var trimmed = tag.Trim();
            if (trimmed.Length > 50)
                throw new ArgumentException("Each tag cannot exceed 50 characters", nameof(tags));

            normalized.Add(trimmed.ToLowerInvariant());
        }

        var sorted = normalized
            .Distinct(StringComparer.Ordinal)
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToList();

        _tags.Clear();
        _tags.AddRange(sorted);

        StampAudit(editorId);
    }

    /// <summary>
    /// Sets the document category without clobbering the base-document linkage or version label
    /// (in contrast to <see cref="Reclassify"/> which is admin-grade and mutates all three).
    /// Issue #1687 D-6 / Task 4 alt: SRP-narrow mutator for KbEditorDesktop.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when the editor id is empty.</exception>
    public void SetCategory(DocumentCategory category, Guid editorId)
    {
        EnsureValidEditorId(editorId);

        DocumentCategory = category;
        StampAudit(editorId);
    }

    /// <summary>
    /// Editor-driven language override. Reuses the existing detection-pipeline path
    /// (<see cref="OverrideLanguage"/>) and additionally records the audit columns.
    /// Issue #1687 D-7: validator gates the whitelist before this call.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when the editor id is empty.</exception>
    public void OverrideLanguageByEditor(string? languageCode, Guid editorId)
    {
        EnsureValidEditorId(editorId);

        OverrideLanguage(languageCode);
        StampAudit(editorId);
    }

    private void StampAudit(Guid editorId)
    {
        UpdatedAt = TimeProvider.System.GetUtcNow().UtcDateTime;
        UpdatedBy = editorId;
    }

    private static void EnsureValidEditorId(Guid editorId)
    {
        if (editorId == Guid.Empty)
            throw new ArgumentException("Editor id cannot be empty", nameof(editorId));
    }

    /// <summary>
    /// Raises a <see cref="PdfMetadataChangedEvent"/> with the supplied change diff. Intended for the
    /// <c>UpdateKbDocMetadataCommandHandler</c> only — it knows the cross-field diff (old/new tuples)
    /// while individual aggregate mutators only see their own field.
    /// Issue #1687 D-9 / Task 6.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when <paramref name="changes"/> is empty.</exception>
    public void RaiseMetadataChangedEvent(IReadOnlyList<MetadataChange> changes, Guid editorId, string editorRole)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0)
            throw new ArgumentException("At least one change must be present to emit the metadata-changed event", nameof(changes));

        EnsureValidEditorId(editorId);
        if (string.IsNullOrWhiteSpace(editorRole))
            throw new ArgumentException("Editor role must be non-empty", nameof(editorRole));

        AddDomainEvent(new PdfMetadataChangedEvent(
            AggregateId: Id,
            UserId: editorId,
            EditorRole: editorRole,
            Changes: changes,
            GameId: SharedGameId));
    }

    // Issue #2029: Update detected language after processing
    public void UpdateLanguage(LanguageCode languageCode)
    {
        ArgumentNullException.ThrowIfNull(languageCode);
        Language = languageCode;
    }

    /// <summary>
    /// Sets the detected language with confidence score from automatic detection.
    /// E5-1: Language Intelligence for Game Night Improvvisata.
    /// </summary>
    /// <param name="languageCode">ISO 639-1 language code (e.g., "de", "it")</param>
    /// <param name="confidence">Detection confidence between 0.0 and 1.0</param>
    public void SetDetectedLanguage(string languageCode, double confidence)
    {
        if (confidence < 0.0 || confidence > 1.0)
            throw new ArgumentOutOfRangeException(nameof(confidence), "Confidence must be between 0.0 and 1.0");

        Language = new LanguageCode(languageCode);
        LanguageConfidence = confidence;
    }

    /// <summary>
    /// Manually overrides the detected language. Pass null or empty to clear the override.
    /// E5-1: Language Intelligence for Game Night Improvvisata.
    /// </summary>
    /// <param name="languageCode">ISO 639-1 language code, or null/empty to clear</param>
    public void OverrideLanguage(string? languageCode)
    {
        LanguageOverride = string.IsNullOrWhiteSpace(languageCode) ? null : languageCode;
    }

    /// <summary>
    /// Records successful PDF cover extraction and raises <see cref="PdfCoverGeneratedEvent"/>
    /// so SharedGame catalog can propagate the key. Issue #1852 (Gap A).
    /// </summary>
    /// <param name="coverR2Key">The R2 object key (DB-stored, un-suffixed) of the generated cover.</param>
    /// <param name="pageIndex">
    /// Zero-based index of the source PDF page. Callers with a 1-based page number
    /// must subtract 1 before calling this method.
    /// </param>
    public void MarkCoverGenerated(string coverR2Key, int pageIndex)
    {
        if (string.IsNullOrWhiteSpace(coverR2Key))
            throw new ArgumentException("Cover R2 key cannot be empty", nameof(coverR2Key));
        if (pageIndex < 0)
            throw new ArgumentException("Page index must be non-negative", nameof(pageIndex));

        CoverR2Key = coverR2Key;
        CoverGenerationStatus = PdfCoverGenerationStatus.Generated;
        CoverPageIndex = pageIndex;
        CoverGenerationError = null;

        AddDomainEvent(new PdfCoverGeneratedEvent(Id, SharedGameId, coverR2Key, pageIndex));
    }

    /// <summary>
    /// Records that the cover-extraction heuristic rejected all candidate pages
    /// (typically text-only PDFs). No event is raised — there is no L4 to propagate.
    /// Issue #1852.
    /// </summary>
    public void MarkCoverSkipped()
    {
        CoverGenerationStatus = PdfCoverGenerationStatus.Skipped;
        CoverR2Key = null;
        CoverPageIndex = null;
        CoverGenerationError = null;
    }

    /// <summary>
    /// Records a cover-extraction failure (extractor exception, R2 unreachable, etc.).
    /// Error is truncated to 512 chars to fit the DB column. No event is raised.
    /// Issue #1852.
    /// </summary>
    public void MarkCoverFailed(string error)
    {
        if (string.IsNullOrWhiteSpace(error))
            throw new ArgumentException("Error message cannot be empty", nameof(error));

        CoverGenerationStatus = PdfCoverGenerationStatus.Failed;
        CoverGenerationError = error.Length > 512 ? error[..512] : error;
    }

    // Issue #2051: Assign document to collection
    public void AssignToCollection(Guid collectionId, DocumentType documentType, int sortOrder)
    {
        if (collectionId == Guid.Empty)
            throw new ArgumentException("Collection ID cannot be empty", nameof(collectionId));

        ArgumentNullException.ThrowIfNull(documentType);

        if (sortOrder < 0)
            throw new ArgumentException("Sort order cannot be negative", nameof(sortOrder));

        CollectionId = collectionId;
        DocumentType = documentType;
        SortOrder = sortOrder;
    }

    // Issue #2051: Remove from collection
    public void RemoveFromCollection()
    {
        CollectionId = null;
        DocumentType = ValueObjects.DocumentType.Base; // Reset to default
        SortOrder = 0;
    }

    /// <summary>
    /// Makes this PDF visible in the public library (for registered users).
    /// </summary>
    public void MakePublic() => IsPublic = true;

    /// <summary>
    /// Makes this PDF private (only visible to uploader and admins).
    /// </summary>
    public void MakePrivate() => IsPublic = false;

    /// <summary>
    /// Links this PDF to a game.
    /// Issue #3372: Support linking PDF during game creation.
    /// </summary>
    /// <param name="gameId">The game ID to link to</param>
    public void LinkToGame(Guid gameId)
    {
        if (gameId == Guid.Empty)
            throw new ArgumentException("Game ID cannot be empty", nameof(gameId));

        GameId = gameId;
    }

    /// <summary>
    /// Creates a copy of this document for a shared game.
    /// Issue #2732: Document copying on share request approval
    /// </summary>
    /// <param name="source">Source document to copy</param>
    /// <param name="copyId">The copy's id, chosen by the caller: its file is stored under it
    /// (<c>PdfStorageKey.ForPdf</c>) before the entity exists (#5082)</param>
    /// <param name="sharedGameId">Target shared game ID</param>
    /// <param name="contributorId">User who contributed this document</param>
    /// <param name="newFilePath">Storage path for the copied file</param>
    /// <returns>New PdfDocument instance for shared game</returns>
    public static PdfDocument CreateCopy(
        PdfDocument source,
        Guid copyId,
        Guid sharedGameId,
        Guid contributorId,
        string newFilePath)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (copyId == Guid.Empty)
            throw new ArgumentException("Copy ID cannot be empty", nameof(copyId));

        if (sharedGameId == Guid.Empty)
            throw new ArgumentException("Shared game ID cannot be empty", nameof(sharedGameId));

        if (contributorId == Guid.Empty)
            throw new ArgumentException("Contributor ID cannot be empty", nameof(contributorId));

        if (string.IsNullOrWhiteSpace(newFilePath))
            throw new ArgumentException("New file path cannot be empty", nameof(newFilePath));

        var copy = new PdfDocument
        {
            Id = copyId,
            GameId = source.GameId,
            FileName = source.FileName,
            FilePath = newFilePath, // New storage path
            FileSize = source.FileSize,
            ContentType = "application/pdf",
            UploadedByUserId = contributorId, // Contributor becomes uploader
            UploadedAt = DateTime.UtcNow,

            // #5279: the copy has its own id and its own file, and no index — no vector_document, no chunks, no
            // embeddings. It starts where a new upload starts, and ShareRequestDocumentService queues it in the same
            // unit of work. Copying the source's state (#4215) made a copy of a Ready source Ready with nothing to
            // search, and left a copy of a source still in the pipeline in that state with no job to move it.
            ProcessingState = PdfProcessingState.Pending,

            ProcessedAt = null,
            PageCount = null,
            ProcessingError = null, // Clear errors on copy
            Language = source.Language,
            CollectionId = null, // Not in collection initially
            DocumentType = source.DocumentType,
            SortOrder = 0, // Reset sort order
            IsPublic = true, // Shared game documents are public by default
            SharedGameId = sharedGameId,
            ContributorId = contributorId,
            SourceDocumentId = source.Id, // Track lineage

            // Issue #5443: Copy document category
            DocumentCategory = source.DocumentCategory,

            // Issue #5444: Copy base document linkage
            BaseDocumentId = source.BaseDocumentId,

            // Issue #5446: Copy disclaimer
            CopyrightDisclaimerAcceptedAt = source.CopyrightDisclaimerAcceptedAt,
            CopyrightDisclaimerAcceptedBy = source.CopyrightDisclaimerAcceptedBy,
            // #5279: the contributor's toggle is about their own document; the approved copy belongs to the shared game.
            IsActiveForRag = true,

            // Issue #5447: Copy version label
            VersionLabel = source.VersionLabel,

            // #5279: no phase timestamps — they belong to the source's run; the copy's own run records its own.

            // E5-1: Copy language confidence and override
            LanguageConfidence = source.LanguageConfidence,
            LanguageOverride = source.LanguageOverride
        };

        // Issue #4219: Calculate ETA for copied document
        copy.UpdateETA();

        return copy;
    }
}
