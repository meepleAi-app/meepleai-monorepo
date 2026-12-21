using Api.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Infrastructure.Persistence;

/// <summary>
/// #5332: who may rebuild a game's KB (<c>POST /games/{gameId}/kb/reindex</c>), and which PDFs that rebuild touches. A
/// reindex re-chunks and re-embeds every PDF it takes, and while it runs each index leaves the KB of everyone who reads
/// it. It used to be guarded by the READ gate of the RAG (B6, #3309), which lets in everyone on a game with public RAG and
/// anyone who declares they own the game, which anyone does by themselves.
/// </summary>
/// <remarks>
/// <para>
/// A private game's KB is its owner's, as every other change to a private game: nobody else, an admin neither. A catalog
/// game's KB is the staff's, an editor or above (<see cref="PdfVisibility.IsStaff"/>): the same as
/// <c>POST /ingest/pdf/{id}/index</c>, which runs the same command on one PDF.
/// </para>
/// <para>
/// The command checks <see cref="MayReindexAsync"/>, the KB status answers it to the hub (<c>CanReindex</c>), and the
/// worker rebuilds <see cref="Pdfs"/>: one rule, so the button, the gate and the work cannot drift.
/// </para>
/// </remarks>
internal static class KbReindexScope
{
    /// <summary>
    /// Whether <paramref name="userId"/>, acting as <paramref name="role"/>, may rebuild the KB of
    /// <paramref name="gameId"/>: its owner for a private game, the staff for a catalog game. A game that does not exist,
    /// or was deleted, gives no one the right.
    /// </summary>
    public static async Task<bool> MayReindexAsync(
        MeepleAiDbContext db, Guid gameId, Guid userId, string? role, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);

        // The query filter of private games leaves out the deleted ones.
        var privateGameOwner = await db.PrivateGames
            .AsNoTracking()
            .Where(pg => pg.Id == gameId)
            .Select(pg => (Guid?)pg.OwnerId)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (privateGameOwner is { } owner)
            return owner == userId;

        return PdfVisibility.IsStaff(role)
            && await db.SharedGames
                .AsNoTracking()
                .AnyAsync(g => g.Id == gameId && !g.IsDeleted, cancellationToken)
                .ConfigureAwait(false);
    }

    /// <summary>
    /// The PDFs a reindex of <paramref name="gameId"/> rebuilds, those with text to index. Of a private game, its PDFs.
    /// Of a catalog game, its KB for everyone: the public PDFs of the game (<see cref="PdfVisibility"/>), not tied to a
    /// private game. Another user's private upload on that game answers only them (ADR-101): it is not the staff's to
    /// rebuild, nor to count. A private game's id is never a catalog game's, so the two branches never meet.
    /// </summary>
    public static IQueryable<PdfDocumentEntity> Pdfs(MeepleAiDbContext db, Guid gameId)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.PdfDocuments.Where(p =>
            p.ExtractedText != null
            && (p.PrivateGameId == gameId
                || (p.SharedGameId == gameId && p.PrivateGameId == null && p.IsPublic)));
    }
}
