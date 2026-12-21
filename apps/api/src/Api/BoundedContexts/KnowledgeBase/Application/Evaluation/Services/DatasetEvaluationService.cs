using System.Diagnostics;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Enums;
using Api.BoundedContexts.KnowledgeBase.Domain.Evaluation;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Services;
using Microsoft.Extensions.Logging;
// Api.Models also declares an EvaluationMetrics; pin only the two wire types we need to avoid ambiguity.
using Snippet = Api.Models.Snippet;
using QaResponse = Api.Models.QaResponse;
using Api.SharedKernel.Domain.ValueObjects;

namespace Api.BoundedContexts.KnowledgeBase.Application.Evaluation.Services;

/// <summary>
/// Implementation of dataset evaluation service with standard retrieval metrics.
/// Provides Recall@K, nDCG@K, MRR calculations as defined in ADR-016.
/// Named DatasetEvaluationService to avoid conflict with Api.Services.RagEvaluationService.
/// </summary>
internal sealed class DatasetEvaluationService : IDatasetEvaluationService
{
    private readonly IRagService _ragService;
    private readonly IRagPromptAssemblyService _ragPromptService;
    private readonly ILlmService _llmService;
    private readonly InlineCitationMatcherService _citationMatcher;
    private readonly ICitationValidationService _citationValidation;
    private readonly ILogger<DatasetEvaluationService> _logger;

    public DatasetEvaluationService(
        IRagService ragService,
        IRagPromptAssemblyService ragPromptService,
        ILlmService llmService,
        InlineCitationMatcherService citationMatcher,
        ICitationValidationService citationValidation,
        ILogger<DatasetEvaluationService> logger)
    {
        _ragService = ragService ?? throw new ArgumentNullException(nameof(ragService));
        _ragPromptService = ragPromptService ?? throw new ArgumentNullException(nameof(ragPromptService));
        _llmService = llmService ?? throw new ArgumentNullException(nameof(llmService));
        _citationMatcher = citationMatcher ?? throw new ArgumentNullException(nameof(citationMatcher));
        _citationValidation = citationValidation ?? throw new ArgumentNullException(nameof(citationValidation));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public async Task<EvaluationResult> EvaluateDatasetAsync(
        EvaluationDataset dataset,
        EvaluationOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(options);

        var startedAt = DateTime.UtcNow;
        var sampleResults = new List<EvaluationSampleResult>();

        var samplesToEvaluate = options.MaxSamples.HasValue
            ? dataset.Samples.Take(options.MaxSamples.Value).ToList()
            : dataset.Samples.ToList();

        _logger.LogInformation(
            "Starting evaluation of {SampleCount} samples from dataset '{DatasetName}' with configuration '{Configuration}'",
            samplesToEvaluate.Count,
            dataset.Name,
            options.Configuration);

        foreach (var sample in samplesToEvaluate)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("Evaluation cancelled after {CompletedCount} samples", sampleResults.Count);
                break;
            }

            var result = await EvaluateSampleAsync(sample, options, cancellationToken).ConfigureAwait(false);
            sampleResults.Add(result);

            if (sampleResults.Count % 10 == 0)
            {
                _logger.LogDebug(
                    "Evaluated {CompletedCount}/{TotalCount} samples",
                    sampleResults.Count,
                    samplesToEvaluate.Count);
            }
        }

        var completedAt = DateTime.UtcNow;
        var evaluationResult = EvaluationResult.Create(
            datasetName: dataset.Name,
            configuration: options.Configuration,
            startedAt: startedAt,
            completedAt: completedAt,
            sampleResults: sampleResults
        );

        _logger.LogInformation(
            "Evaluation completed: Recall@5={Recall5:F2}, Recall@10={Recall10:F2}, nDCG@10={Ndcg:F2}, MRR={Mrr:F2}, P95={P95:F0}ms",
            evaluationResult.Metrics.RecallAt5,
            evaluationResult.Metrics.RecallAt10,
            evaluationResult.Metrics.NdcgAt10,
            evaluationResult.Metrics.Mrr,
            evaluationResult.Metrics.P95LatencyMs);

        return evaluationResult;
    }

    /// <inheritdoc/>
    public async Task<EvaluationSampleResult> EvaluateSampleAsync(
        EvaluationSample sample,
        EvaluationOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sample);

        var stopwatch = Stopwatch.StartNew();

        try
        {
            // Retrieval. Two paths, selected by options.GroundedEnhancements (#3390 Step 1):
            //  - non-null → the SAME grounded seam the in-session live path uses (AssemblePromptAsync)
            //    under RetrievalPolicy.LiveSessionWith(set), so enhancements are actually exercised and
            //    the eval can measure them (closes the #3475-class wrong-path gap).
            //  - null → legacy AskWithHybridSearchAsync (backward-compatible; preserves #3477 baseline).
            //    bypassCache: true so each run measures fresh retrieval, not a possibly-stale cache.
            var ragResponse = options.GroundedEnhancements is { } groundedEnhancements
                ? await RunGroundedRetrievalAsync(sample, groundedEnhancements, cancellationToken).ConfigureAwait(false)
                : await _ragService.AskWithHybridSearchAsync(
                    sample.GameId ?? "",
                    sample.Question,
                    SearchMode.Hybrid,
                    language: null,
                    bypassCache: true,
                    cancellationToken).ConfigureAwait(false);

            stopwatch.Stop();

            // Extract retrieved chunk IDs from snippets
            var retrievedChunkIds = ragResponse.snippets?
                .Select(s => s.source ?? "")
                .Where(id => !string.IsNullOrEmpty(id))
                .ToList() ?? [];

            // Calculate retrieval metrics
            var relevantChunkIds = sample.RelevantChunkIds.ToList();
            var mrr = CalculateMrr(retrievedChunkIds, relevantChunkIds);
            var hitAt5 = HasHitAtK(retrievedChunkIds, relevantChunkIds, 5);
            var hitAt10 = HasHitAtK(retrievedChunkIds, relevantChunkIds, 10);
            var (dcg, idealDcg) = CalculateDcgComponents(retrievedChunkIds, relevantChunkIds, 10);

            // Calculate answer correctness using keyword/word-overlap matching (deterministic, CI-stable;
            // NOT an LLM-as-judge despite historical naming).
            var answerCorrectness = CalculateAnswerCorrectness(
                sample.ExpectedAnswer,
                ragResponse.answer ?? "",
                sample.ExpectedKeywords);

            // Citation accuracy (#3467): page-level, stable across corpus re-index. The pages the answer
            // actually cites come from InlineCitationMatcherService (phrases in the answer grounded to
            // snippets), compared to the sample's ExpectedCitations per its match policy. Structural
            // validity is a separate trust floor (well-formed PDF:guid + existing doc + page in range).
            var snippets = ragResponse.snippets ?? [];
            var inlineMatches = _citationMatcher.Match(ragResponse.answer ?? string.Empty, snippets);
            // #4819: a citation without a page cannot satisfy a page the dataset expects.
            var actualCitationPages = inlineMatches
                .Select(m => m.PageNumber)
                .OfType<int>()
                .Distinct()
                .OrderBy(p => p)
                .ToList();
            bool? citationMatched = sample.ExpectedCitations?.IsSatisfiedBy(actualCitationPages);
            var expectedCitationPages = sample.ExpectedCitations?.PrimaryPages.ToList() ?? [];

            var citationValidation = await _citationValidation
                .ValidateCitationsAsync(snippets, sample.GameId ?? string.Empty, cancellationToken)
                .ConfigureAwait(false);

            return new EvaluationSampleResult
            {
                SampleId = sample.Id,
                Question = sample.Question,
                ExpectedAnswer = sample.ExpectedAnswer,
                GeneratedAnswer = ragResponse.answer,
                RetrievedChunkIds = retrievedChunkIds,
                RelevantChunkIds = relevantChunkIds,
                ReciprocalRank = mrr,
                HitAt5 = hitAt5,
                HitAt10 = hitAt10,
                DcgAt10 = dcg,
                IdealDcgAt10 = idealDcg,
                AnswerCorrectness = answerCorrectness,
                ActualCitationPages = actualCitationPages,
                ExpectedCitationPages = expectedCitationPages,
                CitationMatched = citationMatched,
                CitationStructuralValidity = citationValidation.ValidationAccuracy,
                LatencyMs = stopwatch.Elapsed.TotalMilliseconds,
                Confidence = ragResponse.confidence ?? 0.0
            };
        }
#pragma warning disable CA1031 // Do not catch general exception types
#pragma warning disable S125 // Sections of code should not be commented out
        // BACKGROUND SERVICE: BACKGROUND TASK PATTERN - Dataset evaluation error isolation
        // Background tasks must not throw exceptions (would terminate evaluation batch).
        // Errors logged for monitoring; failed samples recorded with error state for analysis.
#pragma warning restore S125
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogWarning(ex, "Failed to evaluate sample {SampleId}: {Error}", sample.Id, ex.Message);

            return new EvaluationSampleResult
            {
                SampleId = sample.Id,
                Question = sample.Question,
                ExpectedAnswer = sample.ExpectedAnswer,
                GeneratedAnswer = null,
                RetrievedChunkIds = [],
                RelevantChunkIds = sample.RelevantChunkIds,
                ReciprocalRank = 0.0,
                HitAt5 = false,
                HitAt10 = false,
                DcgAt10 = 0.0,
                IdealDcgAt10 = 0.0,
                AnswerCorrectness = 0.0,
                LatencyMs = stopwatch.Elapsed.TotalMilliseconds,
                Confidence = 0.0,
                ErrorMessage = ex.Message
            };
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// #3390 Slice 4 Step 1: retrieval through the SAME grounded seam the in-session live path uses
    /// (<c>AssemblePromptAsync</c>), under <c>RetrievalPolicy.LiveSessionWith(enhancements)</c>, then
    /// generation. Produces a <see cref="QaResponse"/> whose <c>snippets</c> have the identical shape
    /// <c>AskWithHybridSearchAsync</c> emits (<c>source = "PDF:{documentId}"</c>, <c>page</c>), so the
    /// downstream metrics are unchanged — only the retrieval PATH changes, which is the whole point:
    /// enhancements now affect the measured numbers.
    /// </summary>
    private async Task<QaResponse> RunGroundedRetrievalAsync(
        EvaluationSample sample,
        RagEnhancement enhancements,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(sample.GameId, out var gameGuid))
        {
            // The grounded seam needs a UUID GameId; the golden set is UUID-resolved. A slug here is a
            // data error — surface it (the caller's catch records a failed sample, not a silent zero).
            throw new InvalidOperationException(
                $"Grounded eval requires a UUID GameId; sample '{sample.Id}' has '{sample.GameId}'.");
        }

        var assembled = await _ragPromptService.AssemblePromptAsync(
            agentTypology: "tutor",
            gameTitle: string.Empty,
            gameState: null,
            userQuestion: sample.Question,
            gameId: gameGuid,
            chatThread: null,
            userTier: null,
            agentLanguage: "en",
            viewer: PdfViewer.PublicOnly, // #5281: an evaluation, nobody asking — the public PDFs only
            ct: cancellationToken,
            retrievalPolicy: RetrievalPolicy.LiveSessionWith(enhancements)).ConfigureAwait(false);

        // #4166: una valutazione spende dalla quota delle valutazioni, non dal budget delle risposte.
        var completion = await _llmService.GenerateCompletionAsync(
            assembled.SystemPrompt, assembled.UserPrompt, RequestSource.Evaluation, cancellationToken)
            .ConfigureAwait(false);

        // Una chiamata che il gateway non ha fatto partire non è una risposta vuota: valutata, darebbe
        // metriche a zero indistinguibili da un peggioramento. Il catch del chiamante registra il
        // campione come fallito, con il motivo.
        if (completion.Metadata.TryGetValue("error_code", out var refusal))
        {
            throw new Api.Middleware.Exceptions.LlmCallRefusedException(refusal, completion.ErrorMessage ?? refusal);
        }

        var answer = completion.Success ? completion.Response : string.Empty;

        // Map ChunkCitation → Snippet with the same shape the hybrid path emits (source "PDF:{guid}",
        // page). Metrics read only source/page from snippets + the answer text; text is used solely by
        // the inline citation matcher.
        var snippets = assembled.Citations
            .Select(c => new Snippet(
                c.FullText ?? c.SnippetPreview,
                $"PDF:{c.DocumentId}",
                c.PageNumber,
                0,
                c.RelevanceScore))
            .ToList();

        var confidence = RagPromptAssemblyService.ComputeConfidence(assembled.Citations, answer);
        return new QaResponse(answer, snippets, confidence: confidence);
    }

    /// <inheritdoc/>
    public EvaluationMetrics ComputeMetrics(IReadOnlyList<EvaluationSampleResult> sampleResults)
    {
        return EvaluationMetrics.Compute(sampleResults);
    }

    /// <inheritdoc/>
    public double CalculateRecallAtK(IReadOnlyList<string> retrievedChunkIds, IReadOnlyList<string> relevantChunkIds, int k)
    {
        if (relevantChunkIds.Count == 0)
        {
            return 1.0; // No relevant docs = perfect recall by definition
        }

        var topK = retrievedChunkIds.Take(k).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var relevantSet = relevantChunkIds.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Use Intersect with explicit comparer for case-insensitive matching
        var hits = topK.Intersect(relevantSet, StringComparer.OrdinalIgnoreCase).Count();
        return (double)hits / relevantChunkIds.Count;
    }

    /// <inheritdoc/>
    public double CalculateNdcgAtK(IReadOnlyList<string> retrievedChunkIds, IReadOnlyList<string> relevantChunkIds, int k)
    {
        var (dcg, idealDcg) = CalculateDcgComponents(retrievedChunkIds, relevantChunkIds, k);
        return idealDcg > 0 ? dcg / idealDcg : 0.0;
    }

    /// <inheritdoc/>
    public double CalculateMrr(IReadOnlyList<string> retrievedChunkIds, IReadOnlyList<string> relevantChunkIds)
    {
        if (relevantChunkIds.Count == 0)
        {
            return 1.0; // No relevant docs = perfect MRR by definition
        }

        var relevantSet = relevantChunkIds.ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < retrievedChunkIds.Count; i++)
        {
            if (relevantSet.Contains(retrievedChunkIds[i]))
            {
                return 1.0 / (i + 1);
            }
        }

        return 0.0; // No relevant document found
    }


    private static bool HasHitAtK(IReadOnlyList<string> retrievedChunkIds, IReadOnlyList<string> relevantChunkIds, int k)
    {
        var topK = retrievedChunkIds.Take(k);
        var relevantSet = relevantChunkIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return topK.Any(id => relevantSet.Contains(id));
    }

    private static (double Dcg, double IdealDcg) CalculateDcgComponents(IReadOnlyList<string> retrievedChunkIds, IReadOnlyList<string> relevantChunkIds, int k)
    {
        var dcg = 0.0;
        var relevantSet = relevantChunkIds.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Calculate DCG
        for (var i = 0; i < Math.Min(retrievedChunkIds.Count, k); i++)
        {
            if (relevantSet.Contains(retrievedChunkIds[i]))
            {
                var relevance = 1.0; // Binary relevance
                dcg += (Math.Pow(2, relevance) - 1) / Math.Log2(i + 2);
            }
        }

        // Calculate IDCG (Ideal DCG)
        var idealDcg = 0.0;
        for (var i = 0; i < Math.Min(relevantChunkIds.Count, k); i++)
        {
            var relevance = 1.0;
            idealDcg += (Math.Pow(2, relevance) - 1) / Math.Log2(i + 2);
        }

        return (dcg, idealDcg);
    }

    /// <summary>
    /// Deterministic answer-correctness heuristic: expected-keyword hit rate when keywords are provided,
    /// else containment / word-overlap between expected and generated answers. This is intentionally NOT
    /// an LLM-as-judge — it is kept keyword-based so scores are deterministic and CI-stable (a real
    /// LLM-judge is explicitly out of scope, YAGNI).
    /// </summary>
    private static double CalculateAnswerCorrectness(
        string expectedAnswer,
        string generatedAnswer,
        IReadOnlyList<string> expectedKeywords)
    {
        if (string.IsNullOrWhiteSpace(generatedAnswer))
        {
            return 0.0;
        }

        var normalizedExpected = expectedAnswer.ToLowerInvariant();
        var normalizedGenerated = generatedAnswer.ToLowerInvariant();

        // If keywords are provided, use keyword matching
        if (expectedKeywords.Count > 0)
        {
            var matchCount = expectedKeywords.Count(kw =>
                generatedAnswer.Contains(kw, StringComparison.InvariantCultureIgnoreCase));
            return (double)matchCount / expectedKeywords.Count;
        }

        // Otherwise, use simple containment check
        if (normalizedGenerated.Contains(normalizedExpected) ||
            normalizedExpected.Contains(normalizedGenerated))
        {
            return 1.0;
        }

        // Use word overlap as fallback
        var expectedWords = normalizedExpected.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var generatedWords = normalizedGenerated.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (expectedWords.Count == 0)
        {
            return 0.0;
        }

        var overlap = expectedWords.Intersect(generatedWords, StringComparer.Ordinal).Count();
        return (double)overlap / expectedWords.Count;
    }
}
