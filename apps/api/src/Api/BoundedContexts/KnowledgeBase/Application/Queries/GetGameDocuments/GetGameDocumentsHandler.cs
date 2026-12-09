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
/// #5281: the list fed the chat's document filter with the file names of every PDF of the game, other users'
/// private ones included. It now lists the PDFs <c>PdfVisibility</c> lets the requester read — the public ones
/// and their own — with no admin override: this is what answers read, not a KB view (ADR-101 §8).
/// </remarks>
internal sealed class GetGameDocumentsHandler : IQueryHandler<GetGameDocumentsQuery, IReadOnlyList<GameDocumentDto>>
{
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

        // #5281: only the PDFs the requester may read; no admin override, this list feeds the answers' filter.
        var visiblePdfs = _dbContext.PdfDocuments.AsNoTracking()
            .Where(PdfVisibility.VisibleTo(PdfViewer.Of(query.UserId)));

        var documents = await (
            from vd in _dbContext.VectorDocuments.AsNoTracking()
            join pdf in visiblePdfs
                on vd.PdfDocumentId equals pdf.Id
            where vd.GameId == query.GameId
            orderby vd.IndexedAt descending
            select new GameDocumentDto(
                vd.Id,
                pdf.FileName,
                MapIndexingStatus(vd.IndexingStatus),
                pdf.PageCount ?? 0,
                vd.IndexedAt ?? pdf.UploadedAt,
                pdf.DocumentCategory,
                pdf.VersionLabel
            )
        ).ToListAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogDebug(
            "Found {Count} KB documents for game {GameId}",
            documents.Count, query.GameId);

        return documents;
    }

    /// <summary>
    /// Maps the persistence IndexingStatus string to the simplified status expected by the frontend.
    /// </summary>
    private static string MapIndexingStatus(string indexingStatus)
    {
        return indexingStatus.ToLowerInvariant() switch
        {
            "completed" => "indexed",
            "pending" or "processing" => "processing",
            "failed" => "failed",
            _ => "processing"
        };
    }
}
