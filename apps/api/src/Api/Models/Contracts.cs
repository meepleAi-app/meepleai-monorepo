using System.Text.Json;
using System.Text.Json.Serialization;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Api.Services; // AI-14: For SearchMode enum

#pragma warning disable MA0048 // File name must match type name - Contains related domain models
namespace Api.Models;

/// <summary>
/// AI-14: Updated to support hybrid search modes
/// Issue #2051: Supports document source filtering
/// </summary>
internal record QaRequest(
    string gameId,
    string query,
    Guid? chatId = null,
    SearchMode searchMode = SearchMode.Hybrid, // AI-14: Default to hybrid search
    IReadOnlyList<Guid>? documentIds = null, // #2051: filter by document, VectorDocument ids as GetGameDocuments returns them (null or empty = all); translated to PDF ids by the pipeline (#4243)
    string responseStyle = "concise",
    string? continuationToken = null,
    // #5408: the client shows the references of the answer below it, so the text writes no page markers. Only the
    // game chat sets it; the single question, the search across games and the admin test panels keep the profile.
    bool referencesAttached = false);
internal record QaResponse(
    string answer,
    IReadOnlyList<Snippet> snippets,
    int promptTokens = 0,
    int completionTokens = 0,
    int totalTokens = 0,
    double? confidence = null,
    IReadOnlyDictionary<string, string>? metadata = null,
    IReadOnlyList<string>? followUpQuestions = null,  // CHAT-02: AI-generated follow-up questions
    // #4168 (ADR-095 D2): versione del profilo e lingua della risposta
    Guid? profileVersionId = null,
    string? language = null);
// #4819: `page` is null when the document cannot vouch for the page of its passages (#4782): a document
// indexed without the page of each passage claims the same one for all of them. Better no page than a false one.
internal record Snippet(string text, string source, int? page, int line, float score)
{
    /// <summary>
    /// Composite chunk identifier "{PdfDocumentId}_{ChunkIndex}" from MultiGameSearchResultItem.
    /// Only populated by cross-game retrieval (/ask/global). Null for per-game endpoints.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? chunkId { get; init; }

    /// <summary>
    /// Zero-based chunk index within the document (from TextChunkEntity.ChunkIndex / MultiGameSearchResultItem.ChunkIndex).
    /// Only populated by cross-game retrieval. Null for per-game endpoints.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? chunkPosition { get; init; }

    /// <summary>
    /// SP-C (#3407): normalized [0,1] top-left bounding boxes of the cited chunk, for the
    /// FE PDF region overlay. Full-gated: populated ONLY when CopyrightTier=Full (drawing
    /// the verbatim region on a Protected doc would leak, DA-4). Null for the pre-coordinate
    /// corpus / non-Unstructured branch / Protected tier → key omitted (additive-only, D-4).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CitationRegion>? regions { get; init; }

    /// <summary>
    /// SP-C (#3407): char offset (inclusive) of the chunk within the source PDF text.
    /// Full-gated; null when unavailable. NOT to be confused with InlineCitationMatch
    /// offsets, which index into the ANSWER text.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? charStart { get; init; }

    /// <summary>
    /// SP-C (#3407): char offset (exclusive) of the chunk within the source PDF text.
    /// Full-gated; null when unavailable.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? charEnd { get; init; }
}

/// <summary>
/// Issue #3352: AI Response Feedback System - includes optional comment for detailed feedback
/// </summary>
internal record AgentFeedbackRequest(string messageId, string endpoint, string? outcome, string userId, string? gameId, string? comment = null);

// AI-02: RAG Explain models
internal record ExplainRequest(string gameId, string topic, Guid? chatId = null);
internal record ExplainResponse(
    ExplainOutline outline,
    string script,
    IReadOnlyList<Snippet> citations,
    int estimatedReadingTimeMinutes,
    int promptTokens = 0,
    int completionTokens = 0,
    int totalTokens = 0,
    double? confidence = null);
internal record ExplainOutline(
    string mainTopic,
    IReadOnlyList<string> sections
);

// API-02: RAG Explain Streaming models (SSE)
internal enum StreamingEventType
{
    StateUpdate,        // Progress updates (e.g., "Generating embeddings")
    Citations,          // Retrieved citations from vector search
    Outline,            // Generated outline structure
    ScriptChunk,        // Incremental script content chunks
    Complete,           // Final event with metadata (tokens, confidence)
    Error,              // Error event
    Heartbeat,          // Keep-alive signal
    Token,              // CHAT-01: Individual LLM token for QA/Setup streaming
    FollowUpQuestions,  // CHAT-02: AI-generated follow-up questions
    SetupStep,          // AI-03: Individual setup step for streaming setup guide

    // Admin Debug Chat: real-time pipeline tracing events (types 10-20)
    DebugAgentRouter = 10,      // Agent routing decision with intent and confidence
    DebugStrategySelected = 11, // RAG strategy selection details
    DebugRetrievalStart = 12,   // Search parameters before execution
    DebugRetrievalResults = 13, // Search results with scores and timing
    DebugPluginExecution = 14,  // Plugin execution trace
    DebugValidationLayer = 15,  // Per-layer validation result
    DebugPromptContext = 16,    // System/user prompt and token estimate
    DebugCostUpdate = 17,       // Token usage and cost breakdown
    DebugSearchDetails = 18,    // Vector/keyword/fused result breakdown
    DebugCacheCheck = 19,       // Cache hit/miss with timing
    DebugDocumentCheck = 20,    // Document readiness check result
    ModelDowngrade = 21,        // LLM fallback notification (model was downgraded)
    DebugTypologyProfile = 22,  // Typology profile used for this query

    // RAG Enhancement debug events (types 23-26)
    DebugAdaptiveRouting = 23,    // Adaptive RAG query complexity classification
    DebugCragEvaluation = 24,     // CRAG retrieval relevance evaluation
    DebugRagFusion = 25,          // RAG-Fusion query expansion results
    DebugContextWindow = 26,      // Context window usage and history compression

    // Copyright leak guard event (#447)
    CopyrightSanitized = 27,       // Response body was sanitized due to verbatim copyright leak

    // Inline citation and continuation events
    InlineCitation = 28,            // Positioned snippet matches within response text
    ContinuationAvailable = 29,     // Response truncated, continuation available

    // #5247: before the first token of a continuation, the unfinished last line the client removes, because the
    // model rewrote it in full. The client removes it only if the bubble ends with exactly that text.
    ContinuationReplace = 30
}

internal record RagStreamingEvent(
    StreamingEventType Type,
    object? Data,
    DateTime Timestamp
);

// Specific data models for streaming events
internal record StreamingStateUpdate(string message, Guid? chatThreadId = null);
internal record StreamingCitations(IReadOnlyList<Snippet> citations);

/// <summary>
/// #5367 (D5): una citazione com'è sul filo di <c>/agents/qa/stream</c>. Dice dove nel manuale (fonte, pagina, riga,
/// punteggio) e, per il solo tier Full, le regioni e gli offset di <see cref="Snippet"/>. Non ha il testo del
/// frammento, che è contenuto del manuale: resta al server, per il prompt, il matcher, i follow-up e il registro admin.
/// La costruisce <c>QaStreamWire.ForClient</c>.
/// </summary>
internal sealed record ClientCitation(string source, int? page, int line, float score)
{
    /// <summary>Come <see cref="Snippet.regions"/>: solo per il tier Full, altrimenti la chiave manca.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CitationRegion>? regions { get; init; }

    /// <summary>Come <see cref="Snippet.charStart"/>: solo per il tier Full.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? charStart { get; init; }

    /// <summary>Come <see cref="Snippet.charEnd"/>: solo per il tier Full.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? charEnd { get; init; }
}

/// <summary>#5367 (D5): i dati dell'evento Citations sul filo della chat: le citazioni senza il testo del manuale.</summary>
internal sealed record StreamingClientCitations(IReadOnlyList<ClientCitation> citations);

internal record StreamingOutline(ExplainOutline outline);
internal record StreamingScriptChunk(string chunk, int chunkIndex, int totalChunks);
internal record StreamingComplete(
    int estimatedReadingTimeMinutes,
    int promptTokens,
    int completionTokens,
    int totalTokens,
    double? confidence,
    Guid? chatThreadId = null,
    string? routingIntent = null,
    double? routingLatencyMs = null,
    string? strategyTier = null,
    Guid? executionId = null,
    IReadOnlyList<CitationDto>? Citations = null,
    // #4168 (ADR-095 D2): la versione del profilo che ha prodotto la risposta e la lingua della
    // risposta. Chi salva la risposta e chi la valuta le riceve da qui; null fuori dalla pipeline.
    Guid? ProfileVersionId = null,
    string? Language = null,
    // #3388: grounding-contract invariant. Every producer below explicitly passes this
    // (AnswerGrounding.WireOf: Grounded iff count>0 and the answer is not the refusal, #4481;
    // else Ungrounded) rather
    // than relying on the default — the default only exists because C# requires optional
    // positional params to trail required ones, and this must stay the LAST param per the
    // plan. Wire value is the enum NAME string ("Grounded"/"Partial"/"Ungrounded"), NOT the
    // GroundingStatus enum — SSE serializes C# enums numerically, so a string keeps this
    // path wire-consistent with the REST path's JsonStringEnumConverter output.
    string GroundingStatus = "Ungrounded")
{
    /// <summary>
    /// #5367 (D1): l'id del messaggio con cui la risposta è stata salvata nel thread della chat del gioco, quello che
    /// la valutazione nomina. Manca se la risposta non è stata salvata, e su ogni altro produttore.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? AnswerMessageId { get; init; }

    /// <summary>
    /// #5367 (D2, D3): dove nel manuale, solo PDF e pagina. Sulla chat del gioco c'è sempre, vuoto per una rinuncia; se
    /// la risposta è stata salvata, è l'insieme salvato. Manca su ogni altro produttore.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StreamingAnswerReference>? References { get; init; }
}

/// <summary>#5367 (D2): un riferimento al manuale nel Complete: il PDF e la pagina, o null se la pagina non si sa.</summary>
internal sealed record StreamingAnswerReference(Guid PdfId, int? Page);

internal record CitationDto(
    string DocumentId,
    // #4819: null when the document cannot vouch for the page of its passages (#4782): a document indexed
    // without the page of each passage claims the same one for all of them. Better no page than a false one.
    int? PageNumber,
    float RelevanceScore,
    string? SnippetPreview,
    string CopyrightTier,
    string? ParaphrasedSnippet = null,
    bool IsPublic = false,
    IReadOnlyList<CitationRegion>? Regions = null,
    int? CharStart = null,
    int? CharEnd = null);

/// <summary>
/// SP-C (#3407): FE-facing, Full-gated region of a citation on the source PDF.
/// Coordinates are normalized to [0,1] top-left (page-relative), enabling a
/// scale/DPR-independent %-based overlay (SP-D). Parsed at the handler boundary from
/// the persisted <c>text_chunks.bounding_boxes_json</c> array; never carried through the
/// domain/application layers (those hold the raw JSON string only — no layer deps).
/// </summary>
internal record CitationRegion(int Page, double X, double Y, double Width, double Height)
{
    /// <summary>
    /// Parses the persisted bounding-box JSON (<c>[{page,x,y,width,height}]</c>, lowercase
    /// keys) into regions. Returns null for null/blank/empty/malformed input — never throws,
    /// so a corrupt column can never break a citation response.
    /// </summary>
    public static IReadOnlyList<CitationRegion>? Parse(string? boundingBoxesJson)
    {
        if (string.IsNullOrWhiteSpace(boundingBoxesJson))
        {
            return null;
        }

        try
        {
            var regions = JsonSerializer.Deserialize<List<CitationRegion>>(
                boundingBoxesJson, RegionParseOptions);
            return regions is { Count: > 0 } ? regions : null;
        }
        catch (JsonException)
        {
            // Defensive: a corrupt/unexpected column must never break a citation response.
            return null;
        }
    }

    private static readonly JsonSerializerOptions RegionParseOptions = new()
    {
        // Persisted keys are lowercase (page/x/y/width/height) — the record members are PascalCase.
        PropertyNameCaseInsensitive = true,
    };
}
// #4155: gameId solo per i dinieghi legati a un gioco (RAG_OWNERSHIP_REQUIRED); omesso altrove, cosi'
// gli altri eventi di errore restano byte-identici.
// #4168 (5g-b): limitType, current, max e upgradeUrl solo per la quota del piano
// (TIER_LIMIT_EXCEEDED), con gli stessi nomi del 403 tier_limit_exceeded; omessi altrove.
// #5367 (A11): resetsAt, solo per la stessa quota: quando il contatore riparte, ISO 8601 UTC con la Z. Il 403 non lo porta.
internal record StreamingError(
    string errorMessage,
    string? errorCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? gameId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? limitType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? current = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? max = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? upgradeUrl = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTime? resetsAt = null);
internal record StreamingToken(string token); // CHAT-01: Individual LLM token
internal record StreamingSetupStep(SetupGuideStep step); // AI-03: Individual setup step

// #447: Copyright leak guard sanitization event
internal record StreamingCopyrightSanitized(
    string SanitizedBody,
    int MatchCount);

// Inline citation and continuation records
internal record InlineCitationMatch(
    int StartOffset,
    int EndOffset,
    int SnippetIndex,
    int? PageNumber,
    string PdfDocumentId,
    double Confidence);

internal record StreamingInlineCitations(
    IReadOnlyList<InlineCitationMatch> Citations);

internal record StreamingContinuation(
    string ContinuationToken,
    string Reason);

/// <summary>#5247: the unfinished last line of the answer shown so far, which the continuation rewrites.</summary>
internal record StreamingContinuationReplace(string Replace);

// Admin Debug Chat: data records for debug streaming events
internal record DebugAgentRouterData(
    string TargetAgent,
    string Intent,
    double Confidence,
    IReadOnlyDictionary<string, double>? Scores = null);

internal record DebugStrategySelectedData(
    string StrategyName,
    IReadOnlyDictionary<string, object>? Parameters = null,
    string? OverrideSource = null);

internal record DebugRetrievalStartData(
    string SearchMode,
    int TopK,
    double MinScore,
    int? VectorDimensions = null);

internal record DebugRetrievalResultsData(
    int Count,
    IReadOnlyList<DebugRetrievalItem> Items,
    double DurationMs);

internal record DebugRetrievalItem(
    string DocumentId,
    double Score,
    int PageNumber,
    string? SearchMethod = null);

internal record DebugValidationLayerData(
    int LayerNumber,
    string LayerName,
    bool IsValid,
    double DurationMs,
    string? Details = null);

internal record DebugPromptContextData(
    string SystemPrompt,
    string UserPrompt,
    int EstimatedTokens);

internal record DebugCostUpdateData(
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    double? CostUsd,
    string? ModelId = null);

internal record DebugSearchDetailsData(
    int VectorResultCount,
    int KeywordResultCount,
    int FusedResultCount,
    double VectorDurationMs,
    double KeywordDurationMs,
    double? FusionDurationMs = null);

internal record DebugCacheCheckData(
    bool Hit,
    string CacheKey,
    double DurationMs);

internal record DebugDocumentCheckData(
    bool AllReady,
    int ProcessingCount,
    int TotalCount,
    double DurationMs);

internal record DebugAdaptiveRoutingData(
    string ComplexityLevel,
    double Confidence,
    string Reason,
    bool SkippedRetrieval);

internal record DebugCragEvaluationData(
    string Verdict,
    double Confidence,
    string Reason,
    bool Requeried,
    int OriginalChunkCount,
    int FinalChunkCount);

internal record DebugRagFusionData(
    int QueryVariantCount,
    IReadOnlyList<string> Queries,
    double DurationMs);

internal record DebugContextWindowData(
    int SystemPromptTokens,
    int UserPromptTokens,
    int TotalEstimatedTokens,
    int ModelContextLimit,
    double UsagePercentage,
    bool HistoryCompressed,
    int? OriginalMessageCount,
    int? IncludedMessageCount,
    string? CompressionReason);

/// <summary>
/// Admin Debug Chat request DTO for real-time pipeline tracing.
/// </summary>
internal record DebugChatRequest(
    string gameId,
    string query,
    Guid? chatId = null,
    IReadOnlyList<Guid>? documentIds = null,
    string? strategyOverride = null,
    bool includePrompts = false,
    DebugChatConfigOverride? configOverride = null);

/// <summary>
/// Inline config override for sandbox debug chat sessions.
/// Allows admin to test different RAG parameters without Redis session.
/// </summary>
internal record DebugChatConfigOverride(
    double? DenseWeight = null,
    int? TopK = null,
    bool? RerankingEnabled = null,
    double? Temperature = null,
    int? MaxTokens = null,
    string? Model = null);

// CHAT-02: Follow-Up Questions models
internal record StreamingFollowUpQuestions(
    [property: JsonPropertyName("questions")] IReadOnlyList<string> questions
);

/// <summary>
/// Internal DTO for LLM JSON parsing of follow-up questions.
/// </summary>
internal record FollowUpQuestionsDto(
    [property: JsonPropertyName("questions")] IList<string> Questions
);

// AI-03: RAG Setup Guide models
// #2504: playerCount (0 = generic setup, >0 = guide adapted to the player count).
internal record SetupGuideRequest(string gameId, Guid? chatId = null, int playerCount = 0);
internal record SetupGuideResponse(
    string gameTitle,
    IReadOnlyList<SetupGuideStep> steps,
    int estimatedSetupTimeMinutes,
    int promptTokens = 0,
    int completionTokens = 0,
    int totalTokens = 0,
    double? confidence = null);
internal record SetupGuideStep(
    int stepNumber,
    string title,
    string instruction,
    IReadOnlyList<Snippet> references,
    bool isOptional = false
);

// UI-01: Chat management models
internal record ChatMessageDto(
    Guid Id,
    string Level,
    string Message,
    string? MetadataJson,
    DateTime CreatedAt
);

internal record CreateChatRequest(
    string GameId,
    string AgentId
);

// CHAT-06: Message editing and deletion models
internal record UpdateMessageRequest(
    [Required]
    [StringLength(10000, MinimumLength = 1, ErrorMessage = "Content must be between 1 and 10000 characters")]
    string Content
);

internal record ChatMessageResponse(
    Guid Id,
    Guid ChatId,
    string? UserId,
    string Level,
    string Content,
    int SequenceNumber,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    bool IsDeleted,
    DateTime? DeletedAt,
    string? DeletedByUserId,
    bool IsInvalidated,
    string? MetadataJson
);

internal record AgentDto(
    string Id,
    string GameId,
    string Name,
    string Kind,
    DateTime CreatedAt
);

// Issue #2421: Player Mode AI Suggestion models
internal record PlayerModeSuggestionRequest(
    [Required] string gameId,
    [Required] IReadOnlyDictionary<string, object> gameState,
    string? query = null,
    Guid? chatThreadId = null
);

internal record PlayerModeSuggestionResponse(
    SuggestedMove primarySuggestion,
    IReadOnlyList<SuggestedMove>? alternativeMoves,
    double overallConfidence,
    string? strategicContext,
    IReadOnlyList<Snippet>? sources,
    int promptTokens = 0,
    int completionTokens = 0,
    int totalTokens = 0,
    int processingTimeMs = 0,
    IReadOnlyDictionary<string, object>? metadata = null
);

internal record SuggestedMove(
    string action,
    string rationale,
    string? expectedOutcome,
    double confidence
);

// CHAT-05: Chat Export models
internal class ExportResult
{
    public bool Success { get; init; }
    public Stream? Stream { get; init; }
    public string? ContentType { get; init; }
    public string? Filename { get; init; }
    public string? Error { get; init; }
    public string? ErrorDetails { get; init; }

    // Factory methods for common scenarios
    public static ExportResult NotFound(string message = "Chat not found")
        => new()
        {
            Success = false,
            Error = "not_found",
            ErrorDetails = message
        };

    public static ExportResult UnsupportedFormat(string format)
        => new()
        {
            Success = false,
            Error = "unsupported_format",
            ErrorDetails = $"Export format '{format}' is not supported. Supported formats: txt, md, pdf"
        };

    public static ExportResult GenerationFailed(string message)
        => new()
        {
            Success = false,
            Error = "generation_failed",
            ErrorDetails = message
        };

    public static ExportResult SuccessResult(Stream stream, string contentType, string filename)
        => new()
        {
            Success = true,
            Stream = stream,
            ContentType = contentType,
            Filename = filename
        };
}

// AI-11: Quality Scoring models
/// <summary>
/// Result model for low-quality responses endpoint.
/// Contains paginated list of low-quality AI responses with their quality metrics.
/// </summary>
internal record LowQualityResponsesResult(
    int TotalCount,
    IReadOnlyList<LowQualityResponseDto> Responses
);

/// <summary>
/// DTO for a low-quality AI response.
/// Includes all quality dimensions and metadata.
/// </summary>
internal record LowQualityResponseDto(
    Guid Id,
    DateTime CreatedAt,
    string Query,
    double RagConfidence,
    double LlmConfidence,
    double CitationQuality,
    double OverallConfidence,
    bool IsLowQuality
);

// ADMIN-01: User Management models
/// <summary>
/// DTO for user information.
/// Used in admin user management interfaces.
/// </summary>
internal record UserDto(
    string Id,
    string Email,
    string DisplayName,
    string Role,
    DateTime CreatedAt,
    DateTime? LastSeenAt,
    bool IsSuspended = false,
    string? SuspendReason = null,
    int Level = 1,
    int ExperiencePoints = 0,
    // Issue #4212: TokenUsage and TokenLimit stood here. They came from the token-tier tables,
    // which nothing ever populated: every user showed 0 of 10,000.
    string Tier = "Free"            // Issue #3698: User tier (Free, Basic, Pro, Enterprise)
);

/// <summary>
/// Request model for creating a new user.
/// Includes email, password, display name, and role.
/// </summary>
internal record CreateUserRequest(
    [Required, EmailAddress] string Email,
    [Required, MinLength(8)] string Password,
    [Required] string DisplayName,
    string Role = "User"
);

/// <summary>
/// Request model for updating an existing user.
/// All fields are optional - only provided fields will be updated.
/// </summary>
internal record UpdateUserRequest(
    [EmailAddress] string? Email = null,
    string? DisplayName = null,
    string? Role = null
);

/// <summary>
/// Paginated result container for any list of items.
/// Generic type T represents the item type (e.g., UserDto).
/// </summary>
internal record PagedResult<T>(
    IReadOnlyList<T> Items,
    int Total,
    int Page,
    int PageSize
);

// CONFIG-01: Dynamic Configuration System models
internal record SystemConfigurationDto(
    string Id,
    string Key,
    string Value,
    string ValueType,
    string? Description,
    string Category,
    bool IsActive,
    bool RequiresRestart,
    string Environment,
    int Version,
    string? PreviousValue,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    string CreatedByUserId,
    string? UpdatedByUserId,
    DateTime? LastToggledAt);

internal record CreateConfigurationRequest(
    [Required][StringLength(500, MinimumLength = 1)] string Key,
    [Required] string Value,
    [Required] string ValueType = "string",
    string? Description = null,
    string Category = "General",
    bool IsActive = true,
    bool RequiresRestart = false,
    string Environment = "All");

internal record UpdateConfigurationRequest(
    string? Value = null,
    string? ValueType = null,
    string? Description = null,
    string? Category = null,
    bool? IsActive = null,
    bool? RequiresRestart = null,
    string? Environment = null);

internal record ConfigurationHistoryDto(
    string Id,
    string ConfigurationId,
    string Key,
    string OldValue,
    string NewValue,
    int Version,
    DateTime ChangedAt,
    string ChangedByUserId,
    string ChangeReason);

internal record BulkConfigurationUpdateRequest(
    [Required] IReadOnlyList<ConfigurationUpdate> Updates);

internal record ConfigurationUpdate(
    [Required] string Id,
    [Required] string Value);

internal record ConfigurationValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors);

internal record ConfigurationExportDto(
    IReadOnlyList<SystemConfigurationDto> Configurations,
    DateTime ExportedAt,
    string Environment);

internal record ConfigurationImportRequest(
    [Required] IReadOnlyList<CreateConfigurationRequest> Configurations,
    bool OverwriteExisting = false);

// CONFIG-05: Feature Flags models
// Issue #3073: Extended to support tier-based feature flags (Free/Normal/Premium)
internal record FeatureFlagDto(
    string FeatureName,
    bool IsEnabled,
    string? RoleRestriction,
    string? TierRestriction,
    string? Description);

internal record FeatureFlagUpdateRequest(
    [Required] bool Enabled,
    string? Role = null,
    string? Tier = null);

// EDIT-05: Rule Specification Comments models
internal record RuleCommentDto(
    Guid Id,
    string GameId,
    string Version,
    int? LineNumber,
    string? LineContext,
    Guid? ParentCommentId,
    string CommentText,
    string? UserId, // #5369: null quando l'account dell'autore è stato cancellato
    string UserDisplayName,
    bool IsResolved,
    string? ResolvedByUserId,
    string? ResolvedByDisplayName,
    DateTime? ResolvedAt,
    IList<string> MentionedUserIds,
    IList<RuleCommentDto> Replies,
    DateTime CreatedAt,
    DateTime? UpdatedAt
);

internal record CreateCommentRequest(
    [Required] string GameId,
    [Required] string Version,
    int? LineNumber,
    [Required] string CommentText
);

internal record CreateReplyRequest(
    [Required] string CommentText
);

internal record UserSearchResultDto(
    string Id,
    string DisplayName,
    string Email
);

// ADMIN-02: Analytics Dashboard models
internal record DashboardStatsDto(
    DashboardMetrics Metrics,
    List<TimeSeriesDataPoint> UserTrend,
    List<TimeSeriesDataPoint> SessionTrend,
    List<TimeSeriesDataPoint> ApiRequestTrend,
    List<TimeSeriesDataPoint> PdfUploadTrend,
    List<TimeSeriesDataPoint> ChatMessageTrend,
    DateTime GeneratedAt
);

internal record DashboardMetrics(
    int TotalUsers,
    int ActiveSessions,
    int ApiRequestsToday,
    int TotalPdfDocuments,
    int TotalChatMessages,
    double AverageConfidenceScore,
    int TotalRagRequests,
    long TotalTokensUsed,
    // Issue #874: Additional metrics for centralized dashboard (12+ metrics total)
    int TotalGames,
    int ApiRequests7d,
    int ApiRequests30d,
    double AverageLatency24h,
    double AverageLatency7d,
    double ErrorRate24h,
    int ActiveAlerts,
    int ResolvedAlerts,
    // Issue #3694: Extended KPIs for Enterprise Admin Dashboard
    decimal TokenBalanceEur,
    decimal TokenLimitEur,
    decimal DbStorageGb,
    decimal DbStorageLimitGb,
    decimal DbGrowthMbPerDay,
    double CacheHitRatePercent,
    double CacheHitRateTrendPercent
);

internal record TimeSeriesDataPoint(
    DateTime Date,
    long Count,
    double? AverageValue = null
);

internal record AnalyticsQueryParams(
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    int Days = 30,
    string? GameId = null,
    string? RoleFilter = null
);

// Issue #874: Activity Feed models for admin dashboard
internal record RecentActivityDto(
    IReadOnlyList<ActivityEvent> Events,
    int TotalCount,
    DateTime GeneratedAt
);

internal record ActivityEvent(
    string Id,
    ActivityEventType EventType,
    string Description,
    string? UserId,
    string? UserEmail,
    string? EntityId,
    string? EntityType,
    DateTime Timestamp,
    ActivitySeverity Severity = ActivitySeverity.Info
);

internal enum ActivityEventType
{
    UserRegistered,
    UserLogin,
    PdfUploaded,
    PdfProcessed,
    AlertCreated,
    AlertResolved,
    GameAdded,
    ConfigurationChanged,
    ErrorOccurred,
    SystemEvent
}

internal enum ActivitySeverity
{
    Info,
    Warning,
    Error,
    Critical
}

internal record ExportDataRequest(
    [Required] string Format, // "csv" or "json"
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    string? GameId = null
);

// AI-13: BoardGameGeek API integration models
public record BggSearchResultDto(
    int BggId,
    string Name,
    int? YearPublished,
    string? ThumbnailUrl,
    string Type // "boardgame", "boardgameexpansion", etc.
);

public record BggGameDetailsDto(
    int BggId,
    string Name,
    string? Description,
    int? YearPublished,
    int? MinPlayers,
    int? MaxPlayers,
    int? PlayingTime,
    int? MinPlayTime,
    int? MaxPlayTime,
    int? MinAge,
    double? AverageRating,
    double? BayesAverageRating,
    int? UsersRated,
    double? AverageWeight, // Complexity: 1-5
    string? ThumbnailUrl,
    string? ImageUrl,
    IList<string> Categories,
    IList<string> Mechanics,
    IList<string> Designers,
    IList<string> Publishers
);


internal record WorkflowErrorsQueryParams(
    string? WorkflowId = null,
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    int Page = 1,
    int Limit = 20
);

// OPS-07: Alerting system models
internal record AlertDto(
    Guid Id,
    string AlertType,
    string Severity,
    string Message,
    IDictionary<string, object>? Metadata,
    DateTime TriggeredAt,
    DateTime? ResolvedAt,
    bool IsActive,
    IDictionary<string, bool>? ChannelSent
);

internal record PrometheusAlertWebhook(
    string Version,
    string GroupKey,
    string TruncatedAlerts,
    string Status,
    PrometheusAlert[] Alerts
);

internal record PrometheusAlert(
    string Status, // "firing" or "resolved"
    IReadOnlyDictionary<string, string> Labels,
    IReadOnlyDictionary<string, string> Annotations,
    DateTime StartsAt,
    DateTime? EndsAt
);

// ADMIN-RESOURCES: Resources Monitoring DTOs (Issue #3695)
/// <summary>
/// Database metrics including size, growth trends, and connection statistics
/// </summary>
internal record DatabaseMetricsDto(
    long SizeBytes,
    string SizeFormatted,
    long GrowthLast7Days,
    long GrowthLast30Days,
    long GrowthLast90Days,
    int ActiveConnections,
    int MaxConnections,
    long TransactionsCommitted,
    long TransactionsRolledBack,
    DateTime MeasuredAt
);

/// <summary>
/// Table size statistics for identifying largest tables
/// </summary>
internal record TableSizeDto(
    string TableName,
    long SizeBytes,
    string SizeFormatted,
    long RowCount,
    long IndexSizeBytes,
    string IndexSizeFormatted,
    long TotalSizeBytes,
    string TotalSizeFormatted
);

/// <summary>
/// Redis cache metrics including memory usage and hit rates
/// </summary>
internal record CacheMetricsDto(
    long UsedMemoryBytes,
    string UsedMemoryFormatted,
    long MaxMemoryBytes,
    string MaxMemoryFormatted,
    double MemoryUsagePercent,
    long TotalKeys,
    long KeyspaceHits,
    long KeyspaceMisses,
    double HitRate,
    long EvictedKeys,
    long ExpiredKeys,
    DateTime MeasuredAt
);

/// <summary>
/// Vector store (pgvector) metrics
/// </summary>
internal record VectorStoreMetricsDto(
    int TotalCollections,
    long TotalVectors,
    long IndexedVectors,
    long MemoryBytes,
    string MemoryFormatted,
    IReadOnlyList<CollectionStatsDto> Collections,
    DateTime MeasuredAt
);

/// <summary>
/// Individual collection statistics
/// </summary>
internal record CollectionStatsDto(
    string CollectionName,
    long VectorCount,
    long IndexedCount,
    int VectorDimensions,
    string DistanceMetric,
    long MemoryBytes,
    string MemoryFormatted
);

/// <summary>
/// Self-contained host/process resource metrics read via System.Diagnostics.
/// Issue #3041: independent from Prometheus/exporters.
/// </summary>
internal record SystemResourcesDto(
    long ProcessWorkingSetBytes,
    long GcHeapBytes,
    int ProcessorCount,
    double ProcessCpuPercent,
    double ProcessUptimeSeconds,
    long HostMemoryTotalBytes,
    DateTime MeasuredAt
);

// ADMIN-01: Prompt Management DTOs - See PromptManagementDto.cs for full definitions
