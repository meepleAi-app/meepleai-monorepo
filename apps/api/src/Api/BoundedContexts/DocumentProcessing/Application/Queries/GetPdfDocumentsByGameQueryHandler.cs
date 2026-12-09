using Api.BoundedContexts.DocumentProcessing.Application.DTOs;
using Api.BoundedContexts.DocumentProcessing.Application.Queries;
using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.UserLibrary.Domain.Repositories;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.DocumentProcessing.Application.Queries;

internal class GetPdfDocumentsByGameQueryHandler : IQueryHandler<GetPdfDocumentsByGameQuery, IReadOnlyList<PdfDocumentDto>>
{
    private readonly IPdfDocumentRepository _documentRepository;
    private readonly IPrivateGameRepository _privateGameRepository;
    private readonly IUserLibraryRepository _userLibraryRepository;

    public GetPdfDocumentsByGameQueryHandler(
        IPdfDocumentRepository documentRepository,
        IPrivateGameRepository privateGameRepository,
        IUserLibraryRepository userLibraryRepository)
    {
        _documentRepository = documentRepository ?? throw new ArgumentNullException(nameof(documentRepository));
        _privateGameRepository = privateGameRepository ?? throw new ArgumentNullException(nameof(privateGameRepository));
        _userLibraryRepository = userLibraryRepository ?? throw new ArgumentNullException(nameof(userLibraryRepository));
    }

    public async Task<IReadOnlyList<PdfDocumentDto>> Handle(GetPdfDocumentsByGameQuery query, CancellationToken cancellationToken)
    {
        // #4348: un gioco privato tiene i suoi PDF in `PrivateGameId`, che `FindByGameIdAsync` non
        // guarda, e li vede solo il proprietario. Per chiunque altro risponde come un gioco
        // inesistente — una lista vuota, la stessa di prima —, che non dice se il gioco esiste: come
        // lo stato della KB (#4137).
        if (query.RequestingUserId is { } requestingUserId)
        {
            var privateGame = await _privateGameRepository.GetByIdAsync(query.GameId, cancellationToken).ConfigureAwait(false);
            if (privateGame is not null)
            {
                if (privateGame.OwnerId != requestingUserId)
                {
                    return Array.Empty<PdfDocumentDto>();
                }

                var own = await _documentRepository.FindByPrivateGameIdAsync(query.GameId, cancellationToken).ConfigureAwait(false);
                return own.Select(MapToDto).ToList();
            }
        }

        var documents = await _documentRepository.FindByGameIdAsync(query.GameId, cancellationToken).ConfigureAwait(false);
        if (query.RequesterIsAdmin)
        {
            return documents.Select(MapToDto).ToList();
        }

        // #5281: this list is where a user opens or downloads a PDF, so it lists exactly the PDFs they may download
        // (ADR-101 §10): the public ones, their own, and all of them when they declared to own the game. It listed every
        // PDF of the game, other users' private uploads included — their names and ids. With nobody asking (no id, which
        // no uploader has) only the public ones.
        var requesterId = query.RequestingUserId ?? Guid.Empty;
        var declaredOwnership = await HasDeclaredOwnershipAsync(query.GameId, requesterId, documents, cancellationToken)
            .ConfigureAwait(false);

        return documents
            .Where(doc => PdfVisibility.MayReadTheFile(Facts(doc), requesterId, requesterIsAdmin: false, declaredOwnership))
            .Select(MapToDto)
            .ToList();
    }

    /// <summary>
    /// Whether the requester declared to own the game, read only when a PDF of the list depends on it: one that is
    /// neither public nor theirs.
    /// </summary>
    private async Task<bool> HasDeclaredOwnershipAsync(
        Guid gameId, Guid requesterId, IReadOnlyList<PdfDocument> documents, CancellationToken cancellationToken)
    {
        if (requesterId == Guid.Empty
            || documents.All(doc => PdfVisibility.MayReadTheFile(Facts(doc), requesterId, requesterIsAdmin: false, requesterDeclaredOwnership: false)))
        {
            return false;
        }

        var entry = await _userLibraryRepository.GetByUserAndGameAsync(requesterId, gameId, cancellationToken).ConfigureAwait(false);
        return entry is { HasDeclaredOwnership: true };
    }

    private static PdfFileFacts Facts(PdfDocument doc) =>
        new(doc.IsPublic, doc.UploadedByUserId, doc.SharedGameId, doc.PrivateGameId);

    private static PdfDocumentDto MapToDto(PdfDocument doc)
    {
        return new PdfDocumentDto(
            Id: doc.Id,
            GameId: doc.GameId,
            FileName: doc.FileName.Value,
            FilePath: doc.FilePath,
            FileSizeBytes: doc.FileSize.Bytes,
            UploadedAt: doc.UploadedAt,
            ProcessedAt: doc.ProcessedAt,
            PageCount: doc.PageCount,
            DocumentType: doc.DocumentType?.Value ?? "base", // Issue #2051
            ProcessingState: doc.ProcessingState.ToString(),
            ProgressPercentage: doc.ProgressPercentage,
            RetryCount: doc.RetryCount,
            MaxRetries: doc.MaxRetries,
            CanRetry: doc.CanRetry(),
            ErrorCategory: doc.ErrorCategory?.ToString(),
            ProcessingError: doc.ProcessingError,
            DocumentCategory: doc.DocumentCategory.ToString(),
            BaseDocumentId: doc.BaseDocumentId,
            IsActiveForRag: doc.IsActiveForRag,
            HasAcceptedDisclaimer: doc.HasAcceptedDisclaimer,
            VersionLabel: doc.VersionLabel
        );
    }
}
