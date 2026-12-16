using Api.BoundedContexts.EntityRelationships.Domain.Enums;
using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.Infrastructure;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Returns the games of the user's library that have at least one KB-linked PDF via EntityLink (Game→KbCard), with the
/// status of each rulebook: the chat's game picker.
/// Joins: UserLibraryEntries → EntityLinks → PdfDocuments → Games.
/// Does NOT use PdfDocument.GameId — uses EntityLink.TargetEntityId = PdfDocument.Id.
/// </summary>
/// <remarks>
/// #5288: a rulebook is "ready" when its index is searchable (<see cref="KbIndex"/>), not when the PDF's processing state
/// is <c>Ready</c>, and only the PDFs the user may read (#5281) and active for RAG (#5289) are listed. See
/// <see cref="KbStatusOf"/>.
/// </remarks>
internal sealed class GetGamesWithKbQueryHandler
    : IQueryHandler<GetGamesWithKbQuery, IReadOnlyList<GameWithKbDto>>
{
    private readonly MeepleAiDbContext _db;

    public GetGamesWithKbQueryHandler(MeepleAiDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<IReadOnlyList<GameWithKbDto>> Handle(
        GetGamesWithKbQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // The PDFs a user can use are those of the games they can chat with (CanAccessRagAsync, 2026-10-26): an admin,
        // a game whose RAG is public, or a game whose ownership the user declared. This list is the chat selection
        // screen, so it follows the same rule: all the PDFs of the game, or none. Same role test as the library.
        var role = await _db.Users
            .AsNoTracking()
            .Where(u => u.Id == query.UserId)
            .Select(u => u.Role)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        var isAdmin = string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase)
                      || string.Equals(role, "superadmin", StringComparison.OrdinalIgnoreCase);

        // #5281: and, within those games, the PDFs the chat answers this user from (ADR-101): the public ones and their
        // own — the rule of the answers, with no admin override, since this is the selection screen of the chat, not a
        // moderation view. The links are anybody's (#4641), so another user's private upload reached this list through
        // that user's own link, with its name and its id. An admin keeps every game (the gate above), not every PDF.
        // #5288: and active for RAG (#5289). A PDF taken out of the search keeps its vectors and the answers do not read
        // it, so the picker does not offer it, not even as "processing" — the rule of GetKbReadinessQueryHandler.
        var visiblePdfs = _db.PdfDocuments
            .Where(PdfVisibility.VisibleTo(PdfViewer.Of(query.UserId)))
            .Where(p => p.IsActiveForRag);

        // #5288: which PDFs the search can read — a completed vector_document with at least one chunk. A subquery EF
        // inlines into the projection, so it is evaluated per PDF on the database.
        var indexedPdfIds = KbIndex.IndexedPdfIds(_db);

        // Cross-context read via direct EF joins through EntityLink.
        // UserLibraryEntries (user's games) → EntityLink (Game→KbCard) → PdfDocument
        // Note: Uses SharedGameId (mapped column) not GameId (ignored CLR-only wrapper).
        var rows = await (
            from lib in _db.UserLibraryEntries
            where lib.UserId == query.UserId && lib.SharedGameId != null
            join link in _db.EntityLinks
                on new { Type = MeepleEntityType.Game, Id = (Guid)lib.SharedGameId! }
                equals new { Type = link.SourceEntityType, Id = link.SourceEntityId }
            where link.TargetEntityType == MeepleEntityType.KbCard
                && !link.IsDeleted
            join pdf in visiblePdfs
                on link.TargetEntityId equals pdf.Id
            join game in _db.SharedGames
                on lib.SharedGameId equals game.Id
            where isAdmin || game.IsRagPublic || lib.OwnershipDeclaredAt != null
            select new
            {
                game.Id,
                game.Title,
                game.ImageUrl,
                PdfDocumentId = pdf.Id,
                pdf.FileName,
                pdf.ProcessingState,
                IsIndexed = indexedPdfIds.Contains(pdf.Id),
                // One vector_document per PDF (pdf_document_id is unique).
                IndexDate = _db.VectorDocuments
                    .Where(v => v.PdfDocumentId == pdf.Id)
                    .Select(v => v.IndexedAt)
                    .FirstOrDefault(),
                IndexStatus = _db.VectorDocuments
                    .Where(v => v.PdfDocumentId == pdf.Id)
                    .Select(v => v.IndexingStatus)
                    .FirstOrDefault()
            }
        ).AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);

        // Group by game, map to DTOs
        var result = rows
            .GroupBy(x => new { x.Id, x.Title, x.ImageUrl })
            .Select(g =>
            {
                // #4641: a PDF that two users uploaded is one file with a link for each of them, both from this game.
                // The join gives one row per link; the rulebook is the file.
                // #5288: IndexedAt is when the index the answers read was made: the index's date, which a queued reindex
                // (ProcessedAt cleared) or a failed one (ProcessedAt stamped with the failure) leaves alone. A PDF with no
                // searchable index has no date to show.
                var rulebooks = g.DistinctBy(r => r.PdfDocumentId).Select(r => new RulebookDto(
                    r.PdfDocumentId,
                    r.FileName,
                    KbStatusOf(r.IsIndexed, r.ProcessingState, r.IndexStatus),
                    r.IsIndexed ? r.IndexDate : null
                )).ToList();

                // overallKbStatus: "ready" if any ready, else "processing" if any in-progress, else "failed"
                var overallStatus = rulebooks.Any(r => string.Equals(r.KbStatus, "ready", StringComparison.Ordinal)) ? "ready"
                    : rulebooks.Any(r => r.KbStatus is "pending" or "processing") ? "processing"
                    : "failed";

                return new GameWithKbDto(
                    g.Key.Id,
                    g.Key.Title,
                    g.Key.ImageUrl,
                    overallStatus,
                    rulebooks);
            })
            .ToList();

        return result;
    }

    /// <summary>
    /// The client-facing KB status of a rulebook. #5288: "ready" is a searchable index, whatever the PDF's state: a queued
    /// reindex puts an indexed PDF back to <c>Pending</c>, and a failed one leaves it <c>Failed</c>, both with the old
    /// index still answering. Without one, the status describes the processing. A <c>Ready</c> PDF is "processing" only
    /// while its index is being written (<c>processing</c>). With no index (the demo seed, a
    /// share-request copy made before #5279), an empty one, a failed one or a <c>pending</c> one, nothing is under way
    /// and the answers have nothing to read: "failed", as the chat's documents (GetGameDocumentsHandler) say of an
    /// empty index, not a "processing" that never ends (review of #5288). No current writer leaves an index
    /// <c>pending</c>: an old ReEmbed import did, and nothing picks those rows up (#4725). The session gate's
    /// descriptive <c>State</c> still calls such a PDF <c>VectorPending</c>; its <c>IsReady</c> is false, as this is
    /// not "ready". Before, the state alone decided, so a Ready PDF with nothing to search was offered as ready.
    /// </summary>
    /// <param name="isIndexed">Whether the PDF's index is searchable (<see cref="KbIndex"/>).</param>
    /// <param name="processingState">PdfDocumentEntity.ProcessingState, stored as a string; read locally to avoid a
    /// cross-BC dependency on DocumentProcessing DTOs.</param>
    /// <param name="indexStatus">The <c>IndexingStatus</c> of the PDF's vector_document; null when it has none.</param>
    internal static string KbStatusOf(bool isIndexed, string? processingState, string? indexStatus) => isIndexed
        ? "ready"
        : processingState switch
        {
            "Pending" or "Uploading" => "pending",
            "Extracting" or "Chunking" or "Embedding" or "Indexing" => "processing",
            "Ready" => IndexIsBeingWritten(indexStatus) ? "processing" : "failed",
            "Failed" => "failed",
            _ => "unknown"
        };

    private static bool IndexIsBeingWritten(string? indexStatus) =>
        string.Equals(indexStatus, "processing", StringComparison.OrdinalIgnoreCase);
}
