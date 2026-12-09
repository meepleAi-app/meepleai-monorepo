using Api.BoundedContexts.EntityRelationships.Domain.Enums;
using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.Infrastructure;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Returns all games that have at least one KB-linked PDF via EntityLink (Game→KbCard).
/// Joins: UserLibraryEntries → EntityLinks → PdfDocuments → Games.
/// Does NOT use PdfDocument.GameId — uses EntityLink.TargetEntityId = PdfDocument.Id.
/// </summary>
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
        var visiblePdfs = _db.PdfDocuments.Where(PdfVisibility.VisibleTo(PdfViewer.Of(query.UserId)));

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
                pdf.ProcessedAt
            }
        ).AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);

        // Group by game, map to DTOs
        var result = rows
            .GroupBy(x => new { x.Id, x.Title, x.ImageUrl })
            .Select(g =>
            {
                // #4641: a PDF that two users uploaded is one file with a link for each of them, both from this game.
                // The join gives one row per link; the rulebook is the file.
                var rulebooks = g.DistinctBy(r => r.PdfDocumentId).Select(r => new RulebookDto(
                    r.PdfDocumentId,
                    r.FileName,
                    MapKbStatus(r.ProcessingState),
                    string.Equals(r.ProcessingState, "Ready", StringComparison.Ordinal) ? r.ProcessedAt : null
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
    /// Maps PdfDocumentEntity.ProcessingState (stored as string) to client-facing KB status.
    /// Local to this handler to avoid cross-BC dependency on DocumentProcessing DTOs.
    /// </summary>
    private static string MapKbStatus(string? processingState) => processingState switch
    {
        "Pending" or "Uploading" => "pending",
        "Extracting" or "Chunking" or "Embedding" or "Indexing" => "processing",
        "Ready" => "ready",
        "Failed" => "failed",
        _ => "unknown"
    };
}
