using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.BoundedContexts.DocumentProcessing.Domain.Events;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.DocumentProcessing.Domain.ValueObjects;
using Api.Infrastructure;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Domain.ValueObjects;
using Api.SharedKernel.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Api.Infrastructure.Persistence;

namespace Api.BoundedContexts.DocumentProcessing.Infrastructure.Persistence;

internal class PdfDocumentRepository : RepositoryBase, IPdfDocumentRepository
{
    /// <summary>
    /// #4347: le colonne della riga che l'aggregato non porta, e che <see cref="MapToPersistence"/> quindi
    /// non scrive. <see cref="UpdateAsync"/> le esclude dall'UPDATE: prima le salvava al default della
    /// classe, cioè cancellava avanzamento, testo estratto, versione dell'indicizzatore, priorità e licenza
    /// a ogni transizione di stato e a ogni cambio di metadati.
    /// <para>
    /// Una colonna nuova dell'entità va o nel mapper o qui: <c>PdfDocumentRepositoryUnownedColumnsTests</c>
    /// fallisce con il suo nome finché non è in uno dei due.
    /// </para>
    /// </summary>
    internal static readonly IReadOnlyList<string> ColumnsNotOwnedByTheAggregate =
    [
        // Contenuto estratto, scritto dalle pipeline sull'entità.
        nameof(Api.Infrastructure.Entities.PdfDocumentEntity.ExtractedText),
        nameof(Api.Infrastructure.Entities.PdfDocumentEntity.CharacterCount),
        nameof(Api.Infrastructure.Entities.PdfDocumentEntity.StructuredElementsJson),
        nameof(Api.Infrastructure.Entities.PdfDocumentEntity.PageSpansJson),
        // Avanzamento del giro di elaborazione (vedi UpdateAsync per il nuovo tentativo).
        nameof(Api.Infrastructure.Entities.PdfDocumentEntity.ProcessingProgressJson),
        // Provenienza dell'indice e lavori che seguono la prima elaborazione.
        nameof(Api.Infrastructure.Entities.PdfDocumentEntity.IndexerVersion),
        nameof(Api.Infrastructure.Entities.PdfDocumentEntity.ImageRegionsSeededAt),
        nameof(Api.Infrastructure.Entities.PdfDocumentEntity.ImageRegionSeedAttempts),
        // Caricamento e coda.
        nameof(Api.Infrastructure.Entities.PdfDocumentEntity.ProcessingPriority),
        nameof(Api.Infrastructure.Entities.PdfDocumentEntity.BatchId),
        nameof(Api.Infrastructure.Entities.PdfDocumentEntity.Metadata),
    ];

    public PdfDocumentRepository(MeepleAiDbContext dbContext, IDomainEventCollector eventCollector)
        : base(dbContext, eventCollector)
    {
    }

    public async Task<PdfDocument?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await DbContext.PdfDocuments
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id, cancellationToken).ConfigureAwait(false);

        return entity != null ? MapToDomain(entity) : null;
    }

    public async Task<IReadOnlyList<PdfDocument>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var entities = await DbContext.PdfDocuments
            .AsNoTracking()
            .OrderByDescending(p => p.UploadedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return entities.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<PdfDocument>> FindByGameIdAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        // PDF -> SharedGame migration: pdf_documents.GameId removed.
        // Match either SharedGameId directly, or via PrivateGameId -> games.SharedGameId.
        var entities = await DbContext.PdfDocuments
            .AsNoTracking()
            .Where(p => p.SharedGameId == gameId)
            .OrderByDescending(p => p.UploadedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        if (entities.Count == 0)
        {
            var resolvedPrivateGameIds = await DbContext.SharedGames
                .AsNoTracking()
                .Where(g => g.Id == gameId)
                .Select(g => g.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            if (resolvedPrivateGameIds.Count > 0)
            {
                entities = await DbContext.PdfDocuments
                    .AsNoTracking()
                    .Where(p => p.PrivateGameId.HasValue && resolvedPrivateGameIds.Contains(p.PrivateGameId.Value))
                    .OrderByDescending(p => p.UploadedAt)
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return entities.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<PdfDocument>> FindByPrivateGameIdAsync(Guid privateGameId, CancellationToken cancellationToken = default)
    {
        var entities = await DbContext.PdfDocuments
            .AsNoTracking()
            .Where(p => p.PrivateGameId == privateGameId)
            .OrderByDescending(p => p.UploadedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return entities.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<PdfDocument>> FindByStateAsync(PdfProcessingState state, CancellationToken cancellationToken = default)
    {
        var stateString = state.ToString();
        var entities = await DbContext.PdfDocuments
            .AsNoTracking()
            .Where(p => p.ProcessingState == stateString)
            .OrderByDescending(p => p.UploadedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return entities.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlySet<Guid>> FindIdsWithSearchableIndexAsync(
        IEnumerable<Guid> pdfIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pdfIds);
        var idList = pdfIds.ToList();
        if (idList.Count == 0)
            return new HashSet<Guid>();

        var indexed = await KbIndex.IndexedPdfIds(DbContext)
            .Where(id => idList.Contains(id))
            .Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return indexed.ToHashSet();
    }

    public async Task<IReadOnlySet<Guid>> FindIdsWithIndexBeingWrittenAsync(
        IEnumerable<Guid> pdfIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pdfIds);
        var idList = pdfIds.ToList();
        if (idList.Count == 0)
            return new HashSet<Guid>();

        var beingWritten = await DbContext.VectorDocuments
            .AsNoTracking()
            .Where(v => idList.Contains(v.PdfDocumentId) && v.IndexingStatus == KbIndex.BeingWrittenStatus)
            .Select(v => v.PdfDocumentId)
            .Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return beingWritten.ToHashSet();
    }

    public async Task<IReadOnlyList<PdfDocument>> GetByIdsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
    {
        var idList = ids.ToList();
        if (idList.Count == 0)
            return Array.Empty<PdfDocument>();

        var entities = await DbContext.PdfDocuments
            .AsNoTracking()
            .Where(p => idList.Contains(p.Id))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return entities.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlySet<Guid>> FindIdsVisibleToAsync(
        IEnumerable<Guid> ids, PdfViewer viewer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(viewer);
        var idList = ids.Distinct().ToList();
        if (idList.Count == 0)
            return new HashSet<Guid>();

        var visible = await DbContext.PdfDocuments
            .AsNoTracking()
            .Where(p => idList.Contains(p.Id))
            .Where(PdfVisibility.VisibleTo(viewer))
            .Select(p => p.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return visible.ToHashSet();
    }

    public async Task<IReadOnlyList<PdfReadinessRow>> GetReadinessRowsAsync(
        Guid gameId, IReadOnlyCollection<Guid>? pdfIds, CancellationToken cancellationToken = default)
    {
        var pdfs = DbContext.PdfDocuments.AsNoTracking();
        if (pdfIds is null)
        {
            pdfs = pdfs.Where(p => p.SharedGameId == gameId || p.PrivateGameId == gameId);
        }
        else
        {
            var idList = pdfIds.Distinct().ToList();
            if (idList.Count == 0)
                return Array.Empty<PdfReadinessRow>();

            pdfs = pdfs.Where(p => idList.Contains(p.Id));
        }

        var indexed = KbIndex.IndexedPdfIds(DbContext);
        var rows = await pdfs
            .Select(p => new
            {
                p.Id,
                p.IsPublic,
                p.UploadedByUserId,
                p.ProcessingState,
                p.IsActiveForRag,
                HasSearchableIndex = indexed.Contains(p.Id),
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return rows
            .Select(r => new PdfReadinessRow(
                r.Id, r.IsPublic, r.UploadedByUserId, StateOf(r.ProcessingState), r.IsActiveForRag, r.HasSearchableIndex))
            .ToList();
    }

    public async Task<IReadOnlyList<PdfDocument>> FindByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var entities = await DbContext.PdfDocuments
            .AsNoTracking()
            .Where(p => p.UploadedByUserId == userId)
            .OrderByDescending(p => p.UploadedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return entities.Select(MapToDomain).ToList();
    }

    public async Task AddAsync(PdfDocument document, CancellationToken cancellationToken = default)
    {
        CollectDomainEvents(document);
        var entity = MapToPersistence(document);
        await DbContext.PdfDocuments.AddAsync(entity, cancellationToken).ConfigureAwait(false);
    }

    public Task UpdateAsync(PdfDocument document, CancellationToken cancellationToken = default)
    {
        // Letto prima di CollectDomainEvents, che svuota gli eventi dell'aggregato.
        var startsANewRun = document.DomainEvents
            .OfType<PdfStateChangedEvent>()
            .Any(e => e.NewState == PdfProcessingState.Pending);

        CollectDomainEvents(document);
        var entity = MapToPersistence(document);

        // Detach existing tracked entity to avoid conflicts (SPRINT-5 Issue #1142)
        var tracked = DbContext.ChangeTracker.Entries<Api.Infrastructure.Entities.PdfDocumentEntity>()
            .FirstOrDefault(e => e.Entity.Id == entity.Id);

        if (tracked != null)
            tracked.State = EntityState.Detached;

        var entry = DbContext.PdfDocuments.Update(entity);

        // #4347: Update() segna come modificate tutte le colonne, comprese quelle che il mapper lascia al
        // default. Quelle restano come sono nella riga. Nell'entità che resta nel contesto però valgono il
        // default: chi la rilegge tracciata nello stesso contesto le sovrascriva, non le usi.
        foreach (var column in ColumnsNotOwnedByTheAggregate)
        {
            entry.Property(column).IsModified = false;
        }

        // Il nuovo tentativo (Retry: Failed → Pending) apre un giro che la coda elabora senza scrivere
        // l'avanzamento. Quello Failed del giro precedente farebbe smettere il client di interrogare al primo
        // colpo: il giro nuovo parte senza avanzamento, come faceva prima l'azzeramento.
        if (startsANewRun)
        {
            entry.Property(e => e.ProcessingProgressJson).IsModified = true;
        }

        return Task.CompletedTask;
    }

    public Task DeleteAsync(PdfDocument document, CancellationToken cancellationToken = default)
    {
        var entity = MapToPersistence(document);
        DbContext.PdfDocuments.Remove(entity);
        return Task.CompletedTask;
    }

    public async Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await DbContext.PdfDocuments.AnyAsync(p => p.Id == id, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> HasOwnNonPublicPdfsAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default)
    {
        return await DbContext.PdfDocuments
            .AsNoTracking()
            .AnyAsync(
                p => (p.SharedGameId == gameId || p.PrivateGameId == gameId)
                     && p.UploadedByUserId == userId
                     && !p.IsPublic,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<PdfDocument?> FindByContentHashForCatalogGameAsync(
        string contentHash, Guid sharedGameId, Guid viewerUserId, CancellationToken cancellationToken = default)
    {
        var entity = await DbContext.PdfDocuments
            .AsNoTracking()
            .Where(p => p.ContentHash == contentHash && p.SharedGameId == sharedGameId)
            .Where(PdfVisibility.VisibleToUser(viewerUserId))
            .OrderByDescending(p => p.UploadedAt)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        return entity != null ? MapToDomain(entity) : null;
    }

    public async Task<PdfDocument?> FindByContentHashForPrivateGameAsync(
        string contentHash, Guid userId, Guid privateGameId, CancellationToken cancellationToken = default)
    {
        var entity = await DbContext.PdfDocuments
            .AsNoTracking()
            .Where(p => p.ContentHash == contentHash
                        && p.UploadedByUserId == userId
                        && p.PrivateGameId == privateGameId)
            .OrderByDescending(p => p.UploadedAt)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        return entity != null ? MapToDomain(entity) : null;
    }

    public async Task<bool> ExistsByContentHashAsync(string contentHash, Guid? gameId, Guid? privateGameId, CancellationToken cancellationToken = default)
    {
        return await DbContext.PdfDocuments.AnyAsync(p =>
            p.ContentHash == contentHash &&
            ((gameId.HasValue && p.SharedGameId == gameId) ||
             (privateGameId.HasValue && p.PrivateGameId == privateGameId)),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<PdfDocument?> FindByContentHashForUserAsync(string contentHash, Guid userId, CancellationToken cancellationToken = default)
    {
        var entity = await DbContext.PdfDocuments
            .AsNoTracking()
            .Where(p => p.ContentHash == contentHash && p.UploadedByUserId == userId)
            .OrderByDescending(p => p.UploadedAt)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        return entity != null ? MapToDomain(entity) : null;
    }

    /// <summary>
    /// The stored processing state as the aggregate reads it (<see cref="MapToDomain"/>): a value the domain does not
    /// know, or none, is <c>Pending</c>.
    /// </summary>
    private static PdfProcessingState StateOf(string? stored) =>
        !string.IsNullOrWhiteSpace(stored) && Enum.TryParse<PdfProcessingState>(stored, ignoreCase: true, out var parsed)
            ? parsed
            : PdfProcessingState.Pending;

    private static PdfDocument MapToDomain(Api.Infrastructure.Entities.PdfDocumentEntity entity)
    {
        var fileName = new FileName(entity.FileName);
        var fileSize = new FileSize(entity.FileSizeBytes);

        // Issue #2029: Convert string to LanguageCode Value Object
        var language = string.IsNullOrWhiteSpace(entity.Language)
            ? LanguageCode.English
            : new LanguageCode(entity.Language);

        // Issue #2051: Convert string to DocumentType Value Object
        var documentType = string.IsNullOrWhiteSpace(entity.DocumentType)
            ? DocumentType.Base
            : new DocumentType(entity.DocumentType);

        // Issue #2140: Use Reconstitute factory method instead of reflection
        // Issue #2732: Added SharedGameId, ContributorId, SourceDocumentId
        // Issue #3664: Added PrivateGameId
        // Issue #4216: Added retry tracking fields

        // Parse retry-specific enums (ignoreCase for .ToString() output compatibility)
        var errorCategory = string.IsNullOrWhiteSpace(entity.ErrorCategory)
            ? (ErrorCategory?)null
            : Enum.Parse<ErrorCategory>(entity.ErrorCategory, ignoreCase: true);

        var failedAtState = string.IsNullOrWhiteSpace(entity.FailedAtState)
            ? (PdfProcessingState?)null
            : Enum.Parse<PdfProcessingState>(entity.FailedAtState, ignoreCase: true);

        // Parse ProcessingState from the stored string (Issue #4215)
        var processingState = !string.IsNullOrWhiteSpace(entity.ProcessingState)
            && Enum.TryParse<PdfProcessingState>(entity.ProcessingState, ignoreCase: true, out var parsedState)
                ? parsedState
                : (PdfProcessingState?)null;

        return PdfDocument.Reconstitute(
            id: entity.Id,
            gameId: entity.PrivateGameId ?? entity.SharedGameId ?? Guid.Empty,
            fileName: fileName,
            filePath: entity.FilePath,
            fileSize: fileSize,
            uploadedByUserId: entity.UploadedByUserId,
            uploadedAt: entity.UploadedAt,
            processedAt: entity.ProcessedAt,
            pageCount: entity.PageCount,
            processingError: entity.ProcessingError,
            language: language,
            collectionId: entity.CollectionId,
            documentType: documentType,
            sortOrder: entity.SortOrder,
            isPublic: entity.IsPublic,
            sharedGameId: entity.SharedGameId,
            contributorId: entity.ContributorId,
            sourceDocumentId: entity.SourceDocumentId,
            privateGameId: entity.PrivateGameId,
            processingState: processingState, // Fix: pass stored enum state to avoid fallback to legacy string
            retryCount: entity.RetryCount,
            errorCategory: errorCategory,
            failedAtState: failedAtState,
            uploadingStartedAt: entity.UploadingStartedAt, // Issue #4219
            extractingStartedAt: entity.ExtractingStartedAt, // Issue #4219
            chunkingStartedAt: entity.ChunkingStartedAt, // Issue #4219
            embeddingStartedAt: entity.EmbeddingStartedAt, // Issue #4219
            indexingStartedAt: entity.IndexingStartedAt, // Issue #4219
            contentHash: entity.ContentHash,
            documentCategory: !string.IsNullOrWhiteSpace(entity.DocumentCategory)
                && Enum.TryParse<DocumentCategory>(entity.DocumentCategory, ignoreCase: true, out var parsedCategory)
                    ? parsedCategory
                    : DocumentCategory.Rulebook, // Issue #5443
            baseDocumentId: entity.BaseDocumentId, // Issue #5444
            copyrightDisclaimerAcceptedAt: entity.CopyrightDisclaimerAcceptedAt, // Issue #5446
            copyrightDisclaimerAcceptedBy: entity.CopyrightDisclaimerAcceptedBy, // Issue #5446
            isActiveForRag: entity.IsActiveForRag, // Issue #5446
            versionLabel: entity.VersionLabel, // Issue #5447
            languageConfidence: entity.LanguageConfidence, // E5-1
            languageOverride: entity.LanguageOverride, // E5-1
            title: entity.Title, // Issue #1687
            tags: entity.Tags, // Issue #1687
            updatedAt: entity.UpdatedAt, // Issue #1687
            updatedBy: entity.UpdatedBy, // Issue #1687
                                         // Issue #3401: cover state round-trip — without these the read path defaults
                                         // cover fields (null / Pending) and UpdateAsync then zeroes the DB row.
            coverR2Key: entity.CoverR2Key,
            coverGenerationStatus: entity.CoverGenerationStatus,
            coverPageIndex: entity.CoverPageIndex,
            coverGenerationError: entity.CoverGenerationError,
            coverGenerationAttempts: entity.CoverGenerationAttempts,
            // #3694: il token di concorrenza deve attraversare l'aggregato per la stessa ragione
            // strutturale delle colonne cover qui sopra — l'UpdateAsync è su grafo detached, e ciò
            // che non viene riletto qui va perduto o azzerato al primo salvataggio. Per il token
            // l'effetto è peggiore: resterebbe 0, e `WHERE xmin = 0` non corrisponde mai a una
            // riga reale, quindi OGNI update fallirebbe con DbUpdateConcurrencyException.
            xminVersion: entity.Xmin,
            // #4347: il cast conserva anche un valore fuori dall'enum, così la riscrittura non lo cambia.
            licenseType: (LicenseType)entity.LicenseType
        );
    }

    private static Api.Infrastructure.Entities.PdfDocumentEntity MapToPersistence(PdfDocument domain)
    {
        return new Api.Infrastructure.Entities.PdfDocumentEntity
        {
            Id = domain.Id,
            FileName = domain.FileName.Value,
            FilePath = domain.FilePath,
            FileSizeBytes = domain.FileSize.Bytes,
            ContentType = domain.ContentType,
            UploadedByUserId = domain.UploadedByUserId,
            UploadedAt = domain.UploadedAt,
            ProcessingState = domain.ProcessingState.ToString(), // Issue #4215
            ProcessedAt = domain.ProcessedAt,
            PageCount = domain.PageCount,
            ProcessingError = domain.ProcessingError,
            Language = domain.Language.Value, // Issue #2029: Extract string from Value Object
            CollectionId = domain.CollectionId, // Issue #2051
            DocumentType = domain.DocumentType.Value, // Issue #2051: Extract string from Value Object
            SortOrder = domain.SortOrder, // Issue #2051
            IsPublic = domain.IsPublic,
            SharedGameId = domain.SharedGameId, // Issue #2732
            ContributorId = domain.ContributorId, // Issue #2732
            SourceDocumentId = domain.SourceDocumentId, // Issue #2732
            PrivateGameId = domain.PrivateGameId, // Issue #3664
            RetryCount = domain.RetryCount, // Issue #4216
            ErrorCategory = domain.ErrorCategory?.ToString(), // Issue #4216
            FailedAtState = domain.FailedAtState?.ToString(), // Issue #4216
            UploadingStartedAt = domain.UploadingStartedAt, // Issue #4219
            ExtractingStartedAt = domain.ExtractingStartedAt, // Issue #4219
            ChunkingStartedAt = domain.ChunkingStartedAt, // Issue #4219
            EmbeddingStartedAt = domain.EmbeddingStartedAt, // Issue #4219
            IndexingStartedAt = domain.IndexingStartedAt, // Issue #4219
            ContentHash = domain.ContentHash,
            DocumentCategory = domain.DocumentCategory.ToString(), // Issue #5443
            BaseDocumentId = domain.BaseDocumentId, // Issue #5444
            CopyrightDisclaimerAcceptedAt = domain.CopyrightDisclaimerAcceptedAt, // Issue #5446
            CopyrightDisclaimerAcceptedBy = domain.CopyrightDisclaimerAcceptedBy, // Issue #5446
            IsActiveForRag = domain.IsActiveForRag, // Issue #5446
            VersionLabel = domain.VersionLabel, // Issue #5447
            LanguageConfidence = domain.LanguageConfidence, // E5-1
            LanguageOverride = domain.LanguageOverride, // E5-1
            Title = domain.Title, // Issue #1687
            Tags = domain.Tags.ToList(), // Issue #1687
            UpdatedAt = domain.UpdatedAt, // Issue #1687
            UpdatedBy = domain.UpdatedBy, // Issue #1687
            // Issue #3401: cover state round-trip. UpdateAsync rebuilds the entity and
            // calls DbSet.Update (all columns modified), so omitting these silently
            // zeroed the persisted cover key/status/attempts (broke MaterializePdfCover).
            CoverR2Key = domain.CoverR2Key,
            CoverGenerationStatus = domain.CoverGenerationStatus.ToString(),
            CoverPageIndex = domain.CoverPageIndex,
            CoverGenerationError = domain.CoverGenerationError,
            CoverGenerationAttempts = domain.CoverGenerationAttempts,
            // #3694 — token di concorrenza (ADR-060). UpdateAsync riattacca questa entità con
            // DbSet.Update() su un grafo detached: EF non ha un original value da cui partire e
            // usa quello che trova qui. Omettendolo resterebbe 0, e ogni UPDATE emetterebbe
            // `WHERE xmin = 0` colpendo 0 righe — cioè un DbUpdateConcurrencyException su ogni
            // scrittura, anche senza concorrenza. Con il valore letto in MapToDomain il confronto
            // è quello giusto: passa se la riga non è cambiata, fallisce con 409 se lo è.
            Xmin = domain.XminVersion,
            LicenseType = (int)domain.LicenseType // #4347
        };
    }
}
