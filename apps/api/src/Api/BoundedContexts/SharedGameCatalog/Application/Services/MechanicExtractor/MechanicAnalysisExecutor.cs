using System.Text;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.SharedGameCatalog.Application.Services.MechanicExtractor.Guardrails;
using Api.BoundedContexts.SharedGameCatalog.Domain.Aggregates;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Enums;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.Infrastructure;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Services.MechanicExtractor;

/// <summary>
/// Default <see cref="IMechanicAnalysisExecutor"/>. Loads the <c>Draft</c> aggregate, runs the
/// six-section LLM pipeline, parses the per-section JSON envelopes into
/// <see cref="MechanicClaim"/>+<see cref="MechanicCitation"/> children, persists the
/// <c>mechanic_analysis_section_runs</c> rows, and transitions the aggregate to
/// <c>InReview</c> on success or auto-rejects it on pipeline abort.
/// </summary>
/// <remarks>
/// The executor is intentionally scoped per background run — the command handler passes it the
/// analysis id after creating a fresh <see cref="IServiceScope"/> via
/// <see cref="IServiceScopeFactory"/>. All writes (section runs + aggregate state + audit rows
/// synthesised by the repository) commit atomically via a single
/// <see cref="IUnitOfWork.SaveChangesAsync(CancellationToken)"/>.
///
/// Idempotency: if the aggregate is not in <see cref="MechanicAnalysisStatus.Draft"/> when the
/// executor fires (e.g., a prior run already moved it to InReview / Rejected), the method exits
/// without touching state. This covers retries triggered by
/// <see cref="Api.Services.IBackgroundTaskService"/> as well as concurrent operator actions.
/// </remarks>
internal sealed class MechanicAnalysisExecutor : IMechanicAnalysisExecutor
{
    // Mirrors the handler's budget. Kept in sync because the context bundle is the same shape
    // shipped to every section in M1.2 (M1.3 introduces per-section semantic retrieval).
    private const int MaxRetrievedCharacters = 240_000;

    // The six mechanic sections covered by M1.2. The pipeline fans out one LLM call per section.
    private static readonly IReadOnlyList<MechanicSection> AllSections = new[]
    {
        MechanicSection.Summary,
        MechanicSection.Mechanics,
        MechanicSection.Victory,
        MechanicSection.Resources,
        MechanicSection.Phases,
        MechanicSection.Faq,
        MechanicSection.Setup,
        MechanicSection.Components,
        MechanicSection.EndgameScoring
    };

    private readonly IMechanicAnalysisRepository _analysisRepository;
    private readonly MeepleAiDbContext _dbContext;
    private readonly IMechanicAnalysisPipeline _pipeline;
    private readonly IMechanicPromptProvider _promptProvider;
    private readonly ILlmCostCalculator _costCalculator;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MechanicAnalysisExecutor> _logger;

    public MechanicAnalysisExecutor(
        IMechanicAnalysisRepository analysisRepository,
        MeepleAiDbContext dbContext,
        IMechanicAnalysisPipeline pipeline,
        IMechanicPromptProvider promptProvider,
        ILlmCostCalculator costCalculator,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<MechanicAnalysisExecutor> logger)
    {
        _analysisRepository = analysisRepository ?? throw new ArgumentNullException(nameof(analysisRepository));
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _promptProvider = promptProvider ?? throw new ArgumentNullException(nameof(promptProvider));
        _costCalculator = costCalculator ?? throw new ArgumentNullException(nameof(costCalculator));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task ExecuteAsync(Guid analysisId, CancellationToken cancellationToken)
    {
        if (analysisId == Guid.Empty)
        {
            throw new ArgumentException("AnalysisId cannot be empty.", nameof(analysisId));
        }

        var analysis = await _analysisRepository
            .GetByIdWithClaimsAsync(analysisId, cancellationToken)
            .ConfigureAwait(false);

        if (analysis is null)
        {
            _logger.LogWarning(
                "Mechanic analysis {AnalysisId} not found when background executor fired; skipping.",
                analysisId);
            return;
        }

        if (analysis.Status != MechanicAnalysisStatus.Draft)
        {
            _logger.LogInformation(
                "Mechanic analysis {AnalysisId} is in status {Status}; executor exits idempotently.",
                analysisId, analysis.Status);
            return;
        }

        try
        {
            await RunPipelineAsync(analysis, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            // Cooperative cancellation: reload and auto-reject so the aggregate ends in a
            // terminal state rather than stuck in Draft. We swallow the exception on purpose
            // so the background task service sees a completed (not cancelled) run in its
            // telemetry and downstream notifications fire.
            _logger.LogWarning(
                ex,
                "Mechanic analysis {AnalysisId} execution cancelled; auto-rejecting to terminal state.",
                analysisId);
            await HandleCancellationAsync(analysisId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Mechanic analysis {AnalysisId} pipeline crashed unexpectedly; auto-rejecting.",
                analysisId);
            await HandleUnexpectedFailureAsync(analysisId, ex).ConfigureAwait(false);
        }
    }

    private async Task RunPipelineAsync(MechanicAnalysis analysis, CancellationToken cancellationToken)
    {
        var retrievalContext = await LoadRetrievalContextAsync(analysis.PdfDocumentId, cancellationToken)
            .ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(retrievalContext))
        {
            _logger.LogWarning(
                "Mechanic analysis {AnalysisId} aborted: PDF {PdfId} has no indexed chunks at execution time.",
                analysis.Id, analysis.PdfDocumentId);

            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
            analysis.AutoRejectFromDraft(
                MechanicAnalysis.AutoRejectionReasons.LlmGenerationFailed,
                actorId: null,
                utcNow);
            _analysisRepository.Update(analysis);
            await _unitOfWork.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            return;
        }

        // M1.2 ships the same rulebook bundle to every section. M1.3 will swap this for per-
        // section semantic retrieval.
        var contextBySection = AllSections.ToDictionary(s => s, _ => retrievalContext);

        // M1.3 (#525): pin the structured source chunk pool + page count for the guardrails
        // (T2 long-verbatim, T3 grounding, T4 page/substring). Same bundle per section in M1.3.
        var (sourceChunks, pdfPageCount) = await LoadSourcePoolAsync(analysis.PdfDocumentId, cancellationToken)
            .ConfigureAwait(false);
        var sourceChunksBySection = AllSections.ToDictionary(
            s => s, _ => sourceChunks);

        // #4164: prezzi dal catalogo modelli. Il pipeline li usa solo quando il risultato della
        // chiamata non porta il proprio costo; quello, a sua volta, viene dallo stesso listino.
        var (inputCostPerMillion, outputCostPerMillion) =
            await MechanicExtractorPricing.ResolveAsync(_costCalculator, analysis.Provider, analysis.ModelUsed, cancellationToken)
                .ConfigureAwait(false);

        var request = new MechanicPipelineRequest(
            AnalysisId: analysis.Id,
            SharedGameId: analysis.SharedGameId,
            PdfDocumentId: analysis.PdfDocumentId,
            PromptVersion: _promptProvider.PromptVersion,
            Sections: AllSections,
            RetrievedContextBySection: contextBySection,
            Provider: analysis.Provider,
            Model: analysis.ModelUsed,
            EffectiveCostCapUsd: analysis.CostCapUsd,
            InputCostPerMillionTokens: inputCostPerMillion,
            OutputCostPerMillionTokens: outputCostPerMillion)
        {
            SourceChunksBySection = sourceChunksBySection,
            PdfPageCount = pdfPageCount
        };

        var result = await _pipeline.RunAsync(request, cancellationToken).ConfigureAwait(false);

        // Persist section-run telemetry first. We do this regardless of outcome so operators
        // always have a trace row per section attempt (T6 auditability).
        if (result.SectionRuns.Count > 0)
        {
            await _dbContext.MechanicAnalysisSectionRuns
                .AddRangeAsync(result.SectionRuns, cancellationToken)
                .ConfigureAwait(false);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        if (result.Outcome == MechanicPipelineOutcome.Succeeded)
        {
            await ApplySuccessAsync(analysis, result, now).ConfigureAwait(false);
        }
        else
        {
            var recovery = ApplyAbort(analysis, result, now);
            if (recovery.PartialClaimCount > 0)
            {
                _logger.LogWarning(
                    "Mechanic analysis {AnalysisId} aborted ({Outcome}) but {ClaimCount} claim(s) survived parsing — checkpointing as PartiallyExtracted.",
                    analysis.Id, result.Outcome, recovery.PartialClaimCount);
            }
        }

        _analysisRepository.Update(analysis);

        // Use CancellationToken.None for the final commit: if the caller cancels after the LLM
        // has already run we still want the aggregate state (and section-run audit rows) to
        // reach disk so we don't lose the spend record.
        await _unitOfWork.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);

        _logger.LogInformation(
            "Mechanic analysis {AnalysisId} finished: outcome={Outcome}, status={Status}, claims={Claims}, tokens={Tokens}, cost={Cost:F4} USD.",
            analysis.Id, result.Outcome, analysis.Status, analysis.Claims.Count, result.TotalPromptTokens + result.TotalCompletionTokens, result.TotalCostUsd);
    }

    private async Task ApplySuccessAsync(MechanicAnalysis analysis, MechanicPipelineResult result, DateTime utcNow)
    {
        var parsed = MechanicOutputParser.Parse(analysis.Id, result.SectionOutputs);

        if (parsed.Count == 0)
        {
            _logger.LogWarning(
                "Mechanic analysis {AnalysisId} pipeline succeeded but parser produced no claims; auto-rejecting.",
                analysis.Id);
            analysis.RecordUsage(
                result.TotalPromptTokens + result.TotalCompletionTokens,
                result.TotalCostUsd);
            analysis.AutoRejectFromDraft(
                MechanicAnalysis.AutoRejectionReasons.ValidationFailedBeyondRetry,
                actorId: null,
                utcNow);
            return;
        }

        CorrelateValidations(parsed, result.SectionOutcomes);

        foreach (var claim in parsed)
        {
            analysis.AddClaim(claim);
        }

        analysis.RecordUsage(
            result.TotalPromptTokens + result.TotalCompletionTokens,
            result.TotalCostUsd);

        // Transition Draft → InReview. #5515, decisione D3: chi manda in revisione è la pipeline, quindi l'attore è NULL,
        // il sistema; prima si copiava CreatedBy. La revisione umana comincia dopo.
        analysis.SubmitForReview(actorId: null, utcNow);
        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <summary>
    /// Correlates the pipeline's per-section <see cref="MechanicRuleOutcome"/>s to individual
    /// claims by matching each violation's JSONPath against the claim's <see cref="MechanicClaim.SourceAnchor"/>
    /// (#2782 D4). This is what turns section-wide guardrail results into per-claim precision: a
    /// T2 (long-verbatim) failure on claim #1 in a Mechanics section must NOT also flag claim #0 as
    /// failing — siblings whose anchor doesn't match the violation path stay <c>pass</c> for that rule.
    /// </summary>
    /// <remarks>
    /// <c>internal static</c> so <c>MechanicAnalysisExecutorCorrelationTests</c> can exercise the
    /// correlation algorithm directly without standing up the full executor dependency graph.
    /// </remarks>
    internal static void CorrelateValidations(
        IReadOnlyList<MechanicClaim> claims,
        IReadOnlyDictionary<MechanicSection, IReadOnlyList<MechanicRuleOutcome>> sectionOutcomes)
    {
        foreach (var claim in claims)
        {
            if (!sectionOutcomes.TryGetValue(claim.Section, out var outcomes) || outcomes.Count == 0)
            {
                continue; // section had no captured outcomes (e.g. succeeded pre-anchor path) → leave empty
            }

            var perClaim = new List<MechanicClaimValidation>(outcomes.Count);
            foreach (var o in outcomes)
            {
                var outcome = o.Outcome;
                if (string.Equals(outcome, MechanicClaimValidationOutcomes.Fail, StringComparison.Ordinal))
                {
                    var hits = o.Violations.Any(v => MatchesAnchor(v.Path, claim.SourceAnchor));
                    outcome = hits ? MechanicClaimValidationOutcomes.Fail : MechanicClaimValidationOutcomes.Pass;
                }
                // #2811: attach THIS claim's own grounding cosine (keyed by its anchor) rather than
                // the section-wide min carried on o.Score — pass claims no longer render a misleading
                // sibling's low score; claims with no per-claim cosine get null.
                var claimScore = o.ClaimScores is not null
                    && o.ClaimScores.TryGetValue(claim.SourceAnchor, out var cs)
                    ? cs
                    : (double?)null;
                perClaim.Add(new MechanicClaimValidation(o.Rule, outcome,
                    string.Equals(outcome, MechanicClaimValidationOutcomes.Fail, StringComparison.Ordinal) ? o.Message : null, claimScore));
            }
            claim.AttachValidations(perClaim);
        }
    }

    /// <summary>
    /// True when <paramref name="violationPath"/> belongs to the claim rooted at <paramref name="anchor"/>
    /// — either the exact anchor (rare, whole-object violation) or a nested property/array-index
    /// path under it (e.g. anchor <c>$.mechanics[1]</c> matches <c>$.mechanics[1].description</c>
    /// and <c>$.mechanics[1].citations[0].quote</c>, but not <c>$.mechanics[10]...</c>).
    /// </summary>
    private static bool MatchesAnchor(string? violationPath, string anchor)
    {
        if (string.IsNullOrEmpty(violationPath) || string.IsNullOrEmpty(anchor))
        {
            return false;
        }

        return string.Equals(violationPath, anchor, StringComparison.Ordinal)
            || violationPath.StartsWith(anchor + ".", StringComparison.Ordinal)
            || violationPath.StartsWith(anchor + "[", StringComparison.Ordinal);
    }

    /// <summary>
    /// Applies a pipeline-aborted outcome to the aggregate. ADR-051 Sprint 2 relaxes the original
    /// all-or-nothing atomicity invariant: if the parser can recover at least one well-formed
    /// claim from the partial section outputs the abort produced, the aggregate transitions to
    /// <see cref="MechanicAnalysisStatus.PartiallyExtracted"/> with surviving claims attached,
    /// instead of <see cref="MechanicAnalysisStatus.Rejected"/> with everything discarded.
    /// </summary>
    /// <returns>
    /// A summary describing whether partial claims survived and how many. Used by the caller to
    /// log the recovery decision.
    /// </returns>
    /// <remarks>
    /// <see cref="MechanicAnalysis.RecordUsage(int, decimal)"/> must be called <i>before</i> the
    /// terminal transition because it requires the aggregate to still be in
    /// <see cref="MechanicAnalysisStatus.Draft"/>. Same for
    /// <see cref="MechanicAnalysis.AddClaim(MechanicClaim)"/>.
    /// </remarks>
    internal static MechanicAbortRecoverySummary ApplyAbort(
        MechanicAnalysis analysis,
        MechanicPipelineResult result,
        DateTime utcNow)
    {
        var reason = result.Outcome switch
        {
            MechanicPipelineOutcome.AbortedCostCap => MechanicAnalysis.AutoRejectionReasons.CostCapExceeded,
            MechanicPipelineOutcome.AbortedValidation => MechanicAnalysis.AutoRejectionReasons.ValidationFailedBeyondRetry,
            MechanicPipelineOutcome.AbortedLlmFailed => MechanicAnalysis.AutoRejectionReasons.LlmGenerationFailed,
            _ => MechanicAnalysis.AutoRejectionReasons.LlmGenerationFailed
        };

        // Attempt partial recovery: parse whatever sections did land before the abort and salvage
        // any well-formed claims. The parser is defensive — malformed JSON / missing citations are
        // dropped silently, so this is safe to call on partial output.
        var salvaged = result.SectionOutputs.Count > 0
            ? MechanicOutputParser.Parse(analysis.Id, result.SectionOutputs)
            : Array.Empty<MechanicClaim>();

        if (salvaged.Count > 0)
        {
            CorrelateValidations(salvaged, result.SectionOutcomes);

            foreach (var claim in salvaged)
            {
                analysis.AddClaim(claim);
            }

            analysis.RecordUsage(
                result.TotalPromptTokens + result.TotalCompletionTokens,
                result.TotalCostUsd);

            // #2494 AC-5: when the abort was a cost-cap breach (and we successfully salvaged
            // at least one section), raise the mid-stream overrun event for audit visibility.
            // Must run BEFORE MarkAsPartiallyExtracted because the aggregate may seal events
            // on terminal transitions.
            if (result.Outcome == MechanicPipelineOutcome.AbortedCostCap
                && result.TotalCostUsd > analysis.CostCapUsd)
            {
                analysis.RecordMidStreamCostCapOverrun(result.TotalCostUsd, actorId: null);
            }

            // #5515, decisione D3: una transizione del sistema non ha revisore né attore (NULL), invece del creatore.
            analysis.MarkAsPartiallyExtracted(reason, actorId: null, utcNow);

            return new MechanicAbortRecoverySummary(reason, salvaged.Count, IsPartialCheckpoint: true);
        }

        // Nothing parseable survived → preserve the original full-abort behaviour.
        analysis.RecordUsage(
            result.TotalPromptTokens + result.TotalCompletionTokens,
            result.TotalCostUsd);
        analysis.AutoRejectFromDraft(reason, actorId: null, utcNow);

        return new MechanicAbortRecoverySummary(reason, PartialClaimCount: 0, IsPartialCheckpoint: false);
    }

    internal readonly record struct MechanicAbortRecoverySummary(
        string Reason,
        int PartialClaimCount,
        bool IsPartialCheckpoint);

    private async Task HandleCancellationAsync(Guid analysisId)
    {
        try
        {
            // Clear any entities the pipeline may have staged on this scoped DbContext before the
            // cancellation fired (e.g. partial section runs added mid-pipeline). The cancellation
            // commit MUST only persist the aggregate's Rejected transition + its audit row — not
            // partial telemetry the pipeline hadn't yet decided to keep. The fresh detached
            // reload below (AsNoTracking via the repository) plus Update() reattaches only the
            // aggregate root.
            _dbContext.ChangeTracker.Clear();

            var analysis = await _analysisRepository
                .GetByIdWithClaimsAsync(analysisId, CancellationToken.None)
                .ConfigureAwait(false);

            if (analysis is null || analysis.Status != MechanicAnalysisStatus.Draft)
            {
                return;
            }

            analysis.AutoRejectFromDraft(
                MechanicAnalysis.AutoRejectionReasons.LlmGenerationFailed,
                actorId: null,
                _timeProvider.GetUtcNow().UtcDateTime);
            _analysisRepository.Update(analysis);
            await _unitOfWork.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Mechanic analysis {AnalysisId} could not be auto-rejected after cancellation.",
                analysisId);
        }
    }

    private async Task HandleUnexpectedFailureAsync(Guid analysisId, Exception originalException)
    {
        var rejectionReason = ClassifyUnexpectedFailureReason(originalException);

        try
        {
            // Same rationale as HandleCancellationAsync: a pipeline crash may leave half-staged
            // entities on the scoped DbContext. Clear before the rejection commit so we only
            // persist the terminal aggregate transition + its audit row.
            _dbContext.ChangeTracker.Clear();

            var analysis = await _analysisRepository
                .GetByIdWithClaimsAsync(analysisId, CancellationToken.None)
                .ConfigureAwait(false);

            if (analysis is null || analysis.Status != MechanicAnalysisStatus.Draft)
            {
                return;
            }

            analysis.AutoRejectFromDraft(
                rejectionReason,
                actorId: null,
                _timeProvider.GetUtcNow().UtcDateTime);
            _analysisRepository.Update(analysis);
            await _unitOfWork.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception cleanupEx)
        {
            _logger.LogError(
                cleanupEx,
                "Mechanic analysis {AnalysisId} failed to transition to Rejected after pipeline crash. " +
                "Intended rejection reason: {RejectionReason}. Original exception: {OriginalExceptionType} - {OriginalMessage}",
                analysisId,
                rejectionReason,
                originalException.GetType().FullName,
                originalException.Message);
        }
    }

    /// <summary>
    /// Classifies an unexpected exception escaping the pipeline into the appropriate
    /// <see cref="MechanicAnalysis.AutoRejectionReasons"/> value. Issue #597.
    /// </summary>
    /// <remarks>
    /// The <see cref="MechanicAnalysisPipeline"/> never throws on LLM errors — those are
    /// surfaced as <c>MechanicPipelineOutcome.AbortedLlmFailed</c> via the result envelope. So
    /// any exception caught at the executor's outer boundary is, by definition, a non-LLM
    /// failure (DB transient, OOM, network bug, validation crash, etc.) and maps to
    /// <see cref="MechanicAnalysis.AutoRejectionReasons.PipelineCrashed"/>.
    /// <para>
    /// Static + internal so unit tests can pin the mapping without needing the full executor
    /// dependency graph (DbContext, repositories, pipeline).
    /// </para>
    /// </remarks>
    internal static string ClassifyUnexpectedFailureReason(Exception originalException)
    {
        ArgumentNullException.ThrowIfNull(originalException);
        return MechanicAnalysis.AutoRejectionReasons.PipelineCrashed;
    }

    private async Task<string> LoadRetrievalContextAsync(Guid pdfDocumentId, CancellationToken cancellationToken)
    {
        var chunks = await _dbContext.TextChunks
            .AsNoTracking()
            .Where(c => c.PdfDocumentId == pdfDocumentId)
            .OrderBy(c => c.ChunkIndex)
            .Select(c => new { c.ChunkIndex, c.PageNumber, c.Content })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (chunks.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var chunk in chunks)
        {
            var header = chunk.PageNumber.HasValue
                ? $"[chunk #{chunk.ChunkIndex} · page {chunk.PageNumber}]"
                : $"[chunk #{chunk.ChunkIndex}]";

            if (builder.Length + header.Length + chunk.Content.Length + 8 > MaxRetrievedCharacters)
            {
                break;
            }

            if (builder.Length > 0)
            {
                builder.Append("\n\n---\n\n");
            }

            builder.Append(header).Append('\n').Append(chunk.Content);
        }

        return builder.ToString();
    }

    /// <summary>
    /// M1.3 (#525): loads the structured source chunk pool (with page numbers + chunk ids) and the
    /// PDF page count, pinned for the analysis run so the guardrails (T2/T3/T4) validate against the
    /// same snapshot the LLM saw.
    /// </summary>
    private async Task<(IReadOnlyList<MechanicSourceChunk> Chunks, int? PageCount)> LoadSourcePoolAsync(
        Guid pdfDocumentId, CancellationToken cancellationToken)
    {
        var chunks = await _dbContext.TextChunks
            .AsNoTracking()
            .Where(c => c.PdfDocumentId == pdfDocumentId)
            .OrderBy(c => c.ChunkIndex)
            .Select(c => new MechanicSourceChunk(c.ChunkIndex, c.PageNumber, c.Id, c.Content))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var pageCount = await _dbContext.PdfDocuments
            .AsNoTracking()
            .Where(p => p.Id == pdfDocumentId)
            .Select(p => p.PageCount)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return (chunks, pageCount);
    }
}
