// OPS-02: RAG (Retrieval-Augmented Generation) metrics
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Api.Observability;

internal static partial class MeepleAiMetrics
{
    // === Issue #2582 SP5-b RAG Observability ===

    /// <summary>
    /// Counter incremented each time a RAG retrieval returns zero chunks.
    /// Distinct from <see cref="RagRetrievalFallbacks"/> (which means "fallback fired").
    /// NO tags — cardinality rule (no session/user labels).
    /// </summary>
    public static readonly Counter<long> RagRetrievalEmpty = Meter.CreateCounter<long>(
        name: "meepleai.rag.retrieval_empty",
        unit: "retrievals",
        description: "Count of RAG retrievals that returned zero chunks");

    /// <summary>
    /// Histogram recording the number of citations included per RAG answer.
    /// The <c>le=0</c> bucket captures grounded-but-uncited responses.
    /// NO tags — cardinality rule (no session/user labels).
    /// </summary>
    public static readonly Histogram<long> RagCitationsPerAnswer = Meter.CreateHistogram<long>(
        name: "meepleai.rag.citations_per_answer",
        unit: "citations",
        description: "Number of citations included per RAG answer");

    /// <summary>
    /// Records a RAG retrieval that returned zero chunks.
    /// Call at the detection site — do NOT call inside a streaming yield block without a try/catch.
    /// </summary>
    public static void RecordRetrievalEmpty()
    {
        RagRetrievalEmpty.Add(1);
    }

    /// <summary>
    /// Records the number of citations included in a RAG answer.
    /// Call once, post-stream, using the final citation list count.
    /// </summary>
    public static void RecordCitationsPerAnswer(long count)
    {
        RagCitationsPerAnswer.Record(count);
    }

    /// <summary>
    /// Counter for total RAG requests
    /// </summary>
    public static readonly Counter<long> RagRequestsTotal = Meter.CreateCounter<long>(
        name: "meepleai.rag.requests.total",
        unit: "requests",
        description: "Total number of RAG (Retrieval-Augmented Generation) requests");

    /// <summary>
    /// Histogram for RAG request duration in milliseconds
    /// </summary>
    public static readonly Histogram<double> RagRequestDuration = Meter.CreateHistogram<double>(
        name: "meepleai.rag.request.duration",
        unit: "ms",
        description: "RAG request duration in milliseconds");

    /// <summary>
    /// Histogram for confidence score distribution (0.0 to 1.0)
    /// </summary>
    public static readonly Histogram<double> ConfidenceScore = Meter.CreateHistogram<double>(
        name: "meepleai.rag.confidence.score",
        unit: "score",
        description: "Confidence score distribution for RAG responses");

    /// <summary>
    /// Histogram for RAG Time-To-First-Token (TTFT) in milliseconds.
    /// Issue #5541: SLO metric — measures from request start to first LLM token.
    /// Includes embedding + vector search + prompt building + LLM first token.
    /// </summary>
    public static readonly Histogram<double> RagFirstTokenLatency = Meter.CreateHistogram<double>(
        name: "meepleai.rag.first_token_latency",
        unit: "ms",
        description: "RAG Time-To-First-Token latency in milliseconds (request start → first LLM response)");

    /// <summary>
    /// Counter for RAG errors by type
    /// </summary>
    public static readonly Counter<long> RagErrorsTotal = Meter.CreateCounter<long>(
        name: "meepleai.rag.errors.total",
        unit: "errors",
        description: "Total number of RAG errors by type");

    // === RAG Retrieval Quality Metrics ===

    public static readonly Histogram<int> RagRetrievalChunkCount = Meter.CreateHistogram<int>(
        name: "meepleai.rag.retrieval.chunk_count",
        unit: "chunks",
        description: "Number of chunks returned per RAG retrieval");

    public static readonly Histogram<double> RagRetrievalAvgScore = Meter.CreateHistogram<double>(
        name: "meepleai.rag.retrieval.avg_score",
        unit: "score",
        description: "Average similarity score of retrieved chunks");

    public static readonly Counter<long> RagEnhancementActivations = Meter.CreateCounter<long>(
        name: "meepleai.rag.enhancement.activations",
        unit: "activations",
        description: "RAG enhancement activations by type");

    public static readonly Counter<long> RagRetrievalFallbacks = Meter.CreateCounter<long>(
        name: "meepleai.rag.retrieval.fallbacks",
        unit: "fallbacks",
        description: "RAG retrieval fallback events by type");

    /// <summary>
    /// Stable identifiers for RAG retrieval fallback types.
    /// Bounded set to prevent Prometheus label cardinality explosion.
    /// </summary>
    public static class RagFallbackTypes
    {
        public const string Reranker = "reranker";
        public const string HybridSearch = "hybrid_search";
        public const string SentenceWindow = "sentence_window";
        public const string QueryExpansion = "query_expansion";
        public const string GraphTraversal = "graph_traversal";
        public const string Raptor = "raptor";

        // #3390 Slice 2 — the in-session agent retrieval exceeded its latency budget and
        // degraded to the answer without the rulebook (ungrounded). Distinct from Unknown so ops can
        // separate "budget expired on the hot path" from a generic unhandled retrieval error.
        public const string RetrievalBudget = "retrieval_budget";

        public const string Unknown = "unknown";
    }

    /// <summary>
    /// Severity levels for RAG retrieval fallbacks.
    /// graceful = system continues degraded but functional.
    /// partial_loss = downstream context is incomplete or empty.
    /// </summary>
    public static class RagFallbackSeverity
    {
        public const string Graceful = "graceful";
        public const string PartialLoss = "partial_loss";
    }

    /// <summary>
    /// Records a RAG retrieval fallback event.
    /// Tags: fallback_type (bounded set, see RagFallbackTypes), severity (RagFallbackSeverity).
    /// </summary>
    public static void RecordRetrievalFallback(
        string fallbackType,
        string severity = RagFallbackSeverity.Graceful)
    {
        var tags = new TagList
        {
            { "fallback_type", fallbackType },
            { "severity", severity }
        };
        RagRetrievalFallbacks.Add(1, tags);
    }

    // === Issue #3786: copertura del braccio vettoriale ===

    /// <summary>
    /// Esiti possibili di un braccio della ricerca ibrida, per <see cref="RagVectorArmOutcomes"/>.
    /// Tre valori, cardinalità fissa: rispettano la regola sui tag di questo file.
    /// </summary>
    internal static class RagArmOutcome
    {
        /// <summary>La ricerca è andata a buon fine e ha prodotto candidati.</summary>
        public const string Hit = "hit";

        /// <summary>La ricerca è andata a buon fine e non ha prodotto candidati — esito legittimo.</summary>
        public const string Empty = "empty";

        /// <summary>La ricerca NON è stata eseguita: degradazione silenziosa (#3786).</summary>
        public const string Failed = "failed";
    }

    /// <summary>
    /// Esito del braccio vettoriale per ogni ricerca PER-GIOCO.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Perché esiste.</b> «Nessun risultato» e «non ho potuto cercare» erano entrambi una lista
    /// vuota, indistinguibili dall'esterno. Una richiesta cross-gioco poteva quindi rispondere su un
    /// retrieval dimezzato senza che nulla lo segnalasse: misurato su staging, <b>428 ricerche
    /// per-gioco su 1759</b> senza braccio vettoriale, per una corsa sul <c>DbContext</c> che non
    /// lasciava traccia nel risultato (#3789). La diagnosi è costata due giorni proprio perché
    /// questo segnale non esisteva — andava letto dai log a <c>Debug</c>, che in produzione non sono
    /// attivi.
    /// </para>
    /// <para>
    /// <b>Come si legge.</b> <c>failed</c> è la degradazione: <b>SLO = 0</b>, qualunque valore
    /// diverso da zero significa che una risposta è stata costruita senza il segnale che distingue i
    /// manuali fra loro (peso 0.7 nella fusione). <c>empty</c> è invece atteso e non è un difetto:
    /// un gioco senza contenuto indicizzato, o senza chunk sopra <c>minScore</c>, non ha candidati
    /// da produrre — su staging sono ~34 giochi su 161, che non hanno PDF.
    /// </para>
    /// <para>
    /// La copertura si calcola come <c>hit / (hit + empty + failed)</c>; il rapporto che conta per
    /// un allarme è invece <c>failed / totale</c>, perché è l'unico che indica un guasto.
    /// </para>
    /// </remarks>
    public static readonly Counter<long> RagVectorArmOutcomes = Meter.CreateCounter<long>(
        name: "meepleai.rag.vector_arm.outcomes",
        unit: "searches",
        description: "Esito del braccio vettoriale per ricerca per-gioco (hit/empty/failed)");

    /// <summary>
    /// Registra l'esito del braccio vettoriale di UNA ricerca per-gioco.
    /// </summary>
    /// <param name="outcome">Una costante di <see cref="RagArmOutcome"/>.</param>
    /// <remarks>
    /// Va chiamata su ogni percorso di uscita, incluso il <c>catch</c>: è proprio il percorso di
    /// fallimento quello che prima non lasciava traccia.
    /// </remarks>
    public static void RecordVectorArmOutcome(string outcome)
    {
        var tags = new TagList { { "outcome", outcome } };
        RagVectorArmOutcomes.Add(1, tags);
    }

    // === Issue #4168 (5g-b): la quota per piano ===

    /// <summary>
    /// Le domande passate senza che la quota del piano si potesse leggere, perché Redis non ha
    /// risposto.
    /// </summary>
    /// <remarks>
    /// È voluto che passino: la spesa la protegge il tetto del gateway, che invece blocca. Ma finché
    /// Redis è giù la quota non vale per nessuno, e questo contatore è l'unico posto in cui si vede.
    /// Su Prometheus il nome è <c>meepleai_answer_quota_unreadable_checks_total</c>: l'exporter
    /// aggiunge l'unità e <c>_total</c>.
    /// </remarks>
    public static readonly Counter<long> AnswerQuotaUnreadable = Meter.CreateCounter<long>(
        name: "meepleai.answer.quota.unreadable",
        unit: "checks",
        description: "Domande passate senza poter leggere la quota del piano (Redis non risponde)");

    public static void RecordAnswerQuotaUnreadable() => AnswerQuotaUnreadable.Add(1);

    // === Issue #4389: il gettone di «Continua» ===

    /// <summary>
    /// Le risposte tagliate per lunghezza uscite senza «Continua», perché il gettone non si è potuto
    /// salvare: Redis non ha risposto.
    /// </summary>
    /// <remarks>
    /// L'utente vede una risposta tagliata e nessun modo di proseguirla, e nel log c'è un warning per
    /// risposta: questo contatore è il posto in cui si vede quante. Su Prometheus il nome è
    /// <c>meepleai_answer_continuation_not_issued_answers_total</c>.
    /// </remarks>
    public static readonly Counter<long> ContinuationNotIssued = Meter.CreateCounter<long>(
        name: "meepleai.answer.continuation.not_issued",
        unit: "answers",
        description: "Risposte tagliate uscite senza «Continua»: il gettone non si è potuto salvare (Redis non risponde)");

    public static void RecordContinuationNotIssued() => ContinuationNotIssued.Add(1);

    public static readonly Counter<long> RagCragVerdicts = Meter.CreateCounter<long>(
        name: "meepleai.rag.crag.verdicts",
        unit: "evaluations",
        description: "CRAG retrieval evaluation verdicts");

    public static readonly Counter<long> RagAdaptiveRoutingDecisions = Meter.CreateCounter<long>(
        name: "meepleai.rag.adaptive.decisions",
        unit: "decisions",
        description: "Adaptive RAG routing decisions by complexity level");

    public static readonly Histogram<int> RagFusionQueryCount = Meter.CreateHistogram<int>(
        name: "meepleai.rag.fusion.query_count",
        unit: "queries",
        description: "Number of query variants generated by RAG-Fusion");

    /// <summary>
    /// Counter for total vector searches
    /// </summary>
    public static readonly Counter<long> VectorSearchTotal = Meter.CreateCounter<long>(
        name: "meepleai.vector.search.total",
        unit: "searches",
        description: "Total number of vector searches");

    /// <summary>
    /// Histogram for vector search duration in milliseconds
    /// </summary>
    public static readonly Histogram<double> VectorSearchDuration = Meter.CreateHistogram<double>(
        name: "meepleai.vector.search.duration",
        unit: "ms",
        description: "Vector search duration in milliseconds");

    /// <summary>
    /// Histogram for number of results returned from vector search
    /// </summary>
    public static readonly Histogram<int> VectorResultsCount = Meter.CreateHistogram<int>(
        name: "meepleai.vector.results.count",
        unit: "results",
        description: "Number of results returned from vector search");

    /// <summary>
    /// Histogram for vector indexing duration in milliseconds
    /// </summary>
    public static readonly Histogram<double> VectorIndexingDuration = Meter.CreateHistogram<double>(
        name: "meepleai.vector.indexing.duration",
        unit: "ms",
        description: "Vector indexing duration in milliseconds");

    /// <summary>
    /// Histogram for vector search component scores in hybrid search
    /// </summary>
    public static readonly Histogram<double> HybridSearchVectorScore = Meter.CreateHistogram<double>(
        name: "meepleai.search.vector.score",
        unit: "score",
        description: "Vector search component scores");

    /// <summary>
    /// Histogram for keyword search component scores in hybrid search
    /// </summary>
    public static readonly Histogram<double> HybridSearchKeywordScore = Meter.CreateHistogram<double>(
        name: "meepleai.search.keyword.score",
        unit: "score",
        description: "Keyword search component scores");

    /// <summary>
    /// Histogram for RRF fusion scores in hybrid search
    /// </summary>
    public static readonly Histogram<double> HybridSearchRrfScore = Meter.CreateHistogram<double>(
        name: "meepleai.search.rrf.score",
        unit: "score",
        description: "RRF fusion scores");

    /// <summary>
    /// Counter for hybrid search requests
    /// </summary>
    public static readonly Counter<long> HybridSearchTotal = Meter.CreateCounter<long>(
        name: "meepleai.search.hybrid.total",
        unit: "searches",
        description: "Total hybrid search requests");

    /// <summary>
    /// Records a RAG request with duration and metadata
    /// </summary>
    public static void RecordRagRequest(double durationMs, string? gameId = null, bool success = true)
    {
        var tags = new TagList();
        if (!string.IsNullOrEmpty(gameId))
        {
            tags.Add("game.id", gameId);
        }
        tags.Add("success", success);

        RagRequestsTotal.Add(1, tags);
        RagRequestDuration.Record(durationMs, tags);
    }

    /// <summary>
    /// Records a vector search operation
    /// </summary>
    public static void RecordVectorSearch(double durationMs, int resultsCount, string? collectionName = null)
    {
        var tags = new TagList();
        if (!string.IsNullOrEmpty(collectionName))
        {
            tags.Add("collection", collectionName);
        }

        VectorSearchTotal.Add(1, tags);
        VectorSearchDuration.Record(durationMs, tags);
        VectorResultsCount.Record(resultsCount, tags);
    }

    /// <summary>
    /// Records hybrid search with component scores
    /// </summary>
    public static void RecordHybridSearch(
        double? vectorScore = null,
        double? keywordScore = null,
        double? rrfScore = null)
    {
        HybridSearchTotal.Add(1);

        if (vectorScore.HasValue)
        {
            HybridSearchVectorScore.Record(vectorScore.Value);
        }

        if (keywordScore.HasValue)
        {
            HybridSearchKeywordScore.Record(keywordScore.Value);
        }

        if (rrfScore.HasValue)
        {
            HybridSearchRrfScore.Record(rrfScore.Value);
        }
    }

    /// <summary>
    /// Counter for system prompts that include the Copyright Notice instruction.
    /// #447 observability.
    /// Tags: has_protected (bool), agent_language (string ISO 639-1).
    /// </summary>
    public static readonly Counter<long> CopyrightInstructionInjected = Meter.CreateCounter<long>(
        name: "meepleai.rag.copyright.instruction.injected",
        unit: "prompts",
        description: "Count of system prompts that include the copyright paraphrase instruction");

    /// <summary>
    /// Counter for LLM responses inspected for inline citation markers ([N]).
    /// Issue #1703 D-1703-E — tracks production compliance with the BE prompt
    /// instruction. Tag <c>compliant=true</c> when the response contains at least
    /// one well-formed [N] marker whose N is within citations bounds; <c>false</c>
    /// otherwise.
    /// Increment site deferred: a follow-up PR will wire increment either via FE
    /// helper or a BE post-processor scanning assembled token text at Complete-event time.
    /// Tags: compliant (bool), agent_typology (string).
    /// </summary>
    public static readonly Counter<long> CitationMarkersEmittedTotal = Meter.CreateCounter<long>(
        name: "meepleai.rag.citation_markers.emitted_total",
        unit: "responses",
        description: "Count of LLM responses inspected for inline [N] citation markers");

    /// <summary>
    /// Counter for detected verbatim runs exceeding the configured threshold.
    /// #447 observability — drives false-positive calibration.
    /// Tags: run_length (int), document_id (string).
    /// </summary>
    public static readonly Counter<long> CopyrightVerbatimDetected = Meter.CreateCounter<long>(
        name: "meepleai.rag.copyright.verbatim_run.detected",
        unit: "detections",
        description: "Count of detected verbatim runs against Protected chunks");

    /// <summary>
    /// Counter for copyright guard scan errors (excluding cancellation).
    /// #447 observability — fail-open posture.
    /// Tags: error_type (string exception name).
    /// </summary>
    public static readonly Counter<long> CopyrightScanErrors = Meter.CreateCounter<long>(
        name: "meepleai.rag.copyright.guard.scan_errors",
        unit: "errors",
        description: "Count of scan errors caught by fail-open guard");

    /// <summary>
    /// Histogram for copyright guard scan duration.
    /// #447 observability — performance budget is 50ms p99.
    /// </summary>
    public static readonly Histogram<long> CopyrightScanDurationMs = Meter.CreateHistogram<long>(
        name: "meepleai.rag.copyright.guard.scan_duration",
        unit: "ms",
        description: "Duration of copyright leak guard scans in milliseconds");

    // === Issue #1686 / #1731 KB Global Search Facets (D-14) ===

    /// <summary>
    /// Counter for facet usage on /knowledge-base/search/global.
    /// Issue #1731 / D-14 — tracks 30-day adoption of docType/gameId/language facets.
    /// Tags: facet (docType|gameId|language, bounded set), state (applied|rejected, bounded set).
    /// NO label of facet value (would explode cardinality with gameId UUIDs).
    /// </summary>
    public static readonly Counter<long> KbGlobalSearchFacetTotal = Meter.CreateCounter<long>(
        name: "meepleai.kb.global_search.facet.total",
        unit: "activations",
        description: "Count of facet activations on /knowledge-base/search/global");

    /// <summary>
    /// Stable identifiers for facet types on /knowledge-base/search/global.
    /// Bounded set to prevent Prometheus label cardinality explosion.
    /// </summary>
    public static class KbGlobalSearchFacetTypes
    {
        public const string DocType = "docType";
        public const string GameId = "gameId";
        public const string Language = "language";
    }

    /// <summary>
    /// State of a facet activation on /knowledge-base/search/global.
    /// applied = facet provided AND survived RBAC intersection.
    /// rejected = facet provided but rejected by RBAC (D-5 silent drop → 200 empty).
    /// </summary>
    public static class KbGlobalSearchFacetStates
    {
        public const string Applied = "applied";
        public const string Rejected = "rejected";
    }

    /// <summary>
    /// Records a facet activation event on /knowledge-base/search/global.
    /// Tags: facet (bounded set, see KbGlobalSearchFacetTypes), state (KbGlobalSearchFacetStates).
    /// </summary>
    public static void RecordKbGlobalSearchFacet(string facet, string state)
    {
        var tags = new TagList
        {
            { "facet", facet },
            { "state", state }
        };
        KbGlobalSearchFacetTotal.Add(1, tags);
    }
}
