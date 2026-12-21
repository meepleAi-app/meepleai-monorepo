using Api.Infrastructure;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries.GetGameDocuments;

/// <summary>
/// Handles GetGameDocumentsQuery.
/// Queries VectorDocument entities joined with PdfDocument for metadata,
/// filtered by GameId. The endpoint requires a session (RequireSession()); the
/// documents listed are those whose PDF the requester may read (#5281).
/// </summary>
/// <remarks>
/// <para>
/// #5281: the list fed the chat's document filter with the file names of every PDF of the game, other users'
/// private ones included. It now lists the PDFs <c>PdfVisibility</c> lets the requester read — the public ones
/// and their own. An admin sees every PDF: the same list is the game's branch of the admin KB explorer, a
/// moderation view (ADR-101 §8). What an admin's answers read does not change: the search applies the viewer
/// itself, whatever document the filter names (review of #5296).
/// </para>
/// <para>
/// #5288: for a user the list stands for what the answers read — the chat tab mounts only when a document is
/// <c>indexed</c>, and the chat's document filter offers these documents. So it lists only the PDFs active for RAG (a
/// PDF taken out of the search, #5289, is not offered to the chat), and a document is <c>indexed</c> when its index is
/// searchable (<c>KbIndex</c>: completed with at least one chunk), whatever the PDF's processing state: a queued or failed
/// reindex leaves the old index answering. A completed index with nothing to search is <c>failed</c>: of the statuses the
/// client accepts, the one for an index that will not answer. An admin keeps the pipeline view: every PDF, the status of
/// its index as written, like the other admin pipeline views #5288 leaves alone.
/// </para>
/// </remarks>
internal sealed class GetGameDocumentsHandler : IQueryHandler<GetGameDocumentsQuery, IReadOnlyList<GameDocumentDto>>
{
    private const string IndexedStatus = "indexed";
    private const string FailedStatus = "failed";

    private readonly MeepleAiDbContext _dbContext;
    private readonly ILogger<GetGameDocumentsHandler> _logger;

    public GetGameDocumentsHandler(
        MeepleAiDbContext dbContext,
        ILogger<GetGameDocumentsHandler> logger)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<IReadOnlyList<GameDocumentDto>> Handle(
        GetGameDocumentsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        _logger.LogDebug(
            "Fetching KB documents for game {GameId} by user {UserId}",
            query.GameId, query.UserId);

        // #5281: only the PDFs the requester may read; an admin moderates, and sees them all (ADR-101 §8).
        // #5288: and, for a user, only those the answers read — a PDF taken out of the search is not offered to the chat.
        var pdfs = _dbContext.PdfDocuments.AsNoTracking();
        var listedPdfs = query.UserIsAdmin
            ? pdfs
            : pdfs.Where(PdfVisibility.VisibleTo(PdfViewer.Of(query.UserId))).Where(p => p.IsActiveForRag);
        var indexedPdfIds = KbIndex.IndexedPdfIds(_dbContext);

        var rows = await (
            from vd in _dbContext.VectorDocuments.AsNoTracking()
            join pdf in listedPdfs
                on vd.PdfDocumentId equals pdf.Id
            where vd.GameId == query.GameId
            orderby vd.IndexedAt descending
            select new
            {
                vd.Id,
                pdf.FileName,
                vd.IndexingStatus,
                Searchable = indexedPdfIds.Contains(pdf.Id),
                PageCount = pdf.PageCount ?? 0,
                CreatedAt = vd.IndexedAt ?? pdf.UploadedAt,
                pdf.DocumentCategory,
                pdf.VersionLabel,
            }
        ).ToListAsync(cancellationToken).ConfigureAwait(false);

        var documents = rows
            .Select(r => new GameDocumentDto(
                r.Id,
                r.FileName,
                query.UserIsAdmin ? MapIndexingStatus(r.IndexingStatus) : StatusForAnswers(r.IndexingStatus, r.Searchable),
                r.PageCount,
                r.CreatedAt,
                r.DocumentCategory,
                r.VersionLabel))
            .ToList();

        _logger.LogDebug(
            "Found {Count} KB documents for game {GameId}",
            documents.Count, query.GameId);

        return documents;
    }

    /// <summary>
    /// #5288: the status a user is shown, which says whether the answers can read the document. <c>indexed</c> only when
    /// its index is searchable; a completed index that is not (no chunks) is <c>failed</c>, not <c>indexed</c>: the chat
    /// would mount on it and have nothing to answer from. Otherwise the status of the index.
    /// </summary>
    private static string StatusForAnswers(string indexingStatus, bool searchable)
    {
        if (searchable)
        {
            return IndexedStatus;
        }

        var pipelineStatus = MapIndexingStatus(indexingStatus);
        return string.Equals(pipelineStatus, IndexedStatus, StringComparison.Ordinal) ? FailedStatus : pipelineStatus;
    }

    /// <summary>
    /// Maps the persistence IndexingStatus string to the simplified status expected by the frontend: the pipeline view an
    /// admin is shown.
    /// </summary>
    private static string MapIndexingStatus(string indexingStatus)
    {
        return indexingStatus.ToLowerInvariant() switch
        {
            KbIndex.CompletedStatus => IndexedStatus,
            "pending" or "processing" => "processing",
            FailedStatus => FailedStatus,
            _ => "processing"
        };
    }
}
