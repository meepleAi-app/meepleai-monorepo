using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.Infrastructure;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// Handles <see cref="GetKbReadinessQuery"/>.
///
/// Resolution flow:
/// <list type="number">
///   <item>Resolve the legacy <c>GameEntity.Id</c> — accept either <c>GameEntity.Id</c> or <c>SharedGameEntity.Id</c>.
///         (The seeder uses the same Guid for both; in production they may differ.)</item>
///   <item>Load the <c>PdfDocumentEntity</c> rows for that game that the viewer may read (#5281: public or theirs) and
///         that are active for RAG (#5289).</item>
///   <item>Find which of them have a searchable index (<c>KbIndex</c>, #5288): that is <c>IsReady</c>, whatever the
///         PDF's state.</item>
///   <item>Count PDFs whose string <c>ProcessingState</c> is <c>"Ready"</c> / <c>"Failed"</c> (a failed one with a
///         searchable index left is not failed).</item>
///   <item>Classify the aggregate state and emit warnings for partially-failed sets.</item>
/// </list>
/// </summary>
internal sealed class GetKbReadinessQueryHandler : IQueryHandler<GetKbReadinessQuery, KbReadinessDto>
{
    // PdfDocumentEntity.ProcessingState is stored as string (see Infrastructure/Entities/DocumentProcessing/PdfDocumentEntity.cs).
    // The 7 values in ascending pipeline order (+ terminal Failed) are hard-coded here to avoid
    // cross-BC coupling to an enum that does not exist.
    private const string StateReady = "Ready";
    private const string StateFailed = "Failed";

    private static readonly string[] OrderedIntermediateStates =
    {
        "Pending",
        "Uploading",
        "Extracting",
        "Chunking",
        "Embedding",
        "Indexing",
    };

    private readonly MeepleAiDbContext _db;

    public GetKbReadinessQueryHandler(MeepleAiDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<KbReadinessDto> Handle(GetKbReadinessQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Post-Phase2d: GameEntity is gone; request.GameId is always a SharedGameId directly.
        var sharedGameExists = await _db.SharedGames
            .AsNoTracking()
            .AnyAsync(g => g.Id == request.GameId, cancellationToken)
            .ConfigureAwait(false);

        Guid? legacyGameId = null;
        Guid? sharedGameId = sharedGameExists ? request.GameId : null;

        if (sharedGameId is null)
        {
            return new KbReadinessDto(false, "None", 0, 0, Array.Empty<string>());
        }

        // Step 2: load all PDFs for that game (match PrivateGameId or SharedGameId).
        // OR-broadening is safe because SharedGameId and PrivateGameId are drawn from disjoint Guid spaces
        // (both are random v4 UUIDs; collision probability is cryptographically negligible).
        // Callers pass an opaque gameId without needing to disambiguate the kind.
        // #5281: only the PDFs the answers read for the viewer (ADR-101), no admin override. Another user's private
        // PDF made the game "ready" for everybody while the answers would find nothing, and when it failed it gave
        // everybody a "PartiallyReady" warning about a document they never see.
        var pdfs = await _db.PdfDocuments
            .AsNoTracking()
            .Where(PdfVisibility.VisibleTo(request.Viewer))
            // #5289: a PDF taken out of the search is not part of the KB, not even in the descriptive state.
            .Where(p => p.IsActiveForRag)
            .Where(p =>
                (legacyGameId != null && p.PrivateGameId == legacyGameId) ||
                (sharedGameId != null && p.SharedGameId == sharedGameId))
            .Select(p => new { p.Id, p.ProcessingState })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (pdfs.Count == 0)
        {
            return new KbReadinessDto(false, "None", 0, 0, Array.Empty<string>());
        }

        // Step 3 (#5288): which of them the search can read — a searchable index (KbIndex: a completed vector_document with
        // at least one chunk, of a PDF active for RAG), whatever the PDF's state. Before, "ready" was a Ready PDF with a
        // completed index: a queued reindex (the PDF back to Pending, its index still there) made a session refuse to
        // start with 422 kb_not_ready while the answers worked, and an index with no chunk, or a PDF taken out of the
        // search, made it start with nothing to read.
        var pdfIds = pdfs.Select(p => p.Id).ToList();
        var indexed = KbIndex.IndexedPdfIds(_db);
        var searchablePdfIds = await indexed
            .Where(id => pdfIds.Contains(id))
            .Distinct()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var hasReadyVector = searchablePdfIds.Count > 0;

        // A PDF whose processing failed but whose index is still searchable (a failed reindex) is answered from: it is
        // not counted as failed.
        var failedCount = pdfs.Count(p =>
            string.Equals(p.ProcessingState, StateFailed, StringComparison.Ordinal) && !searchablePdfIds.Contains(p.Id));
        var readyPdfIds = pdfs
            .Where(p => string.Equals(p.ProcessingState, StateReady, StringComparison.Ordinal))
            .Select(p => p.Id)
            .ToList();

        // Step 5: classify state + warnings.
        var warnings = new List<string>();
        string state;

        if (hasReadyVector && failedCount > 0)
        {
            state = "PartiallyReady";
            warnings.Add(
                $"{failedCount} PDF document(s) failed to index — agent answers may be incomplete.");
        }
        else if (hasReadyVector)
        {
            state = "Ready";
        }
        else if (failedCount == pdfs.Count)
        {
            state = "Failed";
        }
        else if (readyPdfIds.Count > 0)
        {
            // Ready PDFs present but none with a searchable index yet (an index still processing, or with no chunk).
            state = "VectorPending";
        }
        else
        {
            // No Ready PDFs, not all Failed — pick the most advanced intermediate state found.
            var distinctStates = pdfs
                .Select(p => p.ProcessingState ?? string.Empty)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var mostAdvanced = OrderedIntermediateStates
                .Reverse()
                .FirstOrDefault(s => distinctStates.Contains(s, StringComparer.Ordinal));

            state = mostAdvanced ?? distinctStates.FirstOrDefault() ?? "None";
        }

        // #5288: IsReady is the gate; ReadyPdfCount, State and the warnings stay descriptive of the processing.
        return new KbReadinessDto(hasReadyVector, state, readyPdfIds.Count, failedCount, warnings);
    }
}
