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
/// <para>
/// #5398: the PDFs of a game for the readiness come from one query on both ids
/// (<see cref="IPdfDocumentRepository.GetReadinessRowsAsync"/>), which serves only this path.
/// </para>
/// </remarks>
internal static class GameDocuments
{
    /// <summary>
    /// Whether a question on <paramref name="gameId"/> can be answered from its PDFs, for <paramref name="viewer"/>: the
    /// PDFs of the game, shared or private, or those <paramref name="pdfIds"/> names when the question names some (an
    /// empty list names none).
    /// </summary>
    /// <remarks>
    /// <para>
    /// #5288: a PDF with a searchable index does not block a question, nor make the game look failed: a queued reindex
    /// no longer stops the answers while the index they read is there.
    /// </para>
    /// <para>
    /// #5398: one query, and only the columns the rule reads (<see cref="IPdfDocumentRepository.GetReadinessRowsAsync"/>).
    /// Before, the whole rows of the game's PDFs, extracted text included, in up to three lookups for a private game, and
    /// the index in a fourth, before every answer.
    /// </para>
    /// </remarks>
    public static async Task<DocumentReadiness> ReadinessOfGameAsync(
        this IPdfDocumentRepository pdfDocuments,
        Guid gameId,
        IReadOnlyCollection<Guid>? pdfIds,
        PdfViewer viewer,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pdfDocuments);

        var rows = await pdfDocuments.GetReadinessRowsAsync(gameId, pdfIds, cancellationToken).ConfigureAwait(false);
        return DocumentReadiness.OfFacts(
            rows?
                .Select(r => new PdfReadinessFacts(r.IsPublic, r.UploadedByUserId, r.State, r.IsActiveForRag, r.HasSearchableIndex))
                .ToList(),
            viewer);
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
