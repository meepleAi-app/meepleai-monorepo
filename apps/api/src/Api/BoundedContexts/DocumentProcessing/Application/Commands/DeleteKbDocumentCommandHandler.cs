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
/// Handles <see cref="DeleteKbDocumentCommand"/>. The deletion itself is <see cref="KbDocumentDeletion"/> (#5369).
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
///
/// Issue #1653: F3-FU-4 — Admin delete KB document action.
/// </summary>
internal sealed class DeleteKbDocumentCommandHandler : ICommandHandler<DeleteKbDocumentCommand>
{
    private readonly KbDocumentDeletion _deletion;

    public DeleteKbDocumentCommandHandler(
        MeepleAiDbContext db,
        IAgentDefinitionRepository agents,
        IVectorStoreAdapter vectorStore,
        IAiResponseCacheService cacheService,
        Api.BoundedContexts.KnowledgeBase.Application.Services.ISemanticResponseCache semanticCache,
        IHybridCacheService hybridCache,
        IAfterCommitWork afterCommit,
        ILogger<DeleteKbDocumentCommandHandler> logger)
    {
        _deletion = new KbDocumentDeletion(
            db, agents, vectorStore, cacheService, semanticCache, hybridCache, afterCommit, logger,
            nameof(DeleteKbDocumentCommandHandler));
    }

    public async Task Handle(DeleteKbDocumentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await _deletion.DeleteAsync(command.Id, cancellationToken).ConfigureAwait(false);
    }
}
