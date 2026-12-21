using Api.BoundedContexts.DocumentProcessing.Application.DTOs;
using Api.BoundedContexts.DocumentProcessing.Application.Queries;
using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.UserLibrary.Domain.Repositories;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.ValueObjects;

namespace Api.BoundedContexts.DocumentProcessing.Application.Queries;

internal class GetPdfDocumentsByGameQueryHandler : IQueryHandler<GetPdfDocumentsByGameQuery, IReadOnlyList<PdfDocumentDto>>
{
    private readonly IPdfDocumentRepository _documentRepository;
    private readonly IPrivateGameRepository _privateGameRepository;
    private readonly IUserLibraryRepository _userLibraryRepository;
    private readonly IRagAccessService _ragAccessService;

    public GetPdfDocumentsByGameQueryHandler(
        IPdfDocumentRepository documentRepository,
        IPrivateGameRepository privateGameRepository,
        IUserLibraryRepository userLibraryRepository,
        IRagAccessService ragAccessService)
    {
        _documentRepository = documentRepository ?? throw new ArgumentNullException(nameof(documentRepository));
        _privateGameRepository = privateGameRepository ?? throw new ArgumentNullException(nameof(privateGameRepository));
        _userLibraryRepository = userLibraryRepository ?? throw new ArgumentNullException(nameof(userLibraryRepository));
        _ragAccessService = ragAccessService ?? throw new ArgumentNullException(nameof(ragAccessService));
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
                return await ToDtosAsync(own, query, ownsThePrivateGame: true, cancellationToken).ConfigureAwait(false);
            }
        }

        var documents = await _documentRepository.FindByGameIdAsync(query.GameId, cancellationToken).ConfigureAwait(false);
        if (query.RequesterIsAdmin)
        {
            return await ToDtosAsync(documents, query, ownsThePrivateGame: false, cancellationToken).ConfigureAwait(false);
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
        return await ToDtosAsync(downloadable, query, ownsThePrivateGame: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The listed PDFs, each saying whether the requester's answers read it now, will read it once it has a searchable
    /// index, will not because no text was got out of it, or never as things stand (<see cref="PdfViewerAnswers"/>;
    /// #5315, decided by the user on 2026-12-13: «tre valori»; #5363, decided on 2026-12-14, the fourth). The list is
    /// wider than the answers: it is what the requester may download, everything for an admin. The game page labelled a
    /// PDF «pronto» by its processing state, so a declared owner saw «pronto» on another user's private PDF while the band
    /// of the same page, which follows the answers, said the rules were missing; and with a boolean, «not read» could not
    /// tell «not yet» from «never».
    /// </summary>
    /// <remarks>
    /// <para>
    /// The rule is the answers', split by whether the processing can change it, in this order. <c>Never</c>, in every
    /// processing state: the requester may not ask about the game (<see cref="IRagAccessService.CanAccessRagAsync"/>: an
    /// admin, a catalog game whose rules are open to everyone, a declared owner, the owner of the private game — otherwise
    /// the answers refuse every question); the PDF is not visible to them (<see cref="PdfVisibility.IsVisibleTo"/>: public,
    /// or their own upload — no admin override, ADR-101); or it was taken out of the answers (<c>IsActiveForRag</c>,
    /// #5289). <c>Read</c>: none of those, and its index is searchable
    /// (<see cref="IPdfDocumentRepository.FindIdsWithSearchableIndexAsync"/>, that is <c>KbIndex</c>: completed, at least
    /// one chunk), whatever its processing state — a queued or failed reindex leaves the old index. <c>NoText</c> (#5363):
    /// none of those, the PDF is <c>Ready</c>, and its index is not being written
    /// (<see cref="IPdfDocumentRepository.FindIdsWithIndexBeingWrittenAsync"/>) — it was never built (the demo seed, a
    /// share-request copy made before #5279), it is empty, it was left <c>pending</c> (#4725) or it is <c>failed</c>. A
    /// share-request copy made since #5279 is <c>Pending</c> with its processing job queued: it is <c>NotYet</c>.
    /// Nothing reprocesses those by itself: only a reindex or a new upload gives them an index. <c>NotYet</c>: the rest —
    /// processing, failed, or <c>Ready</c> with an index being written. A failed PDF waits for a retry.
    /// </para>
    /// <para>
    /// It is what <c>AnswerPipeline</c> checks before a question (<c>RagAccessGuard</c>, then <c>ReadinessOfGameAsync</c>) and
    /// what the band counts (<c>GetKnowledgeBaseStatusQueryHandler.IndexedDocumentCount</c>, the <c>Read</c> ones; for a
    /// requester who may not ask, the band is in its <c>locked</c> state, the 404 of the status). The game is the one of
    /// the list, which is the answers' own: a catalog game's PDFs by <c>SharedGameId</c>, a private game's by
    /// <c>PrivateGameId</c>. The band, on a catalog game, also leaves out a legacy PDF that names a private game as well
    /// (#5280); the keyword arm of the answers reads it on either game, and the field follows the answers.
    /// </para>
    /// <para>
    /// One call to the access check for the game, and one query for the indexes of the whole list, skipped when the access
    /// is denied: none per PDF. A second query, for the indexes being written, runs only when a <c>Ready</c> PDF the
    /// answers would read has no searchable index, and asks about those PDFs only: the common case adds none. The access
    /// check runs queries of its own (<c>RagAccessService</c>, up to the rule that lets the requester in), and its
    /// ownership rule reads again the declaration that <c>HasDeclaredOwnershipAsync</c> may have just read: a fixed cost
    /// per request, left as is.
    /// </para>
    /// <para>
    /// With nobody asking (the admin sandbox) there are no answers to describe: the field is null, and the JSON leaves it
    /// out.
    /// </para>
    /// </remarks>
    /// <param name="documents">The listed PDFs.</param>
    /// <param name="query">Who asks, on which game, and whether they are an admin.</param>
    /// <param name="ownsThePrivateGame">
    /// The requester owns the private game of the list: rule 4 of the access, which the caller has just checked, so it is
    /// not asked again.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    private async Task<IReadOnlyList<PdfDocumentDto>> ToDtosAsync(
        IReadOnlyList<PdfDocument> documents,
        GetPdfDocumentsByGameQuery query,
        bool ownsThePrivateGame,
        CancellationToken cancellationToken)
    {
        var viewer = PdfViewer.Of(query.RequestingUserId);
        if (viewer.UserId is not { } viewerId || documents.Count == 0)
        {
            return documents.Select(doc => MapToDto(doc, viewerAnswers: null)).ToList();
        }

        var mayAsk = ownsThePrivateGame
            || await _ragAccessService
                .CanAccessRagAsync(viewerId, query.GameId, query.RequesterIsAdmin ? UserRole.Admin : UserRole.User, cancellationToken)
                .ConfigureAwait(false);
        IReadOnlySet<Guid> searchable = mayAsk
            ? await _documentRepository
                .FindIdsWithSearchableIndexAsync(documents.Select(doc => doc.Id), cancellationToken)
                .ConfigureAwait(false)
            : new HashSet<Guid>();

        bool IsVisible(PdfDocument doc) => PdfVisibility.IsVisibleTo(doc.IsPublic, doc.UploadedByUserId, viewer);
        static bool IsReady(PdfDocument doc) => doc.ProcessingState == PdfProcessingState.Ready;

        // #5363: whether an index is being written tells NoText from NotYet only for a Ready PDF the answers would read
        // and that has no searchable index. Asked only when there is one: the common case adds no query.
        var readyWithoutIndex = documents
            .Where(doc => mayAsk && IsVisible(doc) && doc.IsActiveForRag && !searchable.Contains(doc.Id) && IsReady(doc))
            .Select(doc => doc.Id)
            .ToList();
        IReadOnlySet<Guid> beingWritten = readyWithoutIndex.Count > 0
            ? await _documentRepository
                .FindIdsWithIndexBeingWrittenAsync(readyWithoutIndex, cancellationToken)
                .ConfigureAwait(false)
            : new HashSet<Guid>();

        return documents
            .Select(doc => MapToDto(
                doc,
                viewerAnswers: AnswersOf(
                    mayAsk,
                    IsVisible(doc),
                    doc.IsActiveForRag,
                    searchable.Contains(doc.Id),
                    processingIsDone: IsReady(doc),
                    indexIsBeingWritten: beingWritten.Contains(doc.Id))))
            .ToList();
    }

    /// <summary>
    /// The four values from the facts of one PDF for one requester, in this order: first what no processing changes
    /// (<c>Never</c>), then whether its index is searchable already (<c>Read</c>), then whether the PDF is done with no
    /// index on its way (<c>NoText</c>), and otherwise not yet (<c>NotYet</c>).
    /// </summary>
    private static PdfViewerAnswers AnswersOf(
        bool mayAsk,
        bool visible,
        bool isActiveForRag,
        bool hasSearchableIndex,
        bool processingIsDone,
        bool indexIsBeingWritten)
    {
        if (!mayAsk || !visible || !isActiveForRag)
        {
            return PdfViewerAnswers.Never;
        }

        if (hasSearchableIndex)
        {
            return PdfViewerAnswers.Read;
        }

        return processingIsDone && !indexIsBeingWritten ? PdfViewerAnswers.NoText : PdfViewerAnswers.NotYet;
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

    private static PdfDocumentDto MapToDto(PdfDocument doc, PdfViewerAnswers? viewerAnswers)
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
            ViewerAnswers: viewerAnswers
        );
    }
}
