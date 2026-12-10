using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.SharedKernel.Domain.ValueObjects;

namespace Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// The documents of a game for the paths that answer a question, whether the game is in the shared
/// catalogue or private.
/// </summary>
/// <remarks>
/// <para>
/// Issue #4244. The "by game" methods of the two repositories know shared games only: the
/// documents of a private game sit under <c>PrivateGameId</c>. A game is one or the other, hence a
/// second lookup only when the first finds nothing.
/// </para>
/// <para>
/// <b>Only for callers that have already passed the RAG access check for this game.</b> The lookup
/// is not folded into the repository methods on purpose: those also serve routes that check no
/// ownership (<c>GET /games/{id}/pdfs</c>, <c>GET /games/{id}/knowledge-base</c>), and widening
/// them would tell anyone who knows the id which documents a private game has.
/// </para>
/// <para>
/// Extension methods, not interface members: they go through the repository methods, so the test
/// doubles that configure those keep driving the lookup.
/// </para>
/// </remarks>
internal static class GameDocuments
{
    /// <summary>The PDFs of the game, shared or private.</summary>
    public static async Task<IReadOnlyList<PdfDocument>> FindPdfsOfGameAfterAccessCheckAsync(
        this IPdfDocumentRepository pdfDocuments,
        Guid gameId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pdfDocuments);

        var ofSharedGame = await pdfDocuments.FindByGameIdAsync(gameId, cancellationToken).ConfigureAwait(false);
        if (ofSharedGame is { Count: > 0 })
        {
            return ofSharedGame;
        }

        return await pdfDocuments.FindByPrivateGameIdAsync(gameId, cancellationToken).ConfigureAwait(false) ?? [];
    }

    /// <summary>
    /// #5288: the readiness of <paramref name="documents"/> for <paramref name="viewer"/>, knowing which of them the
    /// search can already read. A PDF with a searchable index does not block a question, nor make the game look failed:
    /// a queued reindex no longer stops the answers while the index they read is there.
    /// </summary>
    public static async Task<DocumentReadiness> ReadinessOfAsync(
        this IPdfDocumentRepository pdfDocuments,
        IReadOnlyCollection<PdfDocument>? documents,
        PdfViewer viewer,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pdfDocuments);

        if (documents is null or { Count: 0 })
        {
            return DocumentReadiness.Of(documents, viewer);
        }

        var indexed = await pdfDocuments
            .FindIdsWithSearchableIndexAsync(documents.Select(d => d.Id), cancellationToken)
            .ConfigureAwait(false);
        return DocumentReadiness.Of(documents, viewer, indexed);
    }

    /// <summary>The vector documents of the game, shared or private.</summary>
    public static async Task<IReadOnlyList<VectorDocument>> FindVectorDocumentsOfGameAfterAccessCheckAsync(
        this IVectorDocumentRepository vectorDocuments,
        Guid gameId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(vectorDocuments);

        var ofSharedGame = await vectorDocuments.GetByGameIdAsync(gameId, cancellationToken).ConfigureAwait(false);
        if (ofSharedGame is { Count: > 0 })
        {
            return ofSharedGame;
        }

        return await vectorDocuments.GetByPrivateGameIdAsync(gameId, cancellationToken).ConfigureAwait(false) ?? [];
    }
}
