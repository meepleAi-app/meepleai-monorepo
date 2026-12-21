using Api.BoundedContexts.DocumentProcessing.Application.Services;
using Api.BoundedContexts.DocumentProcessing.Domain.Events;
using Api.BoundedContexts.DocumentProcessing.Infrastructure.External;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.Middleware.Exceptions;
using Api.Observability;
using Api.Services;
using Api.Services.Pdf;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Application.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.DocumentProcessing.Application.Commands;

/// <summary>
/// La cancellazione canonica di un documento della KB, fuori dal comando che la espone (#5369). La usano
/// <see cref="DeleteKbDocumentCommandHandler"/> e <see cref="DeleteDepartingUserPdfsCommandHandler"/>: il secondo gira
/// anche dentro la transazione di <c>DeleteUserCommand</c>, che è [AtomicAudit], e lì inviare
/// <see cref="DeleteKbDocumentCommand"/>, [AtomicAudit] a sua volta, aprirebbe una seconda transazione sulla stessa
/// connessione.
///
/// Deletion order:
///   1. Guard: load PdfDocument — 404 if absent.
///   2. Agent cascade: detach the document from every consuming AgentDefinition.KbCardIds.
///   3. pgvector embeddings: delete raw embeddings by VectorDocumentId.
///   4. EF delete: remove PdfDocument; cascade removes TextChunks + VectorDocument.
///   5. Cover and blob: evicted and deleted after the commit (best-effort, #5093).
///   6. Cache: invalidate AI response cache (best-effort).
///   7. Cache: invalidate what the hybrid cache still holds of the document — the uploader's
///      «my documents» list, the document, its chunks (best-effort).
/// </summary>
internal sealed class KbDocumentDeletion
{
    private readonly MeepleAiDbContext _db;
    private readonly IAgentDefinitionRepository _agents;
    private readonly IVectorStoreAdapter _vectorStore;
    private readonly IAiResponseCacheService _cacheService;
    private readonly Api.BoundedContexts.KnowledgeBase.Application.Services.ISemanticResponseCache _semanticCache;
    private readonly IHybridCacheService _hybridCache;
    private readonly IAfterCommitWork _afterCommit;
    private readonly ILogger _logger;
    private readonly string _operation;

    // operation: il nome che le metriche dei conflitti di concorrenza registrano.
    public KbDocumentDeletion(
        MeepleAiDbContext db,
        IAgentDefinitionRepository agents,
        IVectorStoreAdapter vectorStore,
        IAiResponseCacheService cacheService,
        Api.BoundedContexts.KnowledgeBase.Application.Services.ISemanticResponseCache semanticCache,
        IHybridCacheService hybridCache,
        IAfterCommitWork afterCommit,
        ILogger logger,
        string operation)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _agents = agents ?? throw new ArgumentNullException(nameof(agents));
        _vectorStore = vectorStore ?? throw new ArgumentNullException(nameof(vectorStore));
        _cacheService = cacheService ?? throw new ArgumentNullException(nameof(cacheService));
        _semanticCache = semanticCache ?? throw new ArgumentNullException(nameof(semanticCache));
        _hybridCache = hybridCache ?? throw new ArgumentNullException(nameof(hybridCache));
        _afterCommit = afterCommit ?? throw new ArgumentNullException(nameof(afterCommit));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _operation = operation;
    }

    /// <summary>Cancella il documento <paramref name="id"/>; <see cref="NotFoundException"/> se non c'è.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {

        // 1. Guard
        // Issue #3866: `.AsTracking()` is REQUIRED — the DbContext default is NoTracking (PERF-06),
        // so `_db.PdfDocuments.Remove(doc)` further down had to ATTACH the instance this read
        // returned. Reached in a loop over several documents in one scope (OrphanPdfCleanupSeeder)
        // that either collided on identity or left the row in place: the orphan cleanup reported
        // success and the PDF was still there.
        var doc = await _db.PdfDocuments
            .AsTracking()
            .FirstOrDefaultAsync(p => p.Id == id, cancellationToken).ConfigureAwait(false);

        if (doc == null)
            throw new NotFoundException("KbDocument", id.ToString());

        // 2. Agent cascade — detach this document from every consuming agent's KbCardIds
        var consumingAgents = await _agents
            .GetByConsumedDocumentAsync(id, cancellationToken).ConfigureAwait(false);

        foreach (var agent in consumingAgents)
        {
            agent.UpdateKbCardIds(agent.KbCardIds.Where(kbId => kbId != id));
            await _agents.UpdateAsync(agent, cancellationToken).ConfigureAwait(false);
        }
        // No intermediate SaveChanges: the agent detach stays tracked and is flushed together
        // with the document removal in the single SaveChangesAsync below, so detach + delete
        // commit atomically in one transaction (also wrapped by [AtomicAudit] when the caller is).

        // 3. pgvector embeddings — delete raw embeddings (pgvector_embeddings table)
        //    before removing the VectorDocument (to which they link).
        var vectorDocId = await _db.VectorDocuments
            .Where(v => v.PdfDocumentId == id)
            .Select(v => (Guid?)v.Id)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        if (vectorDocId.HasValue)
        {
            await _vectorStore.DeleteByVectorDocumentIdAsync(vectorDocId.Value, cancellationToken)
                .ConfigureAwait(false);
            _logger.LogInformation(
                "Deleted pgvector embeddings for VectorDocumentId={VectorDocId}", vectorDocId.Value);
        }

        // 4. EF delete — cascade removes TextChunks + VectorDocument
        var storageGameId = (doc.PrivateGameId ?? doc.SharedGameId)?.ToString() ?? string.Empty;
        var coverR2Key = doc.CoverR2Key;
        var storedFilePath = doc.FilePath;
        var uploadedByUserId = doc.UploadedByUserId;

        _db.PdfDocuments.Remove(doc);
        try
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            MeepleAiMetrics.RecordPdfConcurrencyConflict(
                _operation,
                MeepleAiMetrics.PdfConcurrencyCategories.A);
            _logger.LogWarning(ex,
                "Concurrency conflict on PdfDocument {PdfId} in {Handler} (Category A)",
                id, _operation);
            throw new ConflictException(
                $"Document {id} was modified by another concurrent operation; please retry.");
        }
        _logger.LogInformation(
            "Deleted KB document {DocId} (detached from {AgentCount} consuming agents)",
            id, consumingAgents.Count);

        // 5. Cover and file, which no rollback brings back. DeleteKbDocumentCommand is [AtomicAudit]: the behavior commits
        // only after the audit row, so these wait for that commit (#5093). With no transaction open they run now. A failed audit write or commit keeps the row,
        // the cover and the file together; before, it brought the row back without the other two.
        // The services come from the work's own scope: after the commit, this scope still holds the closed
        // transaction, and publishing the event writes its audit row (DomainEventAuditHandler).
        await _afterCommit.RunAfterCommitAsync(async (services, ct) =>
        {
            // Issue #1831 AC: PdfDeletedEventHandler evicts the L4 cover thumb/preview from R2. Published, not
            // collected: a stale event left in the collector after the ConflictException path would be drained by a
            // later SaveChangesAsync in the same scope, for a PDF that was never deleted.
            var mediator = services.GetService<IMediator>();
            if (mediator is not null && !string.IsNullOrWhiteSpace(coverR2Key))
            {
                await mediator.Publish(new PdfDeletedDomainEvent(id, coverR2Key), ct).ConfigureAwait(false);
            }

            await DeletePhysicalFileAsync(
                services.GetRequiredService<IBlobStorageService>(), id, storedFilePath, ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

        // 6. Cache — best-effort AI response cache invalidation
        await InvalidateCacheSafelyAsync(storageGameId, "KB doc deletion", cancellationToken).ConfigureAwait(false);

        // 7. Cache — l'elenco di chi l'aveva caricato, il documento, i suoi passaggi.
        // ⚠️ DeleteKbDocumentCommand è [AtomicAudit]: qui siamo ancora dentro la transazione, e il commit
        // arriva dopo. Una lettura che cade fra questa riga e il commit rimette in cache il
        // documento. Chi invia il comando e ha un punto dopo il commit può ripetere
        // l'invalidazione lì: la pulizia di un gioco privato lo fa.
        await DeletedKbDocumentCaches
            .InvalidateSafelyAsync(_hybridCache, _logger, uploadedByUserId, id, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes the physical PDF file from blob storage (best-effort; failures are logged, not re-thrown).
    /// Copied from <see cref="DeletePdfCommandHandler"/> per ADR pattern.
    /// </summary>
    private async Task DeletePhysicalFileAsync(
        IBlobStorageService blobStorage, Guid pdfId, string? filePath, CancellationToken cancellationToken)
    {
        try
        {
            // #5091: the key from the stored path, as in DeletePdfCommandHandler.
            var (fileId, resourceKey) = PdfStorageKey.Locate(pdfId, filePath);
            await blobStorage.DeleteAsync(fileId, BlobCategory.Pdf, resourceKey, cancellationToken)
                .ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Do not catch general exception types
#pragma warning disable S125    // Sections of code should not be commented out
        // ADAPTER PATTERN: Physical file deletion is best-effort cleanup;
        // failures must not block document metadata deletion (file may already be gone).
#pragma warning restore S125
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogWarning(ex, "Error deleting physical file for KB document {PdfId}", pdfId);
        }
    }

    /// <summary>
    /// Invalidates the AI response cache for the game (best-effort; failures are logged, not re-thrown).
    /// Copied from <see cref="DeletePdfCommandHandler"/> per ADR pattern.
    /// </summary>
    private async Task InvalidateCacheSafelyAsync(string gameId, string operation, CancellationToken cancellationToken)
    {
        try
        {
            await _cacheService.InvalidateGameAsync(gameId, cancellationToken).ConfigureAwait(false);
            // #3982 — anche la cache SEMANTICA, non solo quella delle risposte AI.
            //
            // Finora la cancellazione invalidava `IAiResponseCacheService` e lasciava intatta
            // `ISemanticResponseCache`: le risposte costruite sul manuale cancellato continuavano a
            // essere servite per le 24h del suo TTL, citazioni comprese. Il caso che lo rende netto e'
            // la rimozione per copyright o su richiesta — la cancellazione viene dichiarata compiuta
            // mentre il contenuto e' ancora rispondibile.
            //
            // L'iniezione attraversa il confine verso KnowledgeBase, e segue un precedente dello stesso
            // bounded context: `IndexPdfCommandHandler` (DocumentProcessing) inietta
            // `ISemanticResponseCache` dal 2026-09. Non e' un pattern nuovo introdotto qui.
            //
            // `Guid.TryParse` e non `Parse`: l'interfaccia AI lavora su `string`, quella semantica su
            // `Guid`, e un id non parsabile non deve fare esplodere una cancellazione gia' avvenuta.
            if (Guid.TryParse(gameId, out var semanticGameId))
            {
                try
                {
                    await _semanticCache.InvalidateGameAsync(semanticGameId, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
#pragma warning disable CA1031 // Do not catch general exception types — best-effort, come sopra
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    _logger.LogWarning(ex,
                        "Invalid operation invalidating the semantic cache for game {GameId} after {Operation} — stale answers may be served until the TTL expires",
                        gameId, operation);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex,
                "Invalid operation invalidating AI cache for game {GameId} after {Operation}", gameId, operation);
        }
#pragma warning disable CA1031 // Do not catch general exception types
#pragma warning disable S125    // Sections of code should not be commented out
        // CLEANUP PATTERN: Cache invalidation is best-effort optimization;
        // failures must not interrupt document deletion workflow.
#pragma warning restore S125
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogWarning(ex,
                "Unexpected error invalidating AI cache for game {GameId} after {Operation}", gameId, operation);
        }
    }
}
