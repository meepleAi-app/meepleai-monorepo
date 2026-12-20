using Api.BoundedContexts.Administration.Application.Commands;
using Api.BoundedContexts.Administration.Application.DTOs;
using Api.BoundedContexts.Authentication.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.BoundedContexts.SystemConfiguration.Application.Queries;
using Api.Configuration;
using Api.Extensions;
using Api.Helpers;
using Api.Infrastructure.Entities;
using Api.Middleware.Exceptions;
using Api.Models;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using System.Globalization;
using System.Text;
using UserDto = Api.BoundedContexts.Authentication.Application.DTOs.UserDto;

namespace Api.Routing;

/// <summary>
/// AI and Agent endpoints.
/// Handles RAG QA, explain, setup guide, and AI agent endpoints.
/// </summary>
internal static class AiEndpoints
{
    private static readonly string[] ParagraphSeparators = { "\n\n", "\n" };

    // #1728: Map RAG pipeline snippets to the drill payload chunks shape so
    // QueryDrillPanel can render the retrieved-chunks list. Snippets without
    // a `chunkId` (per-game endpoints) fall back to a composite "source#page.line"
    // identifier — the FE only needs uniqueness within the panel.
    private static IReadOnlyList<RetrievedChunkDto>? MapSnippetsToChunks(IReadOnlyList<Snippet>? snippets)
    {
        if (snippets is null || snippets.Count == 0) return null;
        var chunks = new List<RetrievedChunkDto>(snippets.Count);
        foreach (var s in snippets)
        {
            chunks.Add(new RetrievedChunkDto
            {
                Id = !string.IsNullOrWhiteSpace(s.chunkId)
                    ? s.chunkId!
                    : $"{s.source}#{s.page ?? 0}.{s.line}",
                Score = s.score,
                Text = s.text,
                Page = s.page ?? 0,
                ChunkIndex = s.chunkPosition ?? s.line,
                PdfName = s.source,
                Used = true,
            });
        }
        return chunks;
    }

    /// <summary>
    /// SSE events must use camelCase to match frontend qaStream parser expectations.
    /// ConfigureHttpJsonOptions sets camelCase for Results.Ok() but not for manual JsonSerializer.Serialize().
    /// </summary>
    private static readonly System.Text.Json.JsonSerializerOptions SseJsonOptions = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
    };

    public static RouteGroupBuilder MapAiEndpoints(this RouteGroupBuilder group)
    {
        MapQaEndpoint(group);

        MapExplainEndpoint(group);

        MapExplainStreamEndpoint(group);

        MapQaStreamEndpoint(group);

        MapSetupGuideEndpoint(group);

        MapAgentFeedbackEndpoint(group);

        MapPlayerModeSuggestionEndpoint(group);

        // UI-01: Chat management endpoints
        return group;
    }

    private static void MapQaEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/agents/qa", HandleQaRequest)
        .RequireRateLimiting(RateLimitingServiceExtensions.AnswerOpenRequestsPolicy) // #4388: at most 2 open answers per user
        .WithName("QaAgent")
        .WithDescription("Ask a question about game rules using RAG (Retrieval-Augmented Generation)")
        .WithTags("AI Agents")
        .Produces<QaResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status500InternalServerError)
        .RequireSession(); // Issue #1446: Automatic session validation
    }

    private static void MapExplainEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/agents/explain", HandleExplainRequest)
        .RequireSession(); // Issue #1446: Automatic session validation
    }

    private static void MapSetupGuideEndpoint(RouteGroupBuilder group)
    {
        // AI-03: RAG Setup Guide endpoint (Streaming)
        // Migrated to CQRS: Uses StreamSetupGuideQuery via MediatR with SSE streaming (Issue #1186)
        group.MapPost("/agents/setup", HandleSetupGuide);
    }

    private static void MapAgentFeedbackEndpoint(RouteGroupBuilder group)
    {
        // Migrated to CQRS: Uses ProvideAgentFeedbackCommand via MediatR (Issue #1188)
        group.MapPost("/agents/feedback", HandleAgentFeedback)
        .RequireSession(); // Issue #1446: Automatic session validation
    }

    private static void MapPlayerModeSuggestionEndpoint(RouteGroupBuilder group)
    {
        // Issue #2421: Player Mode UI Controls - AI move suggestion endpoint
        // Uses SuggestPlayerMoveCommand via MediatR
        group.MapPost("/agents/player-mode/suggest", HandlePlayerModeSuggestion)
        .WithName("PlayerModeSuggestion")
        .WithDescription("Suggest optimal player move based on current game state using AI analysis")
        .WithTags("AI Agents")
        .Produces<PlayerModeSuggestionResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .RequireSession(); // Issue #1446: Automatic session validation
    }

    private static void MapExplainStreamEndpoint(RouteGroupBuilder group)
    {
        // API-02: Streaming RAG Explain endpoint (SSE)
        // Migrated to CQRS: Uses StreamExplainQuery via MediatR (Issue #1186)
        group.MapPost("/agents/explain/stream", HandleExplainStream);
    }

    private static void MapQaStreamEndpoint(RouteGroupBuilder group)
    {
        // CHAT-01: Streaming QA endpoint (SSE)
        // Migrated to CQRS: Uses StreamQaQuery via MediatR (Issue #1186)
        // #4388: at most 2 open answers per user, shared with the other answer routes.
        group.MapPost("/agents/qa/stream", HandleQaStreamAsync)
            .RequireRateLimiting(RateLimitingServiceExtensions.AnswerOpenRequestsPolicy);
    }

    private static async Task<IResult> HandleQaStreamAsync(
        QaRequest req,
        HttpContext context,
        IMediator mediator,
        IOptions<FollowUpQuestionsConfiguration> followUpConfig, // CHAT-02
        ILogger<Program> logger,
        bool generateFollowUps = true, // CHAT-02: opt-in parameter (Issue #1188)
        CancellationToken ct = default)
    {
        var (authenticated, session, error) = context.TryGetActiveSession();
        if (!authenticated) return error!;

        // CONFIG-05: Check if streaming responses feature is enabled
        if (!await mediator.Send(new IsFeatureEnabledQuery("Features.StreamingResponses"), ct).ConfigureAwait(false))
        {
            return Results.Json(
                new { error = "feature_disabled", message = "Streaming responses are currently disabled", featureName = "Features.StreamingResponses" },
                statusCode: 403);
        }

        if (string.IsNullOrWhiteSpace(req.gameId))
        {
            return Results.BadRequest(new { error = "gameId is required" });
        }

        // CHAT-02: Apply global feature flag for follow-up questions
        var config = followUpConfig.Value;
        if (config == null)
        {
            logger.LogWarning("FollowUpQuestionsConfiguration is null, disabling follow-up generation");
            generateFollowUps = false;
        }
        else
        {
            generateFollowUps = generateFollowUps && config.Enabled;
        }

        var startTime = DateTime.UtcNow;
        logger.LogInformation("Streaming QA request from user {UserId} for game {GameId}: {Query}",
            session.Principal!.Subject.Id, req.gameId, req.query);

        // Set SSE headers
        context.Response.Headers["Content-Type"] = "text/event-stream";
        context.Response.Headers["Cache-Control"] = "no-cache";
        context.Response.Headers["Connection"] = "keep-alive";

        var streamContext = new QaStreamContext();

        try
        {
            await ExecuteQaStreamingAsync(req, context, mediator, logger, generateFollowUps, streamContext, session, ct).ConfigureAwait(false);
            logger.LogInformation("Streaming QA completed for game {GameId}, query: {Query}", req.gameId, req.query);
        }
        catch (OperationCanceledException ex)
        {
            logger.LogInformation(ex, "Streaming QA cancelled by client for game {GameId}, query: {Query}", req.gameId, req.query);
            streamContext.StreamStatus = "Cancelled";
            streamContext.StreamErrorMessage = "Client disconnected";
        }
        catch (RagOwnershipRequiredException ex)
        {
            // #4155: un diniego atteso, non un guasto. Gli header SSE sono gia' partiti, quindi non
            // puo' essere un 403: viaggia come evento Error con il proprio codice e il gioco, che la
            // chat usa per offrire la dichiarazione di possesso.
            logger.LogInformation(
                ex, "Streaming QA denied for game {GameId}: RAG ownership not declared", ex.GameId);
            streamContext.StreamStatus = "Error";
            streamContext.StreamErrorMessage = ex.Message;
            await TryWriteStreamErrorAsync(
                context, new StreamingError(ex.Message, ex.ErrorCode, ex.GameId), ct).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Do not catch general exception types
#pragma warning disable S125 // Sections of code should not be commented out
        // STREAMING BOUNDARY: Streaming generator boundary - must handle all errors gracefully without throwing
        // All expected exceptions are caught above; this ensures cleanup and error event on unexpected errors
#pragma warning restore S125
        catch (Exception ex)
        {
            // Top-level API endpoint handler: Catches all exceptions for SSE streaming endpoint
            // Sends error event to client stream, specific exception handling in service layer
            logger.LogError(ex, "Error during streaming QA for game {GameId}, query: {Query}", req.gameId, req.query);
            streamContext.StreamStatus = "Error";
            streamContext.StreamErrorMessage = ex.Message;

            await TryWriteStreamErrorAsync(
                context, new StreamingError($"An error occurred: {ex.Message}", "INTERNAL_ERROR"), ct).ConfigureAwait(false);
        }
#pragma warning restore CA1031

        await LogQaRequestAsync(req, context, mediator, logger, session, startTime, streamContext).ConfigureAwait(false);

        return Results.Empty;
    }

    /// <summary>
    /// Scrive un evento Error sullo stream gia' aperto. Se la scrittura fallisce il client se n'e'
    /// andato e non c'e' nessuno a cui dirlo: l'errore si ignora, lo stream si chiude comunque.
    /// </summary>
    private static async Task TryWriteStreamErrorAsync(HttpContext context, StreamingError error, CancellationToken ct)
    {
        try
        {
            var errorEvent = new RagStreamingEvent(StreamingEventType.Error, error, DateTime.UtcNow);
            var json = System.Text.Json.JsonSerializer.Serialize(errorEvent, SseJsonOptions);
            await context.Response.WriteAsync($"data: {json}\n\n", ct).ConfigureAwait(false);
            await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Do not catch general exception types
#pragma warning disable S125 // Sections of code should not be commented out
        // CLEANUP PATTERN: Cleanup operation - must not throw during disposal/cleanup
        // Error event sending failure is suppressed to ensure graceful stream termination
#pragma warning restore S125
        catch
        {
            // If we can't send error event, client connection is likely broken
        }
#pragma warning restore CA1031
    }

    private static async Task ExecuteQaStreamingAsync(
        QaRequest req,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        bool generateFollowUps,
        QaStreamContext streamContext,
        SessionStatusDto session,
        CancellationToken ct)
    {
        // CHAT-02: Follow-up question generation (fire-and-forget after Complete event)
        Task<IReadOnlyList<string>>? followUpTask = null;

        // #4389: «Continua» porta il gettone della risposta tagliata. Si riscatta qui, prima della
        // domanda: il gettone si consuma ora, e uno che non vale — falso, scaduto, già usato, altrui,
        // di un altro gioco, o non verificabile perché Redis non risponde — chiude lo stream con un
        // errore esplicito, senza che la domanda arrivi alla pipeline né al modello.
        RedeemedContinuation? continuation = null;
        if (!string.IsNullOrWhiteSpace(req.continuationToken))
        {
            continuation = await mediator.Send(
                new RedeemContinuationTokenCommand(req.continuationToken, session.Principal!.Subject.Id, req.gameId),
                ct).ConfigureAwait(false);
            if (continuation is null)
            {
                logger.LogInformation(
                    "Continuation refused for user {UserId} on game {GameId}: the token is not valid",
                    session.Principal!.Subject.Id, req.gameId);
                streamContext.StreamStatus = "Error";
                streamContext.StreamErrorMessage = RedeemContinuationTokenCommand.InvalidErrorMessage;
                await TryWriteStreamErrorAsync(
                    context,
                    new StreamingError(RedeemContinuationTokenCommand.InvalidErrorMessage, RedeemContinuationTokenCommand.InvalidErrorCode),
                    ct).ConfigureAwait(false);
                return;
            }

            // #4389: il registro porta la domanda della risposta tagliata. Il client la manda vuota, e
            // una riga con la domanda vuota non direbbe a cosa risponde il testo che registra.
            streamContext.Query = continuation.Grant.OriginalQuery;
        }

        var responseStyle = continuation is not null ? "continuation" : req.responseStyle;
        // Bug B5: thread the authenticated identity into the streaming query so the handler enforces
        // per-game RAG access (mirror the non-stream AskQuestion path). Subject.Id = the acting user;
        // EffectiveActor.Role = the role used for authorization (admin bypass), per Principal semantics.
        // Issue #4137: named arguments. The identity moved ahead of the optional
        // parameters when it became required, and a positional call would have silently
        // reshuffled every argument past it.
        var query = new StreamQaQuery(
            GameId: req.gameId,
            Query: req.query,
            UserId: session.Principal!.Subject.Id,
            UserRole: session.Principal!.EffectiveActor.Role,
            ThreadId: req.chatId,
            DocumentIds: req.documentIds,
            ResponseStyle: responseStyle,
            ReferencesAttached: req.referencesAttached,
            // #4389, #5367: la continuazione, con il thread e il messaggio che prolunga, viene dal gettone, non dal client.
            Continuation: continuation is null
                ? null
                : new AnswerContinuation(
                    continuation.Grant.OriginalQuery,
                    continuation.Grant.PartialAnswer,
                    continuation.Grant.ThreadId,
                    continuation.Grant.AnswerMessageId),
            AcceptLanguage: context.Request.Headers.AcceptLanguage.ToString()); // #4168: lingua delle domande brevi
        var tokenSent = false;
        await foreach (var evt in mediator.CreateStream(query, ct).ConfigureAwait(false))
        {
            // #4389 (decisione 3): il gettone torna valido solo se il gateway rifiuta prima del primo
            // token. Un annullamento del client esce da questo ciclo con un'eccezione e non arriva
            // qui; ogni altro errore, o un rifiuto dopo il primo token, lascia il gettone consumato.
            if (continuation is not null
                && !tokenSent
                && evt.Type == StreamingEventType.Error
                && evt.Data is StreamingError { errorCode: var errorCode }
                && IsGatewayRefusal(errorCode))
            {
                logger.LogInformation(
                    "The gateway refused a continuation of user {UserId} before the first token ({ErrorCode}): the token is handed back",
                    session.Principal!.Subject.Id, errorCode);
                await mediator.Send(new ReturnContinuationTokenCommand(continuation), ct).ConfigureAwait(false);
            }

            // Serialize event as JSON. #5367 (D5): l'evento Citations esce senza il testo del manuale; qui sotto
            // `evt` resta quello della pipeline, e il registro e i follow-up ne leggono ancora il testo.
            var json = System.Text.Json.JsonSerializer.Serialize(QaStreamWire.ForClient(evt), SseJsonOptions);

            // Write SSE format: "data: {json}\n\n"
            await context.Response.WriteAsync($"data: {json}\n\n", ct).ConfigureAwait(false);
            await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);

            // Track response data for logging and chat persistence
            // Issue #1186: Handlers now emit strongly-typed objects, not JsonElements
            if (evt.Type == StreamingEventType.Token && evt.Data is StreamingToken tokenData)
            {
                tokenSent = true;
                streamContext.AnswerBuilder.Append(tokenData.token);
            }
            else if (evt.Type == StreamingEventType.Citations && evt.Data is StreamingCitations citationsData)
            {
                streamContext.Snippets = citationsData.citations.ToList();
            }
            else if (evt.Type == StreamingEventType.Complete && evt.Data is StreamingComplete completeData)
            {
                streamContext.TotalTokens = completeData.totalTokens;
                streamContext.Confidence = completeData.confidence;
                // #4168: la versione del profilo e la lingua della risposta, per il registro.
                streamContext.ProfileVersionId = completeData.ProfileVersionId;
                streamContext.Language = completeData.Language;

                // CHAT-02: Start follow-up generation in parallel (fire-and-forget)
                // #4389: non per una continuazione. Sarebbe una chiamata al modello in più, fuori dalla
                // quota che la continuazione non consuma, con un prompt senza la domanda (il client la
                // manda vuota); e nessuna delle due viste della chat legge quell'evento dopo «Continua».
                if (generateFollowUps && followUpTask == null && continuation is null)
                {
                    var answer = streamContext.AnswerBuilder.ToString();
                    followUpTask = StartFollowUpGenerationAsync(
                        req.gameId, session.Principal!.Subject.Id, req.query, answer, streamContext.Snippets, mediator, logger, ct);
                }
            }
        }

        // CHAT-02: Wait for follow-up questions and send event
        if (followUpTask != null)
        {
            await SendFollowUpQuestionsEventAsync(followUpTask, context, req.gameId, logger, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// #4389: i rifiuti del gateway che arrivano prima del primo token e che non dipendono da chi chiede:
    /// il tetto di spesa (<c>AI_BUDGET_*</c>), nessun modello disponibile, e un modello del profilo fuori
    /// catalogo — un guasto di configurazione nostro, che per la decisione 3 non costa la continuazione
    /// all'utente. Un gettone consumato da uno di questi torna valido.
    /// </summary>
    private static bool IsGatewayRefusal(string? errorCode) =>
        errorCode is not null
        && (errorCode.StartsWith("AI_BUDGET_", StringComparison.Ordinal)
            || string.Equals(errorCode, Api.Services.LlmAnswerErrorCodes.ProviderUnavailable, StringComparison.Ordinal)
            || string.Equals(errorCode, Api.BoundedContexts.KnowledgeBase.Application.Services.LlmBudgetAdmission.ModelErrorCode, StringComparison.Ordinal));

    private static async Task LogQaRequestAsync(
        QaRequest req,
        HttpContext context,
        IMediator mediator,
        ILogger logger,
        SessionStatusDto session,
        DateTime startTime,
        QaStreamContext streamContext)
    {
        var answer = streamContext.AnswerBuilder.ToString();
        var latencyMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;

        // Log AI request using CQRS - Use CancellationToken.None to ensure logging completes even if request was cancelled
        var logCommand = new Api.BoundedContexts.Administration.Application.Commands.LogAiRequestCommand(
            UserId: session.Principal!.Subject.Id.ToString(),
            GameId: req.gameId,
            Endpoint: "qa-stream",
            Query: streamContext.Query ?? req.query, // #4389: per una continuazione, la domanda originale
            ResponseSnippet: answer?.Length > 500 ? answer.Substring(0, 500) : answer,
            LatencyMs: latencyMs,
            TokenCount: streamContext.TotalTokens,
            Confidence: streamContext.Confidence,
            Status: streamContext.StreamStatus,
            ErrorMessage: streamContext.StreamErrorMessage,
            IpAddress: context.Connection.RemoteIpAddress?.ToString(),
            UserAgent: context.Request.Headers.UserAgent.ToString(),
            CompletionTokens: streamContext.TotalTokens,
            // #1728: drill payload (chunks from retrieved snippets; breakdown
            // pending pipeline instrumentation)
            Chunks: MapSnippetsToChunks(streamContext.Snippets),
            ProfileVersionId: streamContext.ProfileVersionId,
            Language: streamContext.Language
        );
        await AiRequestLogSender.SendAsync(mediator, logCommand, logger, CancellationToken.None).ConfigureAwait(false);
    }
    private static async Task<IResult> HandleQaRequest(
        QaRequest req,
        HttpContext context,
        IMediator mediator, // DDD/CQRS: Use IMediator only
        IOptions<FollowUpQuestionsConfiguration> followUpConfig, // CHAT-02
        ILogger<Program> logger,
        bool bypassCache = false,
        bool generateFollowUps = true, // CHAT-02: opt-in parameter
        CancellationToken ct = default)
    {
        // Session validated by RequireSessionFilter
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

        if (string.IsNullOrWhiteSpace(req.gameId))
        {
            return Results.BadRequest(new { error = "gameId is required" });
        }

        var startTime = DateTime.UtcNow;
        var config = followUpConfig.Value;
        if (config == null)
        {
            logger.LogWarning("FollowUpQuestionsConfiguration is null, disabling follow-up generation");
            generateFollowUps = false;
        }
        else
        {
            generateFollowUps = generateFollowUps && config.Enabled; // Apply global feature flag
        }

        logger.LogInformation("QA request from user {UserId} for game {GameId}: {Query} (bypassCache: {BypassCache}, generateFollowUps: {GenerateFollowUps})",
            session.Principal!.Subject.Id, req.gameId, req.query, bypassCache, generateFollowUps);

        // DDD/CQRS Migration: Use AskQuestionQuery via IMediator instead of IRagService
        if (!Guid.TryParse(req.gameId, out var gameGuid))
        {
            return Results.BadRequest(new { error = "Invalid game ID format" });
        }

        var askQuery = new BoundedContexts.KnowledgeBase.Application.Queries.AskQuestionQuery(
            GameId: gameGuid,
            Question: req.query,
            ThreadId: null, // No thread context for legacy endpoint
            SearchMode: req.searchMode.ToString(),
            BypassCache: bypassCache,
            // Bug B5 (QA endpoints, plural): thread the authenticated identity so the handler's
            // per-game RAG access check fires (mirror the stream path + KnowledgeBaseEndpoints).
            // Subject.Id = acting user; EffectiveActor.Role = role for authz (admin bypass).
            UserId: session.Principal!.Subject.Id,
            UserRole: session.Principal!.EffectiveActor.Role,
            AcceptLanguage: context.Request.Headers.AcceptLanguage.ToString() // #4168
        );

        var qaResponse = await mediator.Send(askQuery, ct).ConfigureAwait(false);
        var latencyMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;

        // Map QaResponseDto to legacy QaResponse format (for backward compatibility)
        var resp = MapToLegacyQaResponse(qaResponse);

        // CHAT-02: Generate follow-up questions if enabled
        IReadOnlyList<string>? followUpQuestions = null;
        if (generateFollowUps)
        {
            followUpQuestions = await GenerateFollowUpQuestionsAsync(req.gameId, req.query, resp.answer, resp.snippets, mediator, ct).ConfigureAwait(false);
            if (followUpQuestions != null)
            {
                logger.LogInformation("Generated {Count} follow-up questions for game {GameId}", followUpQuestions.Count, req.gameId);
            }
        }

        // Create response with follow-up questions
        var finalResponse = new QaResponse(
            resp.answer,
            resp.snippets,
            resp.promptTokens,
            resp.completionTokens,
            resp.totalTokens,
            resp.confidence,
            resp.metadata,
            followUpQuestions, // CHAT-02
            qaResponse.ProfileVersionId, // #4168
            qaResponse.Language);

        logger.LogInformation("QA response delivered for game {GameId}", req.gameId);

        // AI-11: Build quality scores from handler-calculated metrics
        var qualityScores = BuildQualityScores(qaResponse, resp.snippets.Count, resp.answer);

        // AI-11: Debug logging for quality scores
        logger.LogInformation(
            "Quality scores - RAG: {RagConf:F3}, LLM: {LlmConf:F3}, Citation: {CitConf:F3}, Overall: {OverallConf:F3}, IsLowQuality: {IsLowQuality}",
            qualityScores.RagConfidence,
            qualityScores.LlmConfidence,
            qualityScores.CitationQuality,
            qualityScores.OverallConfidence,
            qualityScores.IsLowQuality);

        // ADM-01: Log AI request with AI-11 quality scores (using CQRS)
        await LogQaRequestAsync(session.Principal!.Subject.Id.ToString(), req.gameId, req.query, finalResponse, latencyMs,
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            context.Request.Headers.UserAgent.ToString(),
            qualityScores, mediator, logger, ct).ConfigureAwait(false);

        return Results.Json(finalResponse); // CHAT-02: Return response with follow-up questions
    }

    private static async Task<IResult> HandleExplainRequest(ExplainRequest req, HttpContext context, IMediator mediator, ILogger<Program> logger, CancellationToken ct)
    {
        // Session validated by RequireSessionFilter
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

        if (string.IsNullOrWhiteSpace(req.gameId))
        {
            return Results.BadRequest(new { error = "gameId is required" });
        }

        var startTime = DateTime.UtcNow;
        logger.LogInformation("Explain request from user {UserId} for game {GameId}: {Topic}",
            session.Principal!.Subject.Id, req.gameId, req.topic);

        // DDD/CQRS Migration: Use ExplainQuery via IMediator instead of IRagService
        if (!Guid.TryParse(req.gameId, out var gameGuid))
        {
            return Results.BadRequest(new { error = "Invalid game ID format" });
        }

        var explainQuery = new BoundedContexts.KnowledgeBase.Application.Queries.ExplainQuery(
            GameId: gameGuid,
            Topic: req.topic,
            UserId: session.Principal!.Subject.Id,
            UserRole: session.Principal!.EffectiveActor.Role,
            Language: "en"
        );

        var explainResponse = await mediator.Send(explainQuery, ct).ConfigureAwait(false);
        var latencyMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;

        // Map ExplainResponseDto to legacy ExplainResponse format (for backward compatibility)
        var outlineParts = explainResponse.Outline.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var mainTopic = outlineParts.Length > 0 ? outlineParts[0] : req.topic;
        var sections = outlineParts.Skip(1)
            .Select(s => s.TrimStart('•', ' ', '\t'))
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();

        var outline = new ExplainOutline(mainTopic, sections);

        var snippets = explainResponse.Citations.Select(c => new Snippet(
            text: c.Snippet,
            source: $"PDF:{c.DocumentId}",
            // `CitationDto.PageNumber` e' nullable (#3855: una citazione servita dalla cache puo' non
            // portare la pagina; #4819: ExplainQueryHandler la toglie a un documento che non sa dirla,
            // #4782) e `Snippet.page` lo e' dal passo 3 di #4819: nessuna pagina arriva come null, non come
            // uno 0 che i client dovrebbero indovinare.
            page: c.PageNumber,
            line: 0,
            score: (float)c.RelevanceScore
        )).ToList();

        var resp = new ExplainResponse(
            outline: outline,
            script: explainResponse.Script,
            citations: snippets,
            estimatedReadingTimeMinutes: (int)Math.Ceiling(explainResponse.EstimatedReadingTimeSeconds / 60.0),
            promptTokens: 0, // Not tracked in new handler
            completionTokens: 0,
            totalTokens: 0,
            confidence: explainResponse.Confidence
        );

        logger.LogInformation("Explain response delivered for game {GameId}, estimated {Minutes} min read",
            req.gameId, resp.estimatedReadingTimeMinutes);

        // ADM-01: Log AI request using CQRS
        var logCommand = new Api.BoundedContexts.Administration.Application.Commands.LogAiRequestCommand(
            UserId: session.Principal!.Subject.Id.ToString(),
            GameId: req.gameId,
            Endpoint: "explain",
            Query: req.topic,
            ResponseSnippet: resp.script?.Length > 500 ? resp.script.Substring(0, 500) : resp.script,
            LatencyMs: latencyMs,
            TokenCount: resp.totalTokens,
            Confidence: resp.confidence,
            Status: "Success",
            ErrorMessage: null,
            IpAddress: context.Connection.RemoteIpAddress?.ToString(),
            UserAgent: context.Request.Headers.UserAgent.ToString(),
            PromptTokens: resp.promptTokens,
            CompletionTokens: resp.completionTokens,
            Model: null,
            FinishReason: null,
            // #1728: drill payload (citations as chunks)
            Chunks: MapSnippetsToChunks(snippets)
        );
        await AiRequestLogSender.SendAsync(mediator, logCommand, logger, ct).ConfigureAwait(false);

        return Results.Json(resp);
    }

    private static async Task<IResult> HandleSetupGuide(
        SetupGuideRequest req,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var (authenticated, session, error) = context.TryGetActiveSession();
        if (!authenticated) return error!;

        // CONFIG-05: Check if setup guide generation feature is enabled
        if (!await mediator.Send(new IsFeatureEnabledQuery("Features.SetupGuideGeneration"), ct).ConfigureAwait(false))
        {
            return Results.Json(
                new { error = "feature_disabled", message = "Setup guide generation is currently unavailable", featureName = "Features.SetupGuideGeneration" },
                statusCode: 403);
        }

        if (string.IsNullOrWhiteSpace(req.gameId))
        {
            return Results.BadRequest(new { error = "gameId is required" });
        }

        // #2504: validate GUID format up-front, mirroring /agents/qa. Without this,
        // a malformed gameId silently degraded to generic default steps (HTTP 200)
        // instead of surfacing a 400 — masking frontend integration bugs.
        if (!Guid.TryParse(req.gameId, out _))
        {
            return Results.BadRequest(new { error = "Invalid game ID format" });
        }

        var startTime = DateTime.UtcNow;
        logger.LogInformation("Setup guide streaming request from user {UserId} for game {GameId}",
            session.Principal!.Subject.Id, req.gameId);

        // Set SSE headers for streaming
        context.Response.Headers["Content-Type"] = "text/event-stream";
        context.Response.Headers["Cache-Control"] = "no-cache";
        context.Response.Headers["Connection"] = "keep-alive";

        var streamContext = new SetupGuideStreamContext();

        try
        {
            // #4206: l'identità serve al cancello RAG dell'handler (ADR-096). Argomenti con nome, come
            // per StreamQaQuery: un parametro obbligatorio aggiunto non rimescola quelli dopo.
            var query = new StreamSetupGuideQuery(
                GameId: req.gameId,
                UserId: session.Principal!.Subject.Id,
                UserRole: session.Principal!.EffectiveActor.Role,
                PlayerCount: req.playerCount);
            await ExecuteSetupGuideStreamingAsync(query, context, mediator, streamContext, ct).ConfigureAwait(false);

            logger.LogInformation("Setup guide streaming completed for game {GameId}, {StepCount} steps, estimated {Minutes} min",
                req.gameId, streamContext.Steps.Count, streamContext.EstimatedTime);
        }
        catch (OperationCanceledException ex)
        {
            logger.LogInformation(ex, "Setup guide streaming cancelled by client for game {GameId}", req.gameId);
            streamContext.StreamStatus = "Cancelled";
            streamContext.StreamErrorMessage = "Client disconnected";
        }
        catch (RagOwnershipRequiredException ex)
        {
            // #4206: un diniego atteso, non un guasto. Come nello stream della chat, gli header SSE sono
            // già partiti: viaggia come evento Error con il proprio codice e il gioco.
            logger.LogInformation(
                ex, "Setup guide denied for game {GameId}: RAG ownership not declared", ex.GameId);
            streamContext.StreamStatus = "Error";
            streamContext.StreamErrorMessage = ex.Message;
            await TryWriteStreamErrorAsync(
                context, new StreamingError(ex.Message, ex.ErrorCode, ex.GameId), ct).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Do not catch general exception types
#pragma warning disable S125 // Sections of code should not be commented out
        // STREAMING BOUNDARY: Streaming generator boundary - must handle all errors gracefully without throwing
        // All expected exceptions are caught above; this ensures cleanup and error event on unexpected errors
#pragma warning restore S125
        catch (Exception ex)
        {
            // Top-level API endpoint handler: Catches all exceptions for SSE streaming endpoint
            // Sends error event to client stream, specific exception handling in service layer
            logger.LogError(ex, "Error during setup guide streaming for game {GameId}", req.gameId);
            streamContext.StreamStatus = "Error";
            streamContext.StreamErrorMessage = ex.Message;

            // Send error event if possible
            try
            {
                var errorEvent = new RagStreamingEvent(
                    StreamingEventType.Error,
                    new StreamingError($"An error occurred: {ex.Message}", "INTERNAL_ERROR"),
                    DateTime.UtcNow);
                var json = System.Text.Json.JsonSerializer.Serialize(errorEvent, SseJsonOptions);
                await context.Response.WriteAsync($"data: {json}\n\n", ct).ConfigureAwait(false);
                await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                // If we can't send error event, client connection is likely broken
            }
        }
#pragma warning restore CA1031

        var latencyMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
        await LogSetupGuideRequestAsync(req.gameId, session.Principal!.Subject.Id.ToString(), context, mediator, logger, streamContext, latencyMs, ct).ConfigureAwait(false);

        return Results.Empty;
    }

    private static async Task<IResult> HandleAgentFeedback(AgentFeedbackRequest req, HttpContext context, IMediator mediator, ILogger<Program> logger, CancellationToken ct)
    {
        // Session validated by RequireSessionFilter
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

        if (!string.Equals(req.userId, session.Principal!.Subject.Id.ToString(), StringComparison.Ordinal))
        {
            return Results.BadRequest(new { error = "Invalid user" });
        }

        if (string.IsNullOrWhiteSpace(req.messageId) || string.IsNullOrWhiteSpace(req.endpoint))
        {
            return Results.BadRequest(new { error = "messageId and endpoint are required" });
        }

        // ISSUE-1194: Error handling centralized in middleware + pipeline behavior
        // Issue #3352: Added comment support for detailed feedback
        await mediator.Send(new ProvideAgentFeedbackCommand
        {
            MessageId = req.messageId,
            Endpoint = req.endpoint,
            UserId = session.Principal!.Subject.Id.ToString(),
            Outcome = string.IsNullOrWhiteSpace(req.outcome) ? null : req.outcome,
            GameId = req.gameId,
            Comment = req.comment
        }, ct).ConfigureAwait(false);

        logger.LogInformation(
            "Recorded feedback {Outcome} for message {MessageId} on endpoint {Endpoint} by user {UserId}",
            req.outcome ?? "cleared",
            req.messageId,
            req.endpoint,
            session.Principal!.Subject.Id);

        return Results.Json(new { ok = true });
    }

    private static async Task<IResult> HandlePlayerModeSuggestion(
        PlayerModeSuggestionRequest req,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        // Session validated by RequireSessionFilter
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

        var startTime = DateTime.UtcNow;
        logger.LogInformation(
            "Player mode suggestion request from user {UserId} for game {GameId}",
            session.Principal!.Subject.Id,
            req.gameId);

        // Send command via MediatR
        var resp = await mediator.Send(new SuggestPlayerMoveCommand
        {
            GameId = req.gameId,
            GameState = req.gameState,
            Query = req.query,
            ChatThreadId = req.chatThreadId,
            UserId = session.Principal!.Subject.Id,
            UserRole = session.Principal!.EffectiveActor.Role
        }, ct).ConfigureAwait(false);

        logger.LogInformation(
            "Player move suggestion delivered in {Latency}ms: confidence {Confidence}, alternatives {AlternativeCount}",
            (int)(DateTime.UtcNow - startTime).TotalMilliseconds,
            resp.overallConfidence,
            resp.alternativeMoves?.Count ?? 0);

        return Results.Json(resp);
    }

    private static async Task<IResult> HandleExplainStream(ExplainRequest req, HttpContext context, IMediator mediator, ILogger<Program> logger, CancellationToken ct)
    {
        var (authenticated, session, error) = context.TryGetActiveSession();
        if (!authenticated) return error!;

        if (string.IsNullOrWhiteSpace(req.gameId))
        {
            return Results.BadRequest(new { error = "gameId is required" });
        }

        logger.LogInformation("Streaming explain request from user {UserId} for game {GameId}: {Topic}",
            session.Principal!.Subject.Id, req.gameId, req.topic);

        // Set SSE headers
        context.Response.Headers["Content-Type"] = "text/event-stream";
        context.Response.Headers["Cache-Control"] = "no-cache";
        context.Response.Headers["Connection"] = "keep-alive";

        try
        {
            var query = new StreamExplainQuery(req.gameId, req.topic);
            await ExecuteExplainStreamingAsync(query, context, mediator, ct).ConfigureAwait(false);

            logger.LogInformation("Streaming explain completed for game {GameId}, topic: {Topic}", req.gameId, req.topic);
        }
        catch (OperationCanceledException ex)
        {
            logger.LogInformation(ex, "Streaming explain cancelled by client for game {GameId}, topic: {Topic}", req.gameId, req.topic);
        }
#pragma warning disable CA1031 // Do not catch general exception types
#pragma warning disable S125 // Sections of code should not be commented out
        // STREAMING BOUNDARY: Streaming generator boundary - must handle all errors gracefully without throwing
        // All expected exceptions are caught above; this ensures cleanup and error event on unexpected errors
#pragma warning restore S125
        catch (Exception ex)
        {
            // Top-level API endpoint handler: Catches all exceptions for SSE streaming endpoint
            // Sends error event to client stream, specific exception handling in service layer
            logger.LogError(ex, "Error during streaming explain for game {GameId}, topic: {Topic}", req.gameId, req.topic);

            // Send error event if possible
            try
            {
                var errorEvent = new RagStreamingEvent(
                    StreamingEventType.Error,
                    new StreamingError($"An error occurred: {ex.Message}", "INTERNAL_ERROR"),
                    DateTime.UtcNow);
                var json = System.Text.Json.JsonSerializer.Serialize(errorEvent, SseJsonOptions);
                await context.Response.WriteAsync($"data: {json}\n\n", ct).ConfigureAwait(false);
                await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Do not catch general exception types
#pragma warning disable S125 // Sections of code should not be commented out
            // CLEANUP PATTERN: Cleanup operation - must not throw during disposal/cleanup
            // Error event sending failure is logged but suppressed to ensure graceful stream termination
#pragma warning restore S125
            catch
            {
                // If we can't send error event, client connection is likely broken
            }
#pragma warning restore CA1031
        }
#pragma warning restore CA1031

        return Results.Empty;
    }

    private sealed class QaStreamContext
    {
        /// <summary>#4389: la domanda da registrare quando non è quella della richiesta (una continuazione).</summary>
        public string? Query { get; set; }
        public StringBuilder AnswerBuilder { get; } = new();
        public int TotalTokens { get; set; }
        public double? Confidence { get; set; }
        public Guid? ProfileVersionId { get; set; }
        public string? Language { get; set; }
        public List<Snippet> Snippets { get; set; } = new();
        public string StreamStatus { get; set; } = "Success";
        public string? StreamErrorMessage { get; set; }
    }

    private sealed class SetupGuideStreamContext
    {
        public List<SetupGuideStep> Steps { get; } = new();
        public int TotalTokens { get; set; }
        public double? Confidence { get; set; }
        public int EstimatedTime { get; set; }
        public string StreamStatus { get; set; } = "Success";
        public string? StreamErrorMessage { get; set; }
    }

    // Helpers for HandleQaRequest
    private static async Task<IReadOnlyList<string>?> GenerateFollowUpQuestionsAsync(
        string gameId,
        string query,
        string answer,
        IReadOnlyList<Snippet> snippets, // Uses Snippet directly
        IMediator mediator,
        CancellationToken ct)
    {
        if (!Guid.TryParse(gameId, out var gameGuid))
            return null;
        var gameDto = await mediator.Send(new GetGameByIdQuery(gameGuid), ct).ConfigureAwait(false);

        if (gameDto != null && !string.IsNullOrEmpty(gameDto.Title))
        {
            return await mediator.Send(new GenerateFollowUpQuestionsQuery
            {
                OriginalQuestion = query,
                GeneratedAnswer = answer,
                RagContext = snippets,
                GameName = gameDto.Title,
                MaxQuestions = 5
            }, ct).ConfigureAwait(false);
        }
        return null;
    }

    /// <summary>
    /// Map QaResponseDto to legacy QaResponse format for backward compatibility.
    /// </summary>
    internal static QaResponse MapToLegacyQaResponse(QaResponseDto qaResponse)
    {
        var snippets = qaResponse.Sources.Select(src => new Snippet(
            text: src.TextContent,
            source: $"PDF:{src.VectorDocumentId}",
            // #4819: `SearchResultDto.PageNumber` is a plain number and 0 means none (Ask writes it for a document that
            // cannot vouch for its pages, #4782): on the wire that is `null`, as for the explanation.
            page: src.PageNumber > 0 ? src.PageNumber : null,
            line: 0,
            score: (float)src.RelevanceScore
        )).ToList();

        return new QaResponse(
            answer: qaResponse.Answer,
            snippets: snippets,
            confidence: qaResponse.OverallConfidence
        );
    }

    /// <summary>
    /// Build QualityScores from handler-calculated metrics.
    /// </summary>
    private static QualityScores BuildQualityScores(QaResponseDto qaResponse, int citationCount, string? answer)
    {
        var citationQuality = CalculateCitationQuality(citationCount, answer);

        return new QualityScores
        {
            RagConfidence = qaResponse.SearchConfidence,
            LlmConfidence = qaResponse.LlmConfidence,
            CitationQuality = citationQuality,
            OverallConfidence = qaResponse.OverallConfidence,
            IsLowQuality = qaResponse.IsLowQuality
        };
    }

    /// <summary>
    /// Calculate citation quality as ratio of citations to paragraphs.
    /// Simple heuristic: more citations relative to content = better quality.
    /// Capped at 1.0 (no penalty for over-citing).
    /// </summary>
    private static double CalculateCitationQuality(int citationCount, string? responseText)
    {
        if (string.IsNullOrWhiteSpace(responseText))
        {
            return 0.0;
        }

        // Count paragraphs (split by double newlines or single newlines)
        var paragraphs = responseText
            .Split(ParagraphSeparators, StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToArray();

        var paragraphCount = Math.Max(1, paragraphs.Length);

        // Calculate ratio and cap at 1.0
        return Math.Min(citationCount / (double)paragraphCount, 1.0);
    }

    private static async Task LogQaRequestAsync(
        string userId,
        string gameId,
        string query,
        QaResponse resp,
        int latencyMs,
        string ipAddress,
        string userAgent,
        QualityScores qualityScores,
        IMediator mediator,
        ILogger logger,
        CancellationToken ct)
    {
        string? model = null;
        string? finishReason = null;
        if (resp.metadata != null)
        {
            resp.metadata.TryGetValue("model", out model);
            resp.metadata.TryGetValue("finish_reason", out finishReason);
        }

        var logCommand = new LogAiRequestCommand(
            UserId: userId,
            GameId: gameId,
            Endpoint: "qa",
            Query: query,
            ResponseSnippet: resp.answer?.Length > 500 ? resp.answer.Substring(0, 500) : resp.answer,
            LatencyMs: latencyMs,
            TokenCount: resp.totalTokens,
            Confidence: resp.confidence,
            Status: "Success",
            ErrorMessage: null,
            IpAddress: ipAddress,
            UserAgent: userAgent,
            PromptTokens: resp.promptTokens,
            CompletionTokens: resp.completionTokens,
            Model: model,
            FinishReason: finishReason,
            QualityScores: qualityScores,
            // #1728: drill payload (snippets as chunks)
            Chunks: MapSnippetsToChunks(resp.snippets),
            ProfileVersionId: resp.profileVersionId,
            Language: resp.language
        );
        await AiRequestLogSender.SendAsync(mediator, logCommand, logger, ct).ConfigureAwait(false);
    }

    // Helpers for Streaming
    private static async Task<IReadOnlyList<string>> StartFollowUpGenerationAsync(
        string gameId,
        Guid userId,
        string query,
        string answer,
        List<Snippet> snippets,
        IMediator mediator,
        ILogger logger,
        CancellationToken ct)
    {
        try
        {
            if (!Guid.TryParse(gameId, out var gameGuid))
                return new List<string>().AsReadOnly();

            // #5367 (D10): il gioco può essere del catalogo o privato di chi chiede.
            var gameTitle = await QaFollowUps.GameTitleAsync(mediator, gameGuid, userId, ct).ConfigureAwait(false);

            if (gameTitle is null)
            {
                logger.LogWarning("Game {GameId} not found for follow-up generation", gameId);
                return new List<string>().AsReadOnly();
            }

            return await mediator.Send(new GenerateFollowUpQuestionsQuery
            {
                OriginalQuestion = query,
                GeneratedAnswer = answer,
                RagContext = snippets,
                GameName = gameTitle,
                MaxQuestions = QaFollowUps.MaxQuestions
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error generating follow-up questions");
            return new List<string>().AsReadOnly();
        }
    }

    private static async Task SendFollowUpQuestionsEventAsync(
        Task<IReadOnlyList<string>> followUpTask,
        HttpContext context,
        string gameId,
        ILogger logger,
        CancellationToken ct)
    {
        var followUpQuestions = await followUpTask.ConfigureAwait(false);
        if (followUpQuestions != null && followUpQuestions.Count > 0)
        {
            var followUpEvent = new RagStreamingEvent(
                StreamingEventType.FollowUpQuestions,
                new StreamingFollowUpQuestions(followUpQuestions),
                DateTime.UtcNow);
            var followUpJson = System.Text.Json.JsonSerializer.Serialize(followUpEvent, SseJsonOptions);
            await context.Response.WriteAsync($"data: {followUpJson}\n\n", ct).ConfigureAwait(false);
            await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);

            logger.LogInformation("Sent {Count} follow-up questions for game {GameId}",
                followUpQuestions.Count, gameId);
        }
    }

    private static async Task ExecuteSetupGuideStreamingAsync(
        StreamSetupGuideQuery query,
        HttpContext context,
        IMediator mediator,
        SetupGuideStreamContext streamContext,
        CancellationToken ct)
    {
        await foreach (var evt in mediator.CreateStream(query, ct).ConfigureAwait(false))
        {
            // Serialize event as JSON
            var json = System.Text.Json.JsonSerializer.Serialize(evt, SseJsonOptions);

            // Write SSE format: "data: {json}\n\n"
            await context.Response.WriteAsync($"data: {json}\n\n", ct).ConfigureAwait(false);
            await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);

            // Track data for chat persistence and logging
            if (evt.Type == StreamingEventType.SetupStep && evt.Data is System.Text.Json.JsonElement stepElement)
            {
                var stepData = System.Text.Json.JsonSerializer.Deserialize<StreamingSetupStep>(stepElement.GetRawText());
                if (stepData?.step != null)
                {
                    streamContext.Steps.Add(stepData.step);
                }
            }
            else if (evt.Type == StreamingEventType.Complete && evt.Data is System.Text.Json.JsonElement completeElement)
            {
                var completeData = System.Text.Json.JsonSerializer.Deserialize<StreamingComplete>(completeElement.GetRawText());
                if (completeData != null)
                {
                    streamContext.EstimatedTime = completeData.estimatedReadingTimeMinutes;
                    streamContext.TotalTokens = completeData.totalTokens;
                    streamContext.Confidence = completeData.confidence;
                }
            }
        }
    }

#pragma warning disable S1172 // Unused method parameters - CancellationToken intentionally ignored, using CancellationToken.None for logging
    private static async Task LogSetupGuideRequestAsync(
        string gameId,
        string userId,
        HttpContext context,
        IMediator mediator,
        ILogger logger,
        SetupGuideStreamContext streamContext,
        int latencyMs,
        CancellationToken _)
#pragma warning restore S1172
    {
        var responseSnippet = streamContext.Steps.Count > 0
            ? string.Join("; ", streamContext.Steps.Take(3).Select(s => s.instruction))
            : "No steps generated";
        if (responseSnippet.Length > 500)
        {
            responseSnippet = responseSnippet.Substring(0, 500);
        }

        // Log AI request using CQRS - Use CancellationToken.None to ensure logging completes even if request was cancelled
        var logCommand = new Api.BoundedContexts.Administration.Application.Commands.LogAiRequestCommand(
            UserId: userId,
            GameId: gameId,
            Endpoint: "setup-stream",
            Query: "setup_guide",
            ResponseSnippet: responseSnippet,
            LatencyMs: latencyMs,
            TokenCount: streamContext.TotalTokens,
            Confidence: streamContext.Confidence,
            Status: streamContext.StreamStatus,
            ErrorMessage: streamContext.StreamErrorMessage,
            IpAddress: context.Connection.RemoteIpAddress?.ToString(),
            UserAgent: context.Request.Headers.UserAgent.ToString(),
            PromptTokens: 0, // Not tracked in streaming
            CompletionTokens: streamContext.TotalTokens
        );
        await AiRequestLogSender.SendAsync(mediator, logCommand, logger, CancellationToken.None).ConfigureAwait(false);
    }
    private static async Task ExecuteExplainStreamingAsync(
        StreamExplainQuery query,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        await foreach (var evt in mediator.CreateStream(query, ct).ConfigureAwait(false))
        {
            var json = System.Text.Json.JsonSerializer.Serialize(evt, SseJsonOptions);
            await context.Response.WriteAsync($"data: {json}\n\n", ct).ConfigureAwait(false);
            await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);
        }
    }
}
