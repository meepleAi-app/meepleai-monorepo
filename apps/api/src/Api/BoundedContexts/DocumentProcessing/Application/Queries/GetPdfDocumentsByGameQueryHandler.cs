using Api.BoundedContexts.DocumentProcessing.Application.DTOs;
using Api.BoundedContexts.DocumentProcessing.Application.Queries;
using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.UserLibrary.Domain.Repositories;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.ValueObjects;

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
                return await ToDtosAsync(own, query.RequestingUserId, cancellationToken).ConfigureAwait(false);
            }
        }

        var documents = await _documentRepository.FindByGameIdAsync(query.GameId, cancellationToken).ConfigureAwait(false);
        if (query.RequesterIsAdmin)
        {
            return await ToDtosAsync(documents, query.RequestingUserId, cancellationToken).ConfigureAwait(false);
        }

        // #5281: this list is where a user opens or downloads a PDF, so it lists exactly the PDFs they may download
        // (ADR-101 §10): the public ones, their own, and all of them when they declared to own the game. It listed every
        // PDF of the game, other users' private uploads included — their names and ids. With nobody asking (no id, which
        // no uploader has) only the public ones.
        var requesterId = query.RequestingUserId ?? Guid.Empty;
        var declaredOwnership = await HasDeclaredOwnershipAsync(query.GameId, requesterId, documents, cancellationToken)
            .ConfigureAwait(false);

        var downloadable = documents
            .Where(doc => PdfVisibility.MayReadTheFile(Facts(doc), requesterId, requesterIsAdmin: false, declaredOwnership))
            .ToList();
        return await ToDtosAsync(downloadable, query.RequestingUserId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The listed PDFs, each saying whether the requester's answers read it (#5315, decided by the user on 2026-12-13). The
    /// list is wider than the answers: it is what the requester may download, everything for an admin. The game page
    /// labelled a PDF «pronto» by its processing state, so a declared owner saw «pronto» on another user's private PDF
    /// while the band of the same page, which follows the answers, said the rules were missing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The rule is the answers': the PDF is visible to the requester (<see cref="PdfVisibility.IsVisibleTo"/>: public, or
    /// their own upload — no admin override, ADR-101) and its index is searchable (<see cref="IPdfDocumentRepository.FindIdsWithSearchableIndexAsync"/>,
    /// that is <c>KbIndex</c>: completed, at least one chunk, active for RAG), whatever its processing state. It is what
    /// <c>AnswerPipeline</c> checks before a question (<c>ReadinessOfAsync</c>) and what the band counts
    /// (<c>GetKnowledgeBaseStatusQueryHandler.IndexedDocumentCount</c>). The game is the one of the list, which is the
    /// answers' own: a catalog game's PDFs by <c>SharedGameId</c>, a private game's by <c>PrivateGameId</c>. The band, on a
    /// catalog game, also leaves out a legacy PDF that names a private game as well; the keyword arm of the answers reads
    /// it on either game, and the flag follows the answers.
    /// </para>
    /// <para>
    /// Whether the requester may ask at all (declared ownership, <c>RagAccessService</c>) is not part of it: the band says
    /// that as its own state («locked»), and the flag stays a fact of the PDF.
    /// </para>
    /// <para>
    /// With nobody asking (the admin sandbox) there are no answers to describe: the flag is null, and the JSON leaves it out.
    /// </para>
    /// </remarks>
    private async Task<IReadOnlyList<PdfDocumentDto>> ToDtosAsync(
        IReadOnlyList<PdfDocument> documents, Guid? requestingUserId, CancellationToken cancellationToken)
    {
        var viewer = PdfViewer.Of(requestingUserId);
        if (viewer.UserId is null || documents.Count == 0)
        {
            return documents.Select(doc => MapToDto(doc, readByViewerAnswers: null)).ToList();
        }

        var searchable = await _documentRepository
            .FindIdsWithSearchableIndexAsync(documents.Select(doc => doc.Id), cancellationToken)
            .ConfigureAwait(false);
        return documents
            .Select(doc => MapToDto(
                doc,
                readByViewerAnswers: searchable.Contains(doc.Id)
                    && PdfVisibility.IsVisibleTo(doc.IsPublic, doc.UploadedByUserId, viewer)))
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

    private static PdfDocumentDto MapToDto(PdfDocument doc, bool? readByViewerAnswers)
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
            VersionLabel: doc.VersionLabel,
            ReadByViewerAnswers: readByViewerAnswers
        );
    }
}
