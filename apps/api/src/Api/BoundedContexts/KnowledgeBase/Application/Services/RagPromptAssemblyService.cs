using System.Globalization;
using System.Text;
using System.Text.Json;
using Api.BoundedContexts.KnowledgeBase.Application.Models;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Enums;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Enhancements;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Reranking;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Models;
using Api.Observability;
using Api.Services;
using Api.SharedKernel.Domain.Enums;
using Api.SharedKernel.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.KnowledgeBase.Application.Services;

/// <summary>
/// Orchestrates the full RAG prompt assembly pipeline.
/// Phase 0: embedding → pgvector search → prompt assembly.
/// Phase 1: + reranking, query expansion, enhanced confidence scoring.
/// Phase 2: + chain-of-thought, sentence window, hybrid search (vector + FTS).
/// </summary>
internal sealed class RagPromptAssemblyService : IRagPromptAssemblyService
{
    private readonly IEmbeddingService _embeddingService;
    private readonly IEmbeddingRepository _embeddingRepository;
    private readonly ICrossEncoderReranker _reranker;
    private readonly ILlmService _llmService;
    private readonly ITextChunkSearchService _textSearch;
    private readonly IExpansionGameResolver _expansionResolver;
    private readonly IRagEnhancementService _ragEnhancementService;
    private readonly IQueryComplexityClassifier _complexityClassifier;
    private readonly IRetrievalRelevanceEvaluator _relevanceEvaluator;
    private readonly IQueryExpander _queryExpander;
    private readonly IGraphRetrievalService _graphRetrievalService;
    private readonly ILogger<RagPromptAssemblyService> _logger;

    // Issue #5588: Expansion priority boost factor
    internal const float ExpansionBoostFactor = 1.3f;

    // Chat history thresholds
    private const int HistoryThreshold = 10;
    internal const int RecentMessageCount = 5;

    // Confidence scoring
    private const float HighScoreThreshold = 0.8f;
    private const float ConfidencePenalty = 0.1f;
    private static readonly string[] HedgeWords = [
        "forse", "probabilmente", "non sono sicuro", "potrebbe essere",
        "i'm not sure", "i think", "maybe", "perhaps", "possibly",
        "not certain", "it might", "it could"
    ];

    // Hybrid search (RRF)
    private const int RrfK = 60;    // Standard RRF constant

    // Query expansion
    private const string QueryExpansionSystemPrompt =
        "You are a query expansion assistant for board game documentation search. " +
        "Given a user question, generate 2-3 alternative phrasings that might match game rules documentation. " +
        "Return ONLY a JSON array of strings, no other text. Example: [\"alt1\", \"alt2\"]";

    public RagPromptAssemblyService(
        IEmbeddingService embeddingService,
        IEmbeddingRepository embeddingRepository,
        ICrossEncoderReranker reranker,
        ILlmService llmService,
        ITextChunkSearchService textSearch,
        IExpansionGameResolver expansionResolver,
        IRagEnhancementService ragEnhancementService,
        IQueryComplexityClassifier complexityClassifier,
        IRetrievalRelevanceEvaluator relevanceEvaluator,
        IQueryExpander queryExpander,
        IGraphRetrievalService graphRetrievalService,
        ILogger<RagPromptAssemblyService> logger)
    {
        _embeddingService = embeddingService ?? throw new ArgumentNullException(nameof(embeddingService));
        _embeddingRepository = embeddingRepository ?? throw new ArgumentNullException(nameof(embeddingRepository));
        _reranker = reranker ?? throw new ArgumentNullException(nameof(reranker));
        _llmService = llmService ?? throw new ArgumentNullException(nameof(llmService));
        _textSearch = textSearch ?? throw new ArgumentNullException(nameof(textSearch));
        _expansionResolver = expansionResolver ?? throw new ArgumentNullException(nameof(expansionResolver));
        _ragEnhancementService = ragEnhancementService ?? throw new ArgumentNullException(nameof(ragEnhancementService));
        _complexityClassifier = complexityClassifier ?? throw new ArgumentNullException(nameof(complexityClassifier));
        _relevanceEvaluator = relevanceEvaluator ?? throw new ArgumentNullException(nameof(relevanceEvaluator));
        _queryExpander = queryExpander ?? throw new ArgumentNullException(nameof(queryExpander));
        _graphRetrievalService = graphRetrievalService ?? throw new ArgumentNullException(nameof(graphRetrievalService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<AssembledPrompt> AssemblePromptAsync(
        string agentTypology,
        string gameTitle,
        GameState? gameState,
        string userQuestion,
        Guid gameId,
        ChatThread? chatThread,
        UserTier? userTier,
        string agentLanguage,
        PdfViewer viewer,
        CancellationToken ct,
        IRagDebugEventCollector? debugCollector = null,
        RetrievalProfile? profileOverride = null,
        RetrievalPolicy? retrievalPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(agentTypology);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(gameTitle);
        ArgumentNullException.ThrowIfNull(userQuestion);
        ArgumentNullException.ThrowIfNull(agentLanguage);

        // Step 0: Resolve expansion game IDs once (Issue #5588)
        var expansionGameIds = await _expansionResolver
            .GetExpansionGameIdsAsync(gameId, ct).ConfigureAwait(false);
        var hasExpansions = expansionGameIds.Count > 0;

        // Step 1: Retrieve RAG context (includes expansion boost), passing pre-resolved expansion IDs
        var (ragContext, citations, retrievalFailed) = await RetrieveRagContextAsync(userQuestion, gameId, expansionGameIds, userTier, viewer, ct, debugCollector, profileOverride, retrievalPolicy).ConfigureAwait(false);

        // Step 2: Build system prompt (persona + RAG chunks + expansion priority + copyright instruction)
        var hasProtectedCitations = citations.Any(c => c.CopyrightTier == CopyrightTier.Protected);

        MeepleAiMetrics.CopyrightInstructionInjected.Add(1,
            new KeyValuePair<string, object?>("has_protected", hasProtectedCitations),
            new KeyValuePair<string, object?>("agent_language", agentLanguage));

        var systemPrompt = BuildSystemPrompt(agentTypology, gameTitle, gameState, ragContext, hasExpansions, hasProtectedCitations, agentLanguage);

        // Step 3: Build user prompt (chat history + current question)
        var userPrompt = BuildUserPrompt(userQuestion, chatThread);

        // Step 4: Estimate tokens
        var estimatedTokens = EstimateTokens(systemPrompt) + EstimateTokens(userPrompt);

        // Context window usage debug event
        var modelContextLimit = 4096; // Default, could be made configurable
        var activeMessageCount = chatThread?.Messages.Count(m => !m.IsDeleted && !m.IsInvalidated);
        var historyCompressed = activeMessageCount > HistoryThreshold;
        debugCollector?.Add(StreamingEventType.DebugContextWindow,
            new DebugContextWindowData(
                SystemPromptTokens: EstimateTokens(systemPrompt),
                UserPromptTokens: EstimateTokens(userPrompt),
                TotalEstimatedTokens: estimatedTokens,
                ModelContextLimit: modelContextLimit,
                UsagePercentage: Math.Round((double)estimatedTokens / modelContextLimit * 100, 1),
                HistoryCompressed: historyCompressed,
                OriginalMessageCount: activeMessageCount,
                IncludedMessageCount: activeMessageCount != null
                    ? Math.Min(activeMessageCount.Value, HistoryThreshold) +
                      (historyCompressed ? RecentMessageCount : 0)
                    : null,
                CompressionReason: historyCompressed
                    ? $"History compressed: {activeMessageCount} messages → summary + last {RecentMessageCount}"
                    : null));

        _logger.LogInformation(
            "Assembled prompt: {AgentType} for {Game}, {ChunkCount} RAG chunks, {HistoryCount} history messages, ~{Tokens} tokens",
            agentTypology, gameTitle, citations.Count,
            activeMessageCount ?? 0,
            estimatedTokens);

        return new AssembledPrompt(systemPrompt, userPrompt, citations, estimatedTokens, retrievalFailed);
    }

    /// <returns>
    /// The context and the citations; <c>retrievalFailed</c> (#4751) is true when the retrieval stopped on an
    /// error — the embedding of the primary query failed, or the retrieval as a whole threw — and false when it
    /// ran to the end, even with no result. A stage with a fallback of its own (hybrid search, rerank, sentence
    /// window) degrades without setting it. A failure and an empty result both return an empty context: only
    /// this flag tells them apart.
    /// </returns>
    private async Task<(string ragContext, List<ChunkCitation> citations, bool retrievalFailed)> RetrieveRagContextAsync(
        string userQuestion, Guid gameId, IReadOnlyList<Guid> expansionGameIds, UserTier? userTier, PdfViewer viewer, CancellationToken ct,
        IRagDebugEventCollector? debugCollector = null,
        RetrievalProfile? profileOverride = null,
        RetrievalPolicy? retrievalPolicy = null)
    {
        var citations = new List<ChunkCitation>();

        try
        {
            // === ADAPTIVE RAG ===
            // #3389: an explicit RetrievalPolicy decouples the base profile AND the enhancement gating
            // from the user tier. A null policy preserves legacy behaviour (Default profile, enhancements
            // gated only by tier presence). The in-session live path passes RetrievalPolicy.LiveSession so
            // a null tier no longer silently means "Default profile + all enhancements off": the profile is
            // an explicit named choice and enhancements are explicitly gated off (wiring deferred to #3390).
            var profile = retrievalPolicy?.BaseProfile ?? RetrievalProfile.Default;
            var activeEnhancements = RagEnhancement.None;
            if (retrievalPolicy?.EnabledEnhancements is { } explicitEnhancements)
            {
                // #3390 Slice 4 (D1): explicit, tier-independent enhancement set. Used directly — the live
                // path resolves enhancements from the global rag.enhancement.* flags at the boundary, not
                // from the user's tier (grounding is a correctness property, not a tier perk).
                activeEnhancements = explicitEnhancements;
            }
            else if ((retrievalPolicy?.EnhancementsEnabled ?? true) && userTier != null)
            {
                // Legacy: enhancements gated by tier presence (classic QA paths, admin debug).
                activeEnhancements = await _ragEnhancementService
                    .GetActiveEnhancementsAsync(userTier, ct).ConfigureAwait(false);
            }

            foreach (var flag in activeEnhancements.GetIndividualFlags())
            {
                MeepleAiMetrics.RagEnhancementActivations.Add(1,
                    new KeyValuePair<string, object?>("enhancement", flag.ToString()));
            }

            if (activeEnhancements.HasFlag(RagEnhancement.AdaptiveRouting))
            {
                var complexity = await _complexityClassifier.ClassifyAsync(userQuestion, ct).ConfigureAwait(false);
                _logger.LogInformation("Adaptive RAG: {Level} (confidence: {Confidence:F2})",
                    complexity.Level, complexity.Confidence);

                // Resolve dynamic retrieval profile from complexity × tier
                profile = RetrievalProfileResolver.Resolve(complexity, MapToLlmUserTier(userTier));
                _logger.LogInformation("Retrieval profile: TopK={TopK}, MinScore={MinScore:F2}, FtsTopK={FtsTopK} (complexity={Level}, tier={Tier})",
                    profile.TopK, profile.MinScore, profile.FtsTopK, complexity.Level, userTier?.Value ?? "anonymous");

                MeepleAiMetrics.RagAdaptiveRoutingDecisions.Add(1,
                    new KeyValuePair<string, object?>("level", complexity.Level.ToString()),
                    new KeyValuePair<string, object?>("skipped_retrieval", (!complexity.RequiresRetrieval).ToString()),
                    new KeyValuePair<string, object?>("topk", profile.TopK.ToString(CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, object?>("min_score", profile.MinScore.ToString("F2", CultureInfo.InvariantCulture)));

                debugCollector?.Add(StreamingEventType.DebugAdaptiveRouting,
                    new DebugAdaptiveRoutingData(
                        ComplexityLevel: complexity.Level.ToString(),
                        Confidence: complexity.Confidence,
                        Reason: complexity.Reason,
                        SkippedRetrieval: !complexity.RequiresRetrieval));

                if (!complexity.RequiresRetrieval)
                {
                    _logger.LogInformation("Adaptive RAG: skipping retrieval for simple query");
                    return (string.Empty, citations, false);
                }
            }

            // Apply debug override if provided (Issue #461)
            if (profileOverride != null)
            {
                _logger.LogInformation(
                    "Retrieval profile overridden: TopK={TopK}, MinScore={MinScore:F2} (was TopK={OrigTopK}, MinScore={OrigMinScore:F2})",
                    profileOverride.TopK, profileOverride.MinScore, profile.TopK, profile.MinScore);
                profile = profileOverride;
            }

            // === RAG-FUSION or standard query expansion ===
            List<string> queries;
            if (activeEnhancements.HasFlag(RagEnhancement.RagFusionQueries))
            {
                var fusionStopwatch = System.Diagnostics.Stopwatch.StartNew();
                queries = await _queryExpander.ExpandAsync(userQuestion, ct).ConfigureAwait(false);
                fusionStopwatch.Stop();
                MeepleAiMetrics.RagFusionQueryCount.Record(queries.Count);
                _logger.LogInformation("RAG-Fusion: expanded to {Count} query variants", queries.Count);

                if (queries.Count > 1)
                {
                    debugCollector?.Add(StreamingEventType.DebugRagFusion,
                        new DebugRagFusionData(
                            QueryVariantCount: queries.Count,
                            Queries: queries,
                            DurationMs: fusionStopwatch.Elapsed.TotalMilliseconds));
                }
            }
            else
            {
                queries = await ExpandQueryAsync(userQuestion, ct).ConfigureAwait(false);
            }

            // Step 2: Generate query embeddings and run pgvector semantic search.
            // Issue #2705: this branch was dropped in commit 5d00be387 (#504), which left the
            // retrieval FTS-only. FTS-only RRF scores are capped at NormalizeRrfScore(1/61) ≈ 0.49,
            // below the 0.55 MinScore, so filteredChunks was ALWAYS empty and the agent answered
            // "non sono certo" regardless of the question. Restoring the semantic branch feeds real
            // cosine similarities (multilingual-e5, cross-lingual) into the fusion via Math.Max, so
            // relevant chunks clear MinScore again.
            var allChunks = new List<SearchResultItem>();
            foreach (var query in queries)
            {
                // #3737: retrieval question -> e5 "query:" prefix.
                var embeddingResult = await _embeddingService.GenerateEmbeddingAsync(query, EmbeddingPurpose.Query, ct).ConfigureAwait(false);
                if (!embeddingResult.Success || embeddingResult.Embeddings.Count == 0)
                {
                    if (string.Equals(query, userQuestion, StringComparison.Ordinal))
                    {
                        _logger.LogWarning("Embedding generation failed for primary query: {Error}", embeddingResult.ErrorMessage);
                        return (string.Empty, citations, true);
                    }

                    continue;
                }

                var queryVector = new Vector(embeddingResult.Embeddings[0]);
                var scoredEmbeddings = await _embeddingRepository
                    .SearchByVectorWithScoresAsync(gameId, queryVector, profile.TopK, profile.MinScore, viewer, pdfDocumentIds: null, cancellationToken: ct)
                    .ConfigureAwait(false);

                foreach (var scored in scoredEmbeddings)
                {
                    allChunks.Add(new SearchResultItem
                    {
                        Score = (float)scored.Score,
                        Text = scored.Embedding.TextContent,
                        // #3390 Slice-4 follow-up: cite the owning PDF document id (pdf_documents.Id,
                        // resolved by the scored pgvector read via vector_documents.PdfDocumentId), NOT
                        // the vector-store document id (vector_documents.Id). CitationValidationService
                        // keys structural validity on pdf_documents.Id, and the FE resolves citations to
                        // the source PDF by the same id — VectorDocumentId failed both. The legacy hybrid
                        // path (HybridSearchService.cs:287) already keys on PdfDocumentId; this is parity.
                        PdfId = scored.Embedding.PdfDocumentId.ToString(),
                        Page = scored.Embedding.PageNumber,
                        ChunkIndex = scored.Embedding.ChunkIndex,
                        // SP-C (#3407): carry region-grounding primitives from the vector arm.
                        BoundingBoxesJson = scored.Embedding.BoundingBoxesJson,
                        CharStart = scored.Embedding.CharStart,
                        CharEnd = scored.Embedding.CharEnd,
                    });
                }
            }

            // Step 2b: Hybrid search — semantic vector chunks + PostgreSQL FTS + RRF fusion (graceful degradation)
            allChunks = await TryHybridSearchAsync(userQuestion, gameId, allChunks, profile, viewer, ct).ConfigureAwait(false);

            // Deduplicate by PdfId+ChunkIndex, keep highest score
            var filteredChunks = allChunks
                .GroupBy(r => $"{r.PdfId}:{r.ChunkIndex}", StringComparer.Ordinal)
                .Select(g => g.OrderByDescending(r => r.Score).First())
                .Where(r => r.Score >= profile.MinScore)
                .OrderByDescending(r => r.Score)
                .ToList();

            MeepleAiMetrics.RagRetrievalChunkCount.Record(filteredChunks.Count);
            if (filteredChunks.Count > 0)
            {
                MeepleAiMetrics.RagRetrievalAvgScore.Record(filteredChunks.Average(c => (double)c.Score));
            }

            if (filteredChunks.Count == 0)
            {
                _logger.LogInformation("No chunks above minScore {MinScore} for game {GameId}", profile.MinScore, gameId);
                // SP5-b T3: single-source detection site — increment counter here, NOT in the handler.
                // Guarded: metrics must never abort the retrieval path.
                try { MeepleAiMetrics.RecordRetrievalEmpty(); } catch { /* metrics must not break retrieval */ }
                return (string.Empty, citations, false);
            }

            _logger.LogInformation("Retrieved {Count} relevant chunks from {QueryCount} queries (scores: {MinScore:F2}-{MaxScore:F2})",
                filteredChunks.Count, queries.Count,
                filteredChunks[^1].Score,
                filteredChunks[0].Score);

            // Step 3: Rerank if available (graceful degradation)
            filteredChunks = await TryRerankAsync(userQuestion, filteredChunks, profile, ct).ConfigureAwait(false);

            // === CRAG: Evaluate retrieval relevance ===
            if (activeEnhancements.HasFlag(RagEnhancement.CragEvaluation) && filteredChunks.Count > 0)
            {
                var originalChunkCount = filteredChunks.Count;
                var scoredChunks = filteredChunks
                    .Select(c => new ScoredChunk(
                        $"{c.PdfId}:{c.ChunkIndex}", c.Text, c.Score))
                    .ToList();

                var evaluation = await _relevanceEvaluator
                    .EvaluateAsync(userQuestion, scoredChunks, ct).ConfigureAwait(false);

                MeepleAiMetrics.RagCragVerdicts.Add(1,
                    new KeyValuePair<string, object?>("verdict", evaluation.Verdict.ToString()));

                if (evaluation.ShouldRequery)
                {
                    _logger.LogInformation("CRAG: {Verdict} — expanding retrieval",
                        evaluation.Verdict);
                    var expandedQuery = await ExpandQueryAsync(userQuestion, ct).ConfigureAwait(false);
                    var expandedChunks = await TryHybridSearchAsync(
                        expandedQuery.FirstOrDefault() ?? userQuestion,
                        gameId, new List<SearchResultItem>(), profile, viewer, ct).ConfigureAwait(false);

                    if (evaluation.UseRetrievedDocuments)
                    {
                        // Ambiguous: merge original + expanded, deduplicate
                        filteredChunks = filteredChunks
                            .Concat(expandedChunks)
                            .GroupBy(c => $"{c.PdfId}:{c.ChunkIndex}", StringComparer.Ordinal)
                            .Select(g =>
                            {
                                var best = g.OrderByDescending(c => c.Score).First();
                                // SP-C (#3407): this GroupBy is a DROP SITE (mirrors the hybrid-fusion
                                // merge). The expanded arm is FTS-only (no bbox); coalesce the region
                                // carriers across the group so the original vector chunk's bbox survives.
                                return best with
                                {
                                    BoundingBoxesJson = g.Select(c => c.BoundingBoxesJson).FirstOrDefault(b => b != null),
                                    CharStart = g.Select(c => c.CharStart).FirstOrDefault(v => v != null),
                                    CharEnd = g.Select(c => c.CharEnd).FirstOrDefault(v => v != null),
                                };
                            })
                            .OrderByDescending(c => c.Score)
                            .Take(profile.TopK * 2)
                            .ToList();
                    }
                    else
                    {
                        // Incorrect: replace with expanded results
                        filteredChunks = expandedChunks
                            .Where(c => c.Score >= profile.MinScore)
                            .OrderByDescending(c => c.Score)
                            .Take(profile.TopK)
                            .ToList();
                    }

                    // Re-rerank the merged results
                    filteredChunks = await TryRerankAsync(userQuestion, filteredChunks, profile, ct)
                        .ConfigureAwait(false);
                }

                debugCollector?.Add(StreamingEventType.DebugCragEvaluation,
                    new DebugCragEvaluationData(
                        Verdict: evaluation.Verdict.ToString(),
                        Confidence: evaluation.Confidence,
                        Reason: evaluation.Reason,
                        Requeried: evaluation.ShouldRequery,
                        OriginalChunkCount: originalChunkCount,
                        FinalChunkCount: filteredChunks.Count));
            }

            // === RAPTOR: Multi-granularity retrieval ===
            if (activeEnhancements.HasFlag(RagEnhancement.RaptorRetrieval))
            {
                try
                {
                    var raptorChunks = await _textSearch.SearchRaptorSummariesAsync(
                        gameId, userQuestion, 3, viewer, ct).ConfigureAwait(false);

                    if (raptorChunks.Count > 0)
                    {
                        foreach (var rc in raptorChunks)
                        {
                            filteredChunks.Add(new SearchResultItem
                            {
                                Score = rc.Rank * 1.1f, // Slight boost for RAPTOR summaries
                                Text = rc.Content,
                                PdfId = rc.PdfDocumentId.ToString(),
                                Page = rc.PageNumber ?? 0,
                                ChunkIndex = rc.ChunkIndex
                            });
                        }

                        filteredChunks = filteredChunks
                            .OrderByDescending(c => c.Score)
                            .Take(profile.TopK + 2) // Allow slightly more chunks when RAPTOR active
                            .ToList();

                        _logger.LogInformation("RAPTOR: added {Count} summary chunks to context", raptorChunks.Count);
                    }
                    else
                    {
                        // Empty result is a partial-loss fallback: enhancement was active but produced no context.
                        MeepleAiMetrics.RecordRetrievalFallback(
                            MeepleAiMetrics.RagFallbackTypes.Raptor,
                            MeepleAiMetrics.RagFallbackSeverity.PartialLoss);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "RAPTOR summary retrieval failed for game {GameId}", gameId);
                    MeepleAiMetrics.RecordRetrievalFallback(MeepleAiMetrics.RagFallbackTypes.Raptor);
                }
            }

            // Step 4: Sentence window expansion — include adjacent chunks for more context
            filteredChunks = await TrySentenceWindowExpansionAsync(filteredChunks, profile, ct).ConfigureAwait(false);

            // Format chunks and track citations (with copyright annotation).
            // #2311 BE-1 — propagate ChunkIndex so the downstream IncrementChunkUsageCountsCommand
            // can resolve the underlying TextChunk via the (PdfDocumentId, ChunkIndex) unique index.
            foreach (var chunk in filteredChunks)
            {
                var citation = new ChunkCitation(
                    DocumentId: chunk.PdfId,
                    PageNumber: chunk.Page,
                    RelevanceScore: chunk.Score,
                    SnippetPreview: chunk.Text.Length > 120 ? string.Concat(chunk.Text.AsSpan(0, 117), "...") : chunk.Text)
                {
                    FullText = chunk.Text,  // #447: preserve full text for copyright leak guard
                    ChunkIndex = chunk.ChunkIndex,
                    // SP-C (#3407): raw region carriers (transient, [JsonIgnore]) — parsed + Full-gated
                    // into CitationDto.Regions at the handler boundary.
                    BoundingBoxesJson = chunk.BoundingBoxesJson,
                    CharStart = chunk.CharStart,
                    CharEnd = chunk.CharEnd,
                };

                citations.Add(citation);
            }

            var ragContext = BuildRagContextString(citations);

            // === Graph RAG: Inject entity context ===
            if (activeEnhancements.HasFlag(RagEnhancement.GraphTraversal))
            {
                try
                {
                    var graphContext = await _graphRetrievalService
                        .GetEntityContextAsync(gameId, maxRelations: 15, ct).ConfigureAwait(false);

                    if (!string.IsNullOrEmpty(graphContext))
                    {
                        ragContext = string.Concat(ragContext, "\n", graphContext);
                        _logger.LogInformation("Graph RAG: injected {Length} chars of entity context for game {GameId}",
                            graphContext.Length, gameId);
                    }
                    else
                    {
                        // Empty graph context with enhancement active = partial-loss fallback.
                        MeepleAiMetrics.RecordRetrievalFallback(
                            MeepleAiMetrics.RagFallbackTypes.GraphTraversal,
                            MeepleAiMetrics.RagFallbackSeverity.PartialLoss);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Graph RAG entity context retrieval failed for game {GameId}", gameId);
                    MeepleAiMetrics.RecordRetrievalFallback(MeepleAiMetrics.RagFallbackTypes.GraphTraversal);
                }
            }

            return (ragContext, citations, false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "RAG retrieval failed for game {GameId}", gameId);
            // Outer catch-all flattens any uncaught fallback path; tag with `unknown`
            // to avoid losing visibility on regressions in nested catch blocks.
            MeepleAiMetrics.RecordRetrievalFallback(
                MeepleAiMetrics.RagFallbackTypes.Unknown,
                MeepleAiMetrics.RagFallbackSeverity.PartialLoss);
            return (string.Empty, citations, true);
        }
    }

    private async Task<List<string>> ExpandQueryAsync(string userQuestion, CancellationToken ct)
    {
        var queries = new List<string> { userQuestion }; // Always include original

        try
        {
            var result = await _llmService.GenerateCompletionAsync(
                QueryExpansionSystemPrompt,
                userQuestion,
                RequestSource.RagPipeline,
                ct).ConfigureAwait(false);

            if (result.Success && !string.IsNullOrWhiteSpace(result.Response))
            {
                var expansions = JsonSerializer.Deserialize<List<string>>(result.Response.Trim());
                if (expansions != null)
                {
                    queries.AddRange(expansions.Where(e => !string.IsNullOrWhiteSpace(e)).Take(3));
                    _logger.LogDebug("Query expanded: original + {ExpansionCount} alternatives", expansions.Count);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Query expansion failed, using original query only");
            MeepleAiMetrics.RecordRetrievalFallback(MeepleAiMetrics.RagFallbackTypes.QueryExpansion);
        }

        return queries;
    }

    private async Task<List<SearchResultItem>> TryRerankAsync(
        string userQuestion, List<SearchResultItem> chunks, RetrievalProfile profile, CancellationToken ct)
    {
        if (chunks.Count <= profile.TopK)
            return chunks.Take(profile.TopK).ToList();

        try
        {
            var rerankChunks = chunks.Select(c => new RerankChunk(
                Id: $"{c.PdfId}:{c.ChunkIndex}",
                Content: c.Text,
                OriginalScore: c.Score
            )).ToList();

            var result = await _reranker.RerankAsync(userQuestion, rerankChunks, profile.TopK, ct).ConfigureAwait(false);

            _logger.LogInformation("Reranked {Input} → {Output} chunks in {TimeMs:F1}ms",
                chunks.Count, result.Chunks.Count, result.ProcessingTimeMs);

            // Map reranked results back to SearchResultItems, updating scores
            var rerankedLookup = result.Chunks.ToDictionary(r => r.Id, StringComparer.Ordinal);
            return chunks
                .Where(c => rerankedLookup.ContainsKey($"{c.PdfId}:{c.ChunkIndex}"))
                .OrderByDescending(c => rerankedLookup[$"{c.PdfId}:{c.ChunkIndex}"].RerankScore)
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reranker failed, using raw scores (top {TopK})", profile.TopK);
            MeepleAiMetrics.RecordRetrievalFallback(MeepleAiMetrics.RagFallbackTypes.Reranker);
            return chunks.Take(profile.TopK).ToList();
        }
    }

    private async Task<List<SearchResultItem>> TryHybridSearchAsync(
        string userQuestion, Guid gameId, List<SearchResultItem> vectorChunks, RetrievalProfile profile, PdfViewer viewer, CancellationToken ct)
    {
        try
        {
            var ftsResults = await _textSearch.FullTextSearchAsync(gameId, userQuestion, profile.FtsTopK, viewer, ct).ConfigureAwait(false);
            if (ftsResults.Count == 0)
                return vectorChunks;

            // Convert FTS results to SearchResultItems for RRF fusion
            var ftsChunks = ftsResults.Select((r, index) => new SearchResultItem
            {
                Score = 0f, // Will be replaced by RRF score
                Text = r.Content,
                PdfId = r.PdfDocumentId.ToString(),
                Page = r.PageNumber ?? 0,
                ChunkIndex = r.ChunkIndex
            }).ToList();

            // Simple RRF fusion: combine vector and FTS rankings
            var fusedScores = new Dictionary<string, float>(StringComparer.Ordinal);

            for (int i = 0; i < vectorChunks.Count; i++)
            {
                var key = $"{vectorChunks[i].PdfId}:{vectorChunks[i].ChunkIndex}";
                fusedScores.TryAdd(key, 0f);
                fusedScores[key] += (float)(1.0 / (RrfK + i + 1));
            }

            for (int i = 0; i < ftsChunks.Count; i++)
            {
                var key = $"{ftsChunks[i].PdfId}:{ftsChunks[i].ChunkIndex}";
                fusedScores.TryAdd(key, 0f);
                fusedScores[key] += (float)(1.0 / (RrfK + i + 1));
            }

            // Merge all unique chunks, assign RRF score
            var allChunks = vectorChunks
                .Concat(ftsChunks)
                .GroupBy(c => $"{c.PdfId}:{c.ChunkIndex}", StringComparer.Ordinal)
                .Select(g =>
                {
                    var best = g.OrderByDescending(c => c.Score).First();
                    var key = $"{best.PdfId}:{best.ChunkIndex}";
                    return new SearchResultItem
                    {
                        // Use max of original score and normalized RRF score
                        Score = Math.Max(best.Score, NormalizeRrfScore(fusedScores[key])),
                        Text = best.Text,
                        PdfId = best.PdfId,
                        Page = best.Page,
                        ChunkIndex = best.ChunkIndex,
                        // SP-C (#3407): this GroupBy rebuild is a DROP SITE. Coalesce the region
                        // carriers across the group (the vector arm has them; the FTS arm never
                        // does) so bbox survives even when the FTS copy wins `best` on score.
                        BoundingBoxesJson = g.Select(c => c.BoundingBoxesJson).FirstOrDefault(b => b != null),
                        CharStart = g.Select(c => c.CharStart).FirstOrDefault(v => v != null),
                        CharEnd = g.Select(c => c.CharEnd).FirstOrDefault(v => v != null),
                    };
                })
                .ToList();

            _logger.LogInformation("Hybrid search: {VectorCount} vector + {FtsCount} FTS → {FusedCount} fused chunks",
                vectorChunks.Count, ftsResults.Count, allChunks.Count);

            return allChunks;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Hybrid search failed, using vector-only results");
            MeepleAiMetrics.RecordRetrievalFallback(MeepleAiMetrics.RagFallbackTypes.HybridSearch);
            return vectorChunks;
        }
    }

    private async Task<List<SearchResultItem>> TrySentenceWindowExpansionAsync(
        List<SearchResultItem> chunks, RetrievalProfile profile, CancellationToken ct)
    {
        if (chunks.Count == 0)
            return chunks;

        try
        {
            var expandedChunks = new List<SearchResultItem>(chunks);
            var existingKeys = new HashSet<string>(
                chunks.Select(c => $"{c.PdfId}:{c.ChunkIndex}"),
                StringComparer.Ordinal);

            foreach (var chunk in chunks)
            {
                if (!Guid.TryParse(chunk.PdfId, out var pdfDocumentId))
                    continue;

                var adjacent = await _textSearch.GetAdjacentChunksAsync(
                    pdfDocumentId, chunk.ChunkIndex, profile.WindowRadius, ct).ConfigureAwait(false);

                foreach (var adj in adjacent)
                {
                    var key = $"{adj.PdfDocumentId}:{adj.ChunkIndex}";
                    if (existingKeys.Add(key))
                    {
                        expandedChunks.Add(new SearchResultItem
                        {
                            Score = chunk.Score * 0.8f, // Adjacent chunks get 80% of parent score
                            Text = adj.Content,
                            PdfId = adj.PdfDocumentId.ToString(),
                            Page = adj.PageNumber ?? chunk.Page,
                            ChunkIndex = adj.ChunkIndex
                        });
                    }
                }
            }

            // Re-sort by PdfId then ChunkIndex for coherent reading order
            var sorted = expandedChunks
                .OrderByDescending(c => c.Score)
                .ThenBy(c => c.PdfId, StringComparer.Ordinal)
                .ThenBy(c => c.ChunkIndex)
                .ToList();

            if (sorted.Count > chunks.Count)
            {
                _logger.LogInformation("Sentence window: expanded {Original} → {Expanded} chunks",
                    chunks.Count, sorted.Count);
            }

            return sorted;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Sentence window expansion failed, using original chunks");
            MeepleAiMetrics.RecordRetrievalFallback(MeepleAiMetrics.RagFallbackTypes.SentenceWindow);
            return chunks;
        }
    }

    /// <summary>
    /// Normalizes RRF score to approximate 0-1 range.
    /// </summary>
    private static float NormalizeRrfScore(float rrfScore)
    {
        // RRF scores typically range from ~0.016 (1/(60+1)) to ~0.033 (2/(60+1))
        // Scale to 0-1 range; scores above ~0.025 indicate strong dual-source matches
        return Math.Min(rrfScore * 30f, 1.0f);
    }

    /// <summary>
    /// Applies expansion boost to a list of search results.
    /// Issue #5588: Expansion documents get 1.3x score multiplier because
    /// expansion rules override/modify base game rules and should have priority.
    /// This is a utility method for testing; the actual boost is applied inline
    /// during the search loop where we know which game collection each chunk came from.
    /// </summary>
    /// <param name="chunks">Chunks to boost.</param>
    /// <param name="boostFactor">Multiplicative boost factor (default: 1.3).</param>
    /// <returns>New list with boosted scores, re-sorted by descending score.</returns>
    internal static List<SearchResultItem> ApplyExpansionBoost(
        List<SearchResultItem> chunks,
        float boostFactor = ExpansionBoostFactor)
    {
        return chunks
            .Select(c => c with { Score = c.Score * boostFactor })
            .OrderByDescending(c => c.Score)
            .ToList();
    }

    /// <summary>
    /// Computes confidence score based on RAG chunk quality and response content.
    /// </summary>
    internal static double? ComputeConfidence(List<ChunkCitation> citations, string responseText)
    {
        if (citations.Count == 0)
            return null;

        // Base: average relevance score
        var confidence = (double)citations.Average(c => c.RelevanceScore);

        // Penalty: no chunks above high score threshold
        if (!citations.Any(c => c.RelevanceScore >= HighScoreThreshold))
            confidence -= ConfidencePenalty;

        // Penalty: hedge words in response
        var lowerResponse = responseText.ToLowerInvariant();
        if (HedgeWords.Any(hw => lowerResponse.Contains(hw, StringComparison.Ordinal)))
            confidence -= ConfidencePenalty;

        return Math.Max(0.0, Math.Min(1.0, confidence));
    }

    private static string BuildSystemPrompt(
        string agentTypology, string gameTitle, GameState? gameState, string ragContext,
        bool hasExpansions = false, bool hasProtectedCitations = false,
        string agentLanguage = "it",
        bool includeInlineCitationInstructions = false)
    {
        var sb = new StringBuilder();

        // Persona
        sb.AppendLine(CultureInfo.InvariantCulture, $"You are a {agentTypology} assistant for the board game \"{gameTitle}\".");
        sb.AppendLine("Answer questions accurately based on the game rules and documentation provided below.");
        sb.AppendLine("If the provided context does not contain enough information to answer, say so clearly.");
        sb.AppendLine("Always refer to specific rules when possible.");
        sb.AppendLine();

        // Issue #5588: Expansion priority instruction
        if (hasExpansions)
        {
            sb.AppendLine("## Expansion Priority");
            sb.AppendLine("Se una regola dell'espansione contraddice il gioco base, l'espansione prevale sempre.");
            sb.AppendLine("Quando una regola dell'espansione sovrascrive la base, segnalalo esplicitamente nella risposta.");
            sb.AppendLine();
        }

        // Issue #376: Rule dispute resolution instructions
        sb.AppendLine("## Rule Dispute Resolution");
        sb.AppendLine("When players disagree about a rule or ask you to settle a dispute:");
        sb.AppendLine("1. Search the provided documentation for the exact rule that applies.");
        sb.AppendLine("2. Quote the relevant rule text directly, including page/section if available.");
        sb.AppendLine("3. Give a clear verdict: state who is correct and why.");
        sb.AppendLine("4. If the rule is ambiguous or not explicitly covered, say so and suggest the most reasonable interpretation.");
        sb.AppendLine("5. Rate your confidence: HIGH (exact rule found), MEDIUM (inferred from related rules), LOW (no direct rule).");
        sb.AppendLine("Be fair and impartial — base your ruling only on the documented rules.");
        sb.AppendLine();

        // Chain-of-thought reasoning instructions
        sb.AppendLine("## Reasoning Approach");
        sb.AppendLine("Think step-by-step when answering:");
        sb.AppendLine("1. Identify the relevant rules from the provided context.");
        sb.AppendLine("2. Quote or reference the specific rule text that applies.");
        sb.AppendLine("3. Explain how the rule applies to the user's specific situation.");
        sb.AppendLine("4. State your conclusion clearly.");
        sb.AppendLine();

        // Issue #1703 D-1703-C: inline citation markers (only when caller opts in).
        // Placed after Reasoning Approach so the LLM has the chain-of-thought rules
        // in mind before being asked to emit [N] markers.
        if (includeInlineCitationInstructions)
        {
            sb.AppendLine("## Citation Format");
            sb.AppendLine("Each chunk in the documentation below is prefixed with [N] (e.g. [1], [2], [3]).");
            sb.AppendLine("When your answer draws from a chunk, append the corresponding [N] marker immediately after the cited word(s).");
            sb.AppendLine("Use [N,M] when a single statement is supported by multiple chunks.");
            sb.AppendLine("You MAY still mention page numbers in prose for emphasis, but the [N] marker is required for the citation linkage.");
            sb.AppendLine();
        }

        // Copyright paraphrase instruction (when Protected citations exist)
        if (hasProtectedCitations)
        {
            sb.AppendLine("## Copyright Notice");
            sb.AppendLine(GetCopyrightInstruction(agentLanguage));
            sb.AppendLine();
        }

        // RAG context
        if (!string.IsNullOrWhiteSpace(ragContext))
        {
            sb.AppendLine("## Game Rules and Documentation");
            sb.AppendLine();
            sb.AppendLine(ragContext);
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("Note: No game documentation is currently available. Answer based on general knowledge and clearly indicate this limitation.");
            sb.AppendLine();
        }

        // Game state (if active session)
        if (gameState != null)
        {
            sb.AppendLine("## Current Game State");
            sb.AppendLine(CultureInfo.InvariantCulture, $"- Turn: {gameState.CurrentTurn}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"- Active player: {gameState.ActivePlayer}");

            if (gameState.PlayerScores.Count > 0)
            {
                var scores = string.Join(", ", gameState.PlayerScores.Select(kvp => $"{kvp.Key}: {kvp.Value}"));
                sb.AppendLine(CultureInfo.InvariantCulture, $"- Scores: {scores}");
            }

            if (!string.IsNullOrWhiteSpace(gameState.GamePhase))
                sb.AppendLine(CultureInfo.InvariantCulture, $"- Phase: {gameState.GamePhase}");

            if (!string.IsNullOrWhiteSpace(gameState.LastAction))
                sb.AppendLine(CultureInfo.InvariantCulture, $"- Last action: {gameState.LastAction}");

            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string BuildUserPrompt(string userQuestion, ChatThread? chatThread)
    {
        var sb = new StringBuilder();

        // Chat history
        if (chatThread != null)
        {
            var activeMessages = chatThread.Messages
                .Where(m => !m.IsDeleted && !m.IsInvalidated)
                .OrderBy(m => m.SequenceNumber)
                .ToList();

            if (activeMessages.Count > 0)
            {
                sb.AppendLine("## Conversation History");
                sb.AppendLine();

                if (activeMessages.Count <= HistoryThreshold)
                {
                    // Include all messages
                    foreach (var msg in activeMessages)
                    {
                        var role = msg.IsUserMessage ? "User" : "Assistant";
                        sb.AppendLine(CultureInfo.InvariantCulture, $"{role}: {msg.Content}");
                    }
                }
                else
                {
                    // Summary + recent messages
                    if (!string.IsNullOrWhiteSpace(chatThread.ConversationSummary))
                    {
                        sb.AppendLine("[Previous conversation summary]");
                        sb.AppendLine(chatThread.ConversationSummary);
                        sb.AppendLine();
                    }

                    sb.AppendLine("[Recent messages]");
                    var recentMessages = activeMessages.TakeLast(RecentMessageCount);
                    foreach (var msg in recentMessages)
                    {
                        var role = msg.IsUserMessage ? "User" : "Assistant";
                        sb.AppendLine(CultureInfo.InvariantCulture, $"{role}: {msg.Content}");
                    }
                }

                sb.AppendLine();
            }
        }

        // Current question
        sb.AppendLine("## Current Question");
        sb.AppendLine();
        sb.AppendLine(userQuestion);

        return sb.ToString();
    }

    /// <summary>
    /// Formats a chunk with copyright annotation for the LLM system prompt.
    /// When <paramref name="index"/> is non-null, prepends "[N] " to the header
    /// (Issue #1703 D-1703-A — inline citation markers). Existing callers passing
    /// no index get the legacy header shape, byte-identical to pre-#1703.
    /// </summary>
    public static string FormatChunkForPrompt(ChunkCitation citation, string chunkText, int? index = null)
    {
        var tierLabel = citation.CopyrightTier == CopyrightTier.Full ? "FULL" : "PROTECTED";
        var prefix = index.HasValue ? $"[{index.Value}] " : string.Empty;
        return $"{prefix}[Source: Document {citation.DocumentId}, Page {citation.PageNumber}, Relevance: {citation.RelevanceScore:F2}, Copyright: {tierLabel}]\n{chunkText}\n---";
    }

    /// <summary>Returns the copyright paraphrase instruction localized to agent language.</summary>
    public static string GetCopyrightInstruction(string language)
    {
        return language.StartsWith("it", StringComparison.OrdinalIgnoreCase)
            ? "Per le fonti marcate PROTECTED, riformula il contenuto con parole tue senza citare verbatim. Usa il marker [ref:documentId:pageNum] prima di ogni riformulazione. Per le fonti FULL, puoi citare direttamente."
            : "For sources marked PROTECTED, paraphrase in your own words without verbatim citation. Use the marker [ref:documentId:pageNum] before each paraphrase. For FULL sources, you may cite directly.";
    }

    private static int EstimateTokens(string text)
    {
        // Rough estimate: ~4 characters per token (GPT-style)
        return (int)Math.Ceiling(text.Length / 4.0);
    }

    /// <summary>
    /// Formats a list of citations into the RAG context string used in the system prompt.
    /// Extracted from <see cref="RetrieveRagContextAsync"/> to enable reuse by
    /// <see cref="AssembleFromContextAsync"/> on the cross-game path (#1661).
    /// The single-game path continues to call this method internally — output is byte-identical.
    /// </summary>
    private static string BuildRagContextString(IReadOnlyList<ChunkCitation> citations, bool prependIndex = false)
    {
        if (citations.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        var idx = 0;
        foreach (var citation in citations)
        {
            idx++;
            // FullText is set on the single-game path; for cross-game pre-retrieved chunks
            // SnippetPreview is the canonical text (FullText may be null — acceptable for cross-game).
            var chunkText = citation.FullText ?? citation.SnippetPreview;
            int? indexForPrompt = prependIndex ? idx : null;
            sb.AppendLine(FormatChunkForPrompt(citation, chunkText, indexForPrompt));
        }

        return sb.ToString().TrimEnd();
    }

    /// <inheritdoc />
    public Task<AssembledPrompt> AssembleFromContextAsync(
        string agentTypology,
        string gameTitle,
        string userQuestion,
        IReadOnlyList<ChunkCitation> preRetrievedChunks,
        ChatThread? chatThread,
        UserTier? userTier,
        string agentLanguage,
        CancellationToken cancellationToken,
        bool includeInlineCitationInstructions = false)
    {
        ArgumentNullException.ThrowIfNull(agentTypology);
        ArgumentNullException.ThrowIfNull(gameTitle);
        ArgumentNullException.ThrowIfNull(userQuestion);
        ArgumentNullException.ThrowIfNull(preRetrievedChunks);
        ArgumentNullException.ThrowIfNull(agentLanguage);

        // Build RAG context from the pre-retrieved chunks — NO retrieval services invoked.
        var ragContext = BuildRagContextString(preRetrievedChunks, prependIndex: includeInlineCitationInstructions);

        // Determine copyright instruction requirement from the supplied chunks.
        var hasProtectedCitations = preRetrievedChunks.Any(c => c.CopyrightTier == CopyrightTier.Protected);

        MeepleAiMetrics.CopyrightInstructionInjected.Add(1,
            new KeyValuePair<string, object?>("has_protected", hasProtectedCitations),
            new KeyValuePair<string, object?>("agent_language", agentLanguage));

        // Build prompts using the same helpers as AssemblePromptAsync (behavior parity).
        // hasExpansions = false on the cross-game path (no single-game expansion concept).
        var systemPrompt = BuildSystemPrompt(
            agentTypology, gameTitle, gameState: null, ragContext,
            hasExpansions: false, hasProtectedCitations, agentLanguage,
            includeInlineCitationInstructions: includeInlineCitationInstructions);

        var userPrompt = BuildUserPrompt(userQuestion, chatThread);
        var estimatedTokens = EstimateTokens(systemPrompt) + EstimateTokens(userPrompt);

        _logger.LogInformation(
            "AssembleFromContextAsync: {AgentType} for '{GameTitle}', {ChunkCount} pre-retrieved chunks, ~{Tokens} tokens",
            agentTypology, gameTitle, preRetrievedChunks.Count, estimatedTokens);

        return Task.FromResult(
            new AssembledPrompt(systemPrompt, userPrompt, preRetrievedChunks.ToList(), estimatedTokens));
    }

    /// <summary>
    /// Test seam: invokes BuildSystemPrompt with explicit parameters.
    /// Not intended for production use.
    /// </summary>
    internal static string BuildSystemPromptForTest(
        string agentTypology, string gameTitle, GameState? gameState, string ragContext,
        bool hasExpansions, bool hasProtectedCitations, string agentLanguage)
        => BuildSystemPrompt(agentTypology, gameTitle, gameState, ragContext, hasExpansions, hasProtectedCitations, agentLanguage);

    private static LlmUserTier MapToLlmUserTier(UserTier? userTier) => userTier?.Value switch
    {
        "free" => LlmUserTier.Anonymous,
        "normal" => LlmUserTier.User,
        "premium" or "pro" => LlmUserTier.Premium,
        "enterprise" => LlmUserTier.Admin,
        null => LlmUserTier.Anonymous,
        _ => LlmUserTier.User
    };
}
