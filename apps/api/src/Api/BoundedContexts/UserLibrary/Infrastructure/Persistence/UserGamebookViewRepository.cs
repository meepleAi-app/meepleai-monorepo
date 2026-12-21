using Api.BoundedContexts.UserLibrary.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.UserLibrary.Infrastructure.Persistence;

/// <summary>
/// EF Core implementation of <see cref="IUserGamebookViewRepository"/> (Issue #1288).
///
/// Composes UserLibraryEntries with cross-aggregate signals (SharedGames title/cover,
/// PrivateGames title/cover, GamebookCampaignSessions presence) into a flat projection
/// for the `/api/v1/gamebooks` index.
///
/// Cross-schema JOIN rationale: PostgreSQL single DB + performance budget P95 &lt; 200ms
/// makes the JOIN preferable to two round-trip composition. Pragmatic DDD — the domain
/// interface (<see cref="IUserGamebookViewRepository"/>) is BC-pure, the SQL JOIN is
/// an implementation detail.
/// </summary>
internal sealed class UserGamebookViewRepository : IUserGamebookViewRepository
{
    private readonly MeepleAiDbContext _dbContext;

    public UserGamebookViewRepository(MeepleAiDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task<IReadOnlyList<UserGamebookViewItem>> GetGamebookEntriesAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        // Materialize three joined queries via a single round-trip:
        //   1. UserLibraryEntries for the user with SharedGameId NOT NULL
        //   2. Title/Year/Cover from SharedGames (LEFT JOIN)
        //   3. HasActiveCampaign via EXISTS on GamebookCampaignSessions
        //   4. UNION with PrivateGameId-based entries via PrivateGames JOIN
        //
        // Filter: entry must have either an active campaign OR a private rulebook.
        //
        // #5281: on a catalog game the counts are of the PDFs the answers read for this user (ADR-101): the public ones
        // and their own, no admin override — the card says whether the gamebook's rulebook can be asked. Another user's
        // private upload, ready, processing or failed, gave the card a "ready", "indexing" or "error" it does not have
        // for them, and its chunks to the size of the knowledge base. A private game's PDFs are its owner's: untouched.
        var visiblePdfs = _dbContext.PdfDocuments.AsNoTracking().Where(PdfVisibility.VisibleToUser(userId));

        // #5288: a PDF is "ready" when its index is searchable (LibraryKbIndex/KbIndex: a completed vector_document with at
        // least one chunk, of a PDF active for RAG), not when its processing state is Ready. A queued reindex puts an
        // indexed PDF back to Pending and a failed one leaves it Failed, both with the old index the answers still read:
        // ready. Without a searchable index, "indexing" and "failed" stay those of the state (the decision on #5288): a PDF
        // in a processing state, Uploading included (it counted nowhere before, and a lone upload fell back to "ready"),
        // or Failed. A Ready PDF without a searchable index counts nowhere: nothing in its state is under way, and nothing
        // will index the demo seed, a share-request copy made before #5279 or an empty index. Counted as indexing it
        // would lock the card, whose "ready" also opens /library/{gameId}/play (#2917); with no other PDF the card
        // falls back to "ready", as before #5288 (review of #5288). Next to a failed PDF the card says "error", as for
        // the failed PDF alone, and /play stays locked as for that game (decided in review of #5288). A PDF taken out
        // of the search (#5289) is not part of the knowledge base and counts nowhere either. No PDF counts twice, so
        // TotalPages counts each once. The chunks are those of the searchable indexes: the size of the knowledge base
        // the answers read.
        var indexed = LibraryKbIndex.IndexedPdfIds(_dbContext);
        var countedPdfs = _dbContext.PdfDocuments.AsNoTracking().Where(p => p.IsActiveForRag);
        var visibleCountedPdfs = visiblePdfs.Where(p => p.IsActiveForRag);

        var sharedSide = from entry in _dbContext.UserLibraryEntries.AsNoTracking()
                         where entry.UserId == userId && entry.SharedGameId != null
                         join shared in _dbContext.SharedGames.AsNoTracking()
                             on entry.SharedGameId equals shared.Id
                         // A0.2 (#1320): match on owned GameRef columns; constrain Kind=Shared
                         // because the catalog join only covers shared-game library entries.
                         let hasActiveCampaign = _dbContext.GamebookCampaignSessions
                             .Any(c => c.OwnerUserId == userId
                                 && c.GameRef.Kind == GameRefKind.Shared
                                 && c.GameRef.Id == entry.SharedGameId!.Value
                                 && !c.IsDeleted)
                         where hasActiveCampaign || entry.PrivateGameId != null
                         let latestCampaignUpdate = _dbContext.GamebookCampaignSessions
                             .Where(c => c.OwnerUserId == userId
                                 && c.GameRef.Kind == GameRefKind.Shared
                                 && c.GameRef.Id == entry.SharedGameId!.Value
                                 && !c.IsDeleted)
                             .Max(c => (DateTime?)c.UpdatedAt.UtcDateTime)
                         let sessionsCount = _dbContext.GamebookCampaignSessions
                             .Count(c => c.OwnerUserId == userId
                                 && c.GameRef.Kind == GameRefKind.Shared
                                 && c.GameRef.Id == entry.SharedGameId!.Value
                                 && !c.IsDeleted)
                         let chunkCount = _dbContext.TextChunks
                             .Count(t => t.SharedGameId == entry.SharedGameId!.Value
                                 && visiblePdfs.Any(p => p.Id == t.PdfDocumentId)
                                 && indexed.Contains(t.PdfDocumentId))
                         let readyPdfCount = visibleCountedPdfs
                             .Count(p => p.SharedGameId == entry.SharedGameId!.Value
                                 && indexed.Contains(p.Id))
                         let indexingPdfCount = visibleCountedPdfs
                             .Count(p => p.SharedGameId == entry.SharedGameId!.Value
                                 && !indexed.Contains(p.Id)
                                 && (p.ProcessingState == "Pending"
                                     || p.ProcessingState == "Uploading"
                                     || p.ProcessingState == "Extracting"
                                     || p.ProcessingState == "Chunking"
                                     || p.ProcessingState == "Embedding"
                                     || p.ProcessingState == "Indexing"))
                         let failedPdfCount = visibleCountedPdfs
                             .Count(p => p.SharedGameId == entry.SharedGameId!.Value
                                 && !indexed.Contains(p.Id)
                                 && p.ProcessingState == "Failed")
                         select new UserGamebookViewItem(
                             entry.Id,
                             shared.Id,
                             shared.Title,
                             shared.YearPublished == 0 ? null : shared.YearPublished,
                             string.IsNullOrEmpty(shared.ImageUrl) ? null : shared.ImageUrl,
                             hasActiveCampaign,
                             entry.PrivateGameId != null,
                             chunkCount,
                             sessionsCount,
                             readyPdfCount,
                             indexingPdfCount,
                             failedPdfCount,
                             latestCampaignUpdate ?? entry.AddedAt);

        var privateSide = from entry in _dbContext.UserLibraryEntries.AsNoTracking()
                          where entry.UserId == userId
                              && entry.PrivateGameId != null
                              && entry.SharedGameId == null
                          join priv in _dbContext.PrivateGames.AsNoTracking()
                              on entry.PrivateGameId equals priv.Id
                          // #5288 (#4244): a private PDF's chunks carry PrivateGameId. text_chunks.GameId is an FK to
                          // shared_games and stays null for them, so counting by it gave every private gamebook 0.
                          let chunkCount = _dbContext.TextChunks
                              .Count(t => t.PrivateGameId == priv.Id
                                  && indexed.Contains(t.PdfDocumentId))
                          let readyPdfCount = countedPdfs
                              .Count(p => p.PrivateGameId == priv.Id
                                  && indexed.Contains(p.Id))
                          let indexingPdfCount = countedPdfs
                              .Count(p => p.PrivateGameId == priv.Id
                                  && !indexed.Contains(p.Id)
                                  && (p.ProcessingState == "Pending"
                                      || p.ProcessingState == "Uploading"
                                      || p.ProcessingState == "Extracting"
                                      || p.ProcessingState == "Chunking"
                                      || p.ProcessingState == "Embedding"
                                      || p.ProcessingState == "Indexing"))
                          let failedPdfCount = countedPdfs
                              .Count(p => p.PrivateGameId == priv.Id
                                  && !indexed.Contains(p.Id)
                                  && p.ProcessingState == "Failed")
                          select new UserGamebookViewItem(
                              entry.Id,
                              priv.Id,
                              priv.Title,
                              priv.YearPublished,
                              priv.ImageUrl,
                              false,
                              true,
                              chunkCount,
                              0,
                              readyPdfCount,
                              indexingPdfCount,
                              failedPdfCount,
                              entry.AddedAt);

        // Issue #2850 (#M): materialize each side with its own SELECT and merge
        // in memory instead of a DB-side Concat. EF Core cannot translate a set
        // operation (UNION ALL) whose two sides carry client-projected correlated
        // subqueries (the `let` Any/Max/Count above) — it throws
        // SelectExpression.ApplySetOperation at query-compilation time regardless
        // of row count. Each side translates fine on its own; the handler applies
        // the final ordering, so no DB-side ordering is lost by splitting.
        var sharedItems = await sharedSide.ToListAsync(cancellationToken).ConfigureAwait(false);
        var privateItems = await privateSide.ToListAsync(cancellationToken).ConfigureAwait(false);

        var combined = new List<UserGamebookViewItem>(sharedItems.Count + privateItems.Count);
        combined.AddRange(sharedItems);
        combined.AddRange(privateItems);

        return combined;
    }
}
