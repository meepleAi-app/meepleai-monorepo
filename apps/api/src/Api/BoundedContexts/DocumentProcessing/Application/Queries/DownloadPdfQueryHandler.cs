using Api.BoundedContexts.DocumentProcessing.Application.DTOs;
using Api.BoundedContexts.DocumentProcessing.Application.Queries;
using Api.BoundedContexts.DocumentProcessing.Application.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;
using Api.Middleware.Exceptions;
using Api.Services.Pdf;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.DocumentProcessing.Application.Queries;

/// <summary>
/// Handler for DownloadPdfQuery.
/// Retrieves PDF file stream from blob storage with authorization checks.
/// </summary>
internal class DownloadPdfQueryHandler : IQueryHandler<DownloadPdfQuery, PdfDownloadResult?>
{
    private readonly MeepleAiDbContext _dbContext;
    private readonly IBlobStorageService _blobStorageService;
    private readonly ILogger<DownloadPdfQueryHandler> _logger;

    public DownloadPdfQueryHandler(
        MeepleAiDbContext dbContext,
        IBlobStorageService blobStorageService,
        ILogger<DownloadPdfQueryHandler> logger)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _blobStorageService = blobStorageService ?? throw new ArgumentNullException(nameof(blobStorageService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<PdfDownloadResult?> Handle(
        DownloadPdfQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        _logger.LogInformation(
            "Processing DownloadPdfQuery: PdfId={PdfId}, UserId={UserId}",
            query.PdfId, query.UserId);

        // Step 1: Retrieve PDF metadata from database
        var pdf = await _dbContext.PdfDocuments
            .AsNoTracking()
            .Where(p => p.Id == query.PdfId)
            .Select(p => new
            {
                p.Id,
                p.SharedGameId,
                p.PrivateGameId,
                p.FileName,
                p.FilePath,
                p.ContentType,
                p.UploadedByUserId,
                p.IsPublic
            })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        if (pdf == null)
        {
            _logger.LogWarning("PDF {PdfId} not found for download", query.PdfId);
            return null;
        }

        // Step 2: Authorization check
        // #5281: downloading the file is the rule of ADR-101 §10 — a public PDF of a catalog game is any user's; one
        // that is not public is its uploader's, an admin's and of whoever declared to own the game; a private game's
        // PDF is its uploader's and an admin's. Before, every PDF of a catalog game was anyone's, IsPublic ignored.
        var mayRead = await PdfVisibility.MayReadTheFileAsync(
                _dbContext,
                new PdfFileFacts(pdf.IsPublic, pdf.UploadedByUserId, pdf.SharedGameId, pdf.PrivateGameId),
                query.UserId,
                query.IsAdmin,
                cancellationToken)
            .ConfigureAwait(false);

        if (!mayRead)
        {
            _logger.LogWarning(
                "User {UserId} denied access to download PDF {PdfId} (owner: {OwnerId})",
                query.UserId, query.PdfId, pdf.UploadedByUserId);
            throw new AccessDeniedException($"Access denied to PDF {query.PdfId}");
        }

        // Step 3: Retrieve file stream from blob storage

        // Issue #3568: NEITHER half of the storage key can be reconstructed from the pdfId. StoreAsync
        // generates a random fileId, and the resourceKey is whatever the upload path passed in —
        // gameId/privateGameId for /ingest/pdf, "shared-game-{id}", "wizard-temp", or the pdfId for the
        // seeded corpus. Both are recorded in FilePath ({category}/{resourceKey}/{fileId}_{name}), and
        // both blob backends resolve by exact prefix with no cross-folder search: deriving either from
        // pdf.Id looks in a folder that may not exist and returns null, which surfaced as a 404 on
        // files that do exist. Read both from the persisted path (see PdfStorageKey remarks, #2671),
        // falling back to the pdfId-derived bucket for legacy paths that predate this layout.
        var (fileId, resourceKey) = PdfStorageKey.Locate(pdf.Id, pdf.FilePath);

        var fileStream = await _blobStorageService
            .RetrieveAsync(fileId, BlobCategory.Pdf, resourceKey, cancellationToken)
            .ConfigureAwait(false);

        if (fileStream == null)
        {
            _logger.LogError(
                "PDF file not found in storage for {PdfId} at path {FilePath}",
                query.PdfId, pdf.FilePath);
            return null;
        }

        _logger.LogInformation("User {UserId} downloading PDF {PdfId}", query.UserId, query.PdfId);

        return new PdfDownloadResult(
            FileStream: fileStream,
            FileName: pdf.FileName,
            ContentType: pdf.ContentType ?? "application/pdf",
            PdfId: pdf.Id
        );
    }
}
