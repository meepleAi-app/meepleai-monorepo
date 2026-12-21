using Api.BoundedContexts.Authentication.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.ContextEngineering.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.ContextEngineering.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.DTOs;

using Api.BoundedContexts.KnowledgeBase.Application.Commands.UpdateKbDocMetadata;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.CrossGameStreamQa;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetGameDocuments;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetKbChunkById;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetKbChunks;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetKbDocumentById;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetMyConversations;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetRecentKbDocs;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.GlobalKbSearch;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.ListUserKbDocs;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.SearchKbChunks;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.Extensions;
using Api.Services;
using Api.Helpers;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Serialization;
using Api.Middleware;
using Api.Models;
using MediatR;
using Microsoft.AspNetCore.Mvc;

#pragma warning disable MA0048 // File name must match type name - Contains Interface with supporting types
namespace Api.Routing;

/// <summary>
/// DDD-PHASE3: KnowledgeBase bounded context endpoints.
/// Provides vector search and RAG Q&amp;A via CQRS handlers.
/// </summary>
internal static class KnowledgeBaseEndpoints
{
    public static RouteGroupBuilder MapKnowledgeBaseEndpoints(this RouteGroupBuilder group)
    {
        MapStatusEndpoint(group);
        MapSearchEndpoint(group);
        MapGlobalSearchEndpoint(group);
        MapAskEndpoint(group);
        MapGlobalAskStreamEndpoint(group);
        MapChatLookupEndpoints(group);
        MapChatHistoryEndpoints(group);
        MapChatLifecycleEndpoints(group);
        MapChatStateEndpoints(group);
        MapChatUpdateEndpoints(group);
        MapChatMessageEndpoints(group);
        MapChatExportEndpoints(group);
        MapContextEngineeringEndpoints(group);
        MapSharedGameKbStatusEndpoint(group);
        MapGameDocumentsEndpoint(group);
        MapKbDocumentEndpoints(group);
        MapUserKbDocsEndpoint(group);

        return group;
    }

    private static void MapStatusEndpoint(RouteGroupBuilder group)
    {
        // Issue #4065: RAG readiness polling endpoint
        group.MapGet("/knowledge-base/{gameId:guid}/status", HandleGetKnowledgeBaseStatus)
            .WithName("GetKnowledgeBaseStatus")
            .RequireSession()
            .WithTags("KnowledgeBase")
            .WithSummary("Get embedding status for a game")
            .WithDescription("Returns the embedding pipeline status (Pending, Extracting, Chunking, Embedding, Completed, Failed) for the most recent PDF of a game.")
            .Produces<KnowledgeBaseStatusDto>()
            .Produces(StatusCodes.Status404NotFound);
    }

    private static void MapSearchEndpoint(RouteGroupBuilder group)
    {
        // DDD-PHASE3: Vector/hybrid search endpoint using MediatR
        group.MapPost("/knowledge-base/search", HandleSearch)
        .WithName("KnowledgeBaseSearch")
        .RequireSession()
        .WithTags("KnowledgeBase");
    }

    private static void MapGlobalSearchEndpoint(RouteGroupBuilder group)
    {
        // Issue #1661 (PR-1 Task 5): Cross-game RBAC-filtered knowledge base search.
        group.MapPost("/knowledge-base/search/global", HandleGlobalSearch)
            .WithName("GlobalKbSearch")
            .RequireSession()
            .WithTags("KnowledgeBase")
            .WithSummary("Cross-game knowledge base search (RBAC-filtered, optional facets)")
            .WithDescription(
                "Searches the knowledge base across all games accessible to the authenticated user " +
                "(public games + library-owned games). Admins see all games. " +
                "Returns ranked results with cursor-based pagination (hasMore + nextCursor). " +
                "\n\n" +
                "Optional facets narrow within the RBAC-accessible set (Issue #1686 / canonical D-1..D-2):\n" +
                "- `DocType` (list, max 10): canonical PdfDocumentEntity.DocumentType allowlist " +
                "{ base, expansion, errata, homerule } — case-insensitive.\n" +
                "- `GameId` (single Guid): narrows to that single SharedGame.Id if accessible; " +
                "non-accessible IDs are silently dropped (200 empty, no info leak).\n" +
                "- `Language` (single string): ISO 639-1 allowlist { en, it, de, fr, es } — case-insensitive.\n" +
                "Empty list ≡ null (no filter). Combined facets are AND-ed. " +
                "Unknown values → 422 with allowlist enumerated in the error message.\n\n" +
                "Example request body (Issue #1731 / D-15):\n" +
                "```json\n" +
                "{\n" +
                "  \"query\": \"movement rules\",\n" +
                "  \"limit\": 20,\n" +
                "  \"docType\": [\"base\", \"expansion\"],\n" +
                "  \"gameId\": \"3fa85f64-5717-4562-b3fc-2c963f66afa6\",\n" +
                "  \"language\": \"it\"\n" +
                "}\n" +
                "```\n\n" +
                "Issues: #1661, #1686, #1731.")
            .Produces<GlobalKbSearchResponseDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> HandleGlobalSearch(
        GlobalKbSearchRequest request,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session.Principal!.Subject.Id;
        var role = session.Principal!.EffectiveActor.Role;

        if (!Enum.TryParse<UserRole>(role, ignoreCase: true, out var userRole))
        {
            userRole = UserRole.User;
        }

        logger.LogInformation(
            "[GlobalKbSearch] Cross-game search from user {UserId} (role={Role}): {Query}",
            userId, role, request.Query);

        var query = new GlobalKbSearchQuery(
            Query: request.Query,
            Limit: request.Limit,
            Cursor: request.Cursor,
            Mode: request.Mode ?? SearchMode.Hybrid,
            MinScore: request.MinScore ?? 0.0,
            UserId: userId,
            Role: userRole,
            DocType: request.DocType,
            GameId: request.GameId,
            Language: request.Language);

        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static void MapAskEndpoint(RouteGroupBuilder group)
    {
        // DDD-PHASE3: RAG Q&amp;A endpoint using MediatR
        group.MapPost("/knowledge-base/ask", HandleAsk)
        .WithName("KnowledgeBaseAsk")
        .RequireRateLimiting(RateLimitingServiceExtensions.AnswerOpenRequestsPolicy) // #4388: at most 2 open answers per user
        .RequireSession()
        .WithTags("KnowledgeBase");
    }

    private static void MapGlobalAskStreamEndpoint(RouteGroupBuilder group)
    {
        // Issue #1661 PR-2 Task 9: Cross-game SSE ask endpoint.
        // Streams RagStreamingEvents (StateUpdate → Citations → Token* → Complete) for
        // a natural-language question across all RBAC-accessible games for the caller.
        // Emits text/event-stream; honors EC-3 client-disconnect via CancellationToken.
        group.MapPost("/knowledge-base/ask/global", HandleGlobalAskStream)
            .WithName("GlobalKbAskStream")
            .RequireRateLimiting(RateLimitingServiceExtensions.AnswerOpenRequestsPolicy) // #4388: at most 2 open answers per user
            .RequireSession()
            .WithTags("KnowledgeBase")
            .WithSummary("Cross-game knowledge base SSE ask (RBAC-filtered)")
            .WithDescription(
                "Streams a RAG answer to the provided question across all games accessible to the " +
                "authenticated user (public games + library-owned games). Admins see all games. " +
                "Emits Server-Sent Events with the RagStreamingEvent wire format: " +
                "StateUpdate → Citations → Token* → Complete (or Error on failure). " +
                "Honors EC-3: cancelling the HTTP request stops the LLM stream cleanly. " +
                "Issue #1661 PR-2.")
            .Produces(StatusCodes.Status200OK)              // text/event-stream
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> HandleGlobalAskStream(
        GlobalKbAskRequest request,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session.Principal!.Subject.Id;
        var role = session.Principal!.EffectiveActor.Role;

        if (!Enum.TryParse<UserRole>(role, ignoreCase: true, out var userRole))
            userRole = UserRole.User;

        // Minimal validation: query must not be empty
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            return Results.UnprocessableEntity(new { error = "query is required" });
        }

        logger.LogInformation(
            "[GlobalKbAsk] Cross-game ask from user {UserId} (role={Role}): {Query}",
            userId, role, request.Query);

        // Set SSE headers — must be set before writing the body
        context.Response.Headers["Content-Type"] = "text/event-stream";
        context.Response.Headers["Cache-Control"] = "no-cache";
        context.Response.Headers["Connection"] = "keep-alive";

        // EC-3: use HttpContext.RequestAborted so client disconnect stops the LLM stream
        var streamCt = context.RequestAborted;

        try
        {
            var query = new CrossGameStreamQaQuery(
                Query: request.Query,
                UserId: userId,
                Role: userRole,
                AgentLanguage: request.Language,
                AcceptLanguage: context.Request.Headers.AcceptLanguage.ToString()); // #4168

            await foreach (var evt in mediator.CreateStream(query, streamCt).ConfigureAwait(false))
            {
                if (streamCt.IsCancellationRequested)
                    break;

                var json = System.Text.Json.JsonSerializer.Serialize(evt, SseJsonOptions.Default);
                await context.Response.WriteAsync($"data: {json}\n\n", streamCt).ConfigureAwait(false);
                await context.Response.Body.FlushAsync(streamCt).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException ex)
        {
            logger.LogInformation(ex,
                "[GlobalKbAsk] Stream cancelled by client for user {UserId}", userId);
        }
#pragma warning disable CA1031 // SSE endpoint must handle all errors gracefully
        catch (Exception ex)
        {
            logger.LogError(ex,
                "[GlobalKbAsk] Error during ask stream for user {UserId}", userId);

            try
            {
                var errorEvent = new RagStreamingEvent(
                    StreamingEventType.Error,
                    new StreamingError("An internal error occurred. See server logs for details.", "INTERNAL_ERROR"),
                    DateTime.UtcNow);
                var json = System.Text.Json.JsonSerializer.Serialize(errorEvent, SseJsonOptions.Default);
                await context.Response.WriteAsync($"data: {json}\n\n", CancellationToken.None).ConfigureAwait(false);
                await context.Response.Body.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Cleanup: if error event fails, client is disconnected
            catch
            {
                // Client connection broken — nothing more we can do
            }
#pragma warning restore CA1031
        }
#pragma warning restore CA1031

        return Results.Empty;
    }

    private static void MapChatLookupEndpoints(RouteGroupBuilder group)
    {
        // CHAT-THREAD-02: Get chat thread by ID
        group.MapGet("/chat-threads/{threadId:guid}", HandleGetChatThreadById)
        .WithName("GetChatThreadById")
        .RequireSession()
        .WithTags("ChatThreads");

        // CHAT-THREAD-03: Get threads by game
        group.MapGet("/chat-threads", HandleGetChatThreadsByGame)
        .WithName("GetChatThreadsByGame")
        .RequireSession()
        .WithTags("ChatThreads");
    }

    private static void MapChatHistoryEndpoints(RouteGroupBuilder group)
    {
        // CHAT-HISTORY-01: Get user's chat history for dashboard (Issue #2026)
        group.MapGet("/knowledge-base/my-chats", HandleGetMyChatHistory)
        .WithName("GetMyChatHistory")
        .RequireSession()
        .WithTags("ChatThreads")
        .WithDescription("Retrieve user's chat history for dashboard display (optimized, lightweight)");

        // Issue #4362: Get user's chat threads with filtering and pagination
        group.MapGet("/chat-threads/my", HandleGetMyFilteredThreads)
        .WithName("GetMyFilteredThreads")
        .RequireSession()
        .WithTags("ChatThreads")
        .WithDescription("Retrieve user's chat threads with filtering by agentType, gameId, status, and search");

        // #5367 (D9): «Le tue conversazioni», una riga per thread col suo gioco
        group.MapGet("/chat-threads/conversations", HandleGetMyConversations)
        .WithName("GetMyConversations")
        .RequireSession()
        .WithTags("ChatThreads")
        .Produces<ChatConversationListDto>(200);
    }

    private static void MapChatLifecycleEndpoints(RouteGroupBuilder group)
    {
        // CHAT-THREAD-01: Create chat thread
        group.MapPost("/chat-threads", HandleCreateChatThread)
        .WithName("CreateChatThread")
        .RequireSession()
        .WithTags("ChatThreads");

        // ISSUE-1184: Delete chat thread
        group.MapDelete("/chat-threads/{threadId:guid}", HandleDeleteChatThread)
        .WithName("DeleteChatThread")
        .RequireSession()
        .WithTags("ChatThreads");
    }

    private static void MapChatStateEndpoints(RouteGroupBuilder group)
    {
        // CHAT-THREAD-05: Close chat thread
        group.MapPost("/chat-threads/{threadId:guid}/close", HandleCloseThread)
        .WithName("CloseThread")
        .RequireSession()
        .WithTags("ChatThreads");

        // CHAT-THREAD-06: Reopen chat thread
        group.MapPost("/chat-threads/{threadId:guid}/reopen", HandleReopenThread)
        .WithName("ReopenThread")
        .RequireSession()
        .WithTags("ChatThreads");
    }

    private static void MapChatUpdateEndpoints(RouteGroupBuilder group)
    {
        // ISSUE-2257: Update chat thread title
        group.MapPatch("/chat-threads/{threadId:guid}", HandleUpdateChatThreadTitle)
        .WithName("UpdateChatThreadTitle")
        .RequireSession()
        .WithTags("ChatThreads");

        // ISSUE-4465: Switch agent type mid-conversation
        group.MapPatch("/chat-threads/{threadId:guid}/agent", HandleSwitchThreadAgent)
        .WithName("SwitchThreadAgent")
        .RequireSession()
        .WithTags("ChatThreads");
    }

    private static void MapChatMessageEndpoints(RouteGroupBuilder group)
    {
        // CHAT-THREAD-04: Add message to thread
        group.MapPost("/chat-threads/{threadId:guid}/messages", HandleAddMessageToThread)
        .WithName("AddMessageToThread")
        .RequireSession()
        .WithTags("ChatThreads");

        // ISSUE-1184: Update message in thread
        group.MapPut("/chat-threads/{threadId:guid}/messages/{messageId:guid}", HandleUpdateChatMessage)
        .WithName("UpdateChatMessage")
        .RequireSession()
        .WithTags("ChatThreads");

        // #5231: the whole answer of the assistant after «Continua», in the same message
        group.MapPut("/chat-threads/{threadId:guid}/messages/{messageId:guid}/answer", HandleReplaceAssistantAnswer)
        .WithName("ReplaceAssistantAnswer")
        .RequireSession()
        .WithTags("ChatThreads");

        // ISSUE-1184: Delete message from thread
        group.MapDelete("/chat-threads/{threadId:guid}/messages/{messageId:guid}", HandleDeleteChatMessage)
        .WithName("DeleteChatMessage")
        .RequireSession()
        .WithTags("ChatThreads");
    }

    private static void MapChatExportEndpoints(RouteGroupBuilder group)
    {
        // ISSUE-860: Export chat thread (DDD implementation)
        group.MapGet("/chat-threads/{threadId:guid}/export", HandleExportChatThread)
        .WithName("ExportChatThread")
        .RequireSession()
        .WithTags("ChatThreads")
        .Produces<string>(200, "application/json", "text/markdown")
        .ProducesProblem(400)
        .ProducesProblem(404)
        .ProducesProblem(403)
        .ProducesProblem(500);
    }

    private static async Task<IResult> HandleGetKnowledgeBaseStatus(
        Guid gameId,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

        logger.LogDebug("GetKnowledgeBaseStatus for game {GameId} by user {UserId}",
            gameId, session!.Principal!.Subject.Id);

        var query = new GetKnowledgeBaseStatusQuery(
            gameId,
            session.Principal!.Subject.Id,
            session.Principal!.EffectiveActor.Role);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        if (result is null)
        {
            return Results.NotFound(new { error = "Knowledge base status not found" });
        }

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleSearch(
        KnowledgeBaseSearchRequest req,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

        if (!Guid.TryParse(req.gameId, out var gameId))
        {
            return Results.BadRequest(new { error = "Invalid gameId format" });
        }

        var queryError = QueryValidator.ValidateQuery(req.query);
        if (queryError != null)
        {
            return Results.BadRequest(new { error = queryError });
        }

        logger.LogInformation(
            "KnowledgeBase search request from user {UserId} for game {GameId}: {Query}",
            session!.Principal!.Subject.Id, gameId, req.query);

        var query = new SearchQuery(
            GameId: gameId,
            Query: req.query,
            Access: SearchAccess.OfUser(session!.Principal!.Subject.Id, session.Principal!.EffectiveActor.Role),
            TopK: req.topK ?? 5,
            MinScore: req.minScore ?? 0.55,
            SearchMode: req.searchMode ?? "hybrid",
            Language: req.language ?? "en"
        );

        var results = await mediator.Send(query, ct).ConfigureAwait(false);

        logger.LogInformation(
            "KnowledgeBase search completed: {ResultCount} results found",
            results.Count);

        return Results.Ok(new
        {
            success = true,
            results = results,
            count = results.Count,
            searchMode = query.SearchMode
        });
    }

    private static async Task<IResult> HandleAsk(
        KnowledgeBaseAskRequest req,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        logger.LogDebug("[KnowledgeBase.Ask] HandleAsk ENTRY - gameId: {GameId}, query: {Query}",
            req.gameId, req.query?.Substring(0, Math.Min(50, req.query?.Length ?? 0)));

        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        logger.LogDebug("[KnowledgeBase.Ask] Session retrieved - UserId: {UserId}", session?.Principal?.Subject?.Id);

        if (!Guid.TryParse(req.gameId, out var gameId))
        {
            logger.LogWarning("[KnowledgeBase.Ask] Invalid gameId format: {GameId}", req.gameId);
            return Results.BadRequest(new { error = "Invalid gameId format" });
        }

        var queryError = QueryValidator.ValidateQuery(req.query);
        if (queryError != null)
        {
            logger.LogWarning("[KnowledgeBase.Ask] Query validation failed: {Error}", queryError);
            return Results.BadRequest(new { error = queryError });
        }

        logger.LogInformation(
            "[KnowledgeBase.Ask] Q&A request from user {UserId} for game {GameId}: {Query}",
            session!.Principal!.Subject.Id, gameId, req.query);

        var query = new AskQuestionQuery(
            GameId: gameId,
            Question: req.query!,  // Already validated by QueryValidator above
            Language: req.language,
            BypassCache: req.bypassCache ?? false,
            UserId: session!.Principal!.Subject.Id,
            UserRole: session.Principal!.EffectiveActor.Role,
            AcceptLanguage: context.Request.Headers.AcceptLanguage.ToString() // #4168
        );

        logger.LogDebug("[KnowledgeBase.Ask] Sending AskQuestionQuery to mediator...");
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var response = await mediator.Send(query, ct).ConfigureAwait(false);
        stopwatch.Stop();

        logger.LogInformation(
            "[KnowledgeBase.Ask] Q&A completed in {ElapsedMs}ms: Confidence={Confidence}, IsLowQuality={IsLowQuality}",
            stopwatch.ElapsedMilliseconds, response.OverallConfidence, response.IsLowQuality);

        return Results.Ok(new
        {
            success = true,
            answer = response.Answer,
            sources = response.Sources,
            searchConfidence = response.SearchConfidence,
            llmConfidence = response.LlmConfidence,
            overallConfidence = response.OverallConfidence,
            isLowQuality = response.IsLowQuality,
            citations = response.Citations,
            profileVersionId = response.ProfileVersionId, // #4168
            language = response.Language
        });
    }

    private static async Task<IResult> HandleGetMyChatHistory(
        [FromQuery] int skip,
        [FromQuery] int take,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        const int DEFAULT_PAGE_SIZE = 50;
        const int MAX_PAGE_SIZE = 100;
        const int MAX_SKIP = 10000;

        var session = context.Items[nameof(SessionStatusDto)] as SessionStatusDto;
        if (session?.Principal?.Subject?.Id is not Guid userId)
        {
            logger.LogWarning("GetMyChatHistory called without valid session");
            return Results.Unauthorized();
        }

        var safeSkip = skip < 0 ? 0 : Math.Min(skip, MAX_SKIP);
        var safeTake = take <= 0 ? DEFAULT_PAGE_SIZE : Math.Min(take, MAX_PAGE_SIZE);

        if (skip > MAX_SKIP)
        {
            logger.LogWarning("User {UserId} attempted excessive skip ({Skip}), capped at {Max}", userId, skip, MAX_SKIP);
        }

        logger.LogInformation("Fetching chat history for user {UserId} (skip: {Skip}, take: {Take})", userId, safeSkip, safeTake);

        try
        {
            var query = new GetMyChatHistoryQuery(userId, safeSkip, safeTake);
            var result = await mediator.Send(query, ct).ConfigureAwait(false);

            return Results.Ok(new
            {
                threads = result.Chats,
                count = result.TotalCount,
                page = new
                {
                    skip = safeSkip,
                    take = safeTake,
                    hasMore = safeSkip + result.Chats.Count < result.TotalCount
                }
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to fetch chat history for user {UserId}", userId);
            return Results.Problem("Failed to load chat history");
        }
    }

    /// <summary>
    /// Issue #4362: Get user's chat threads with filtering and pagination.
    /// Supports agentType, gameId, status, and search filters.
    /// </summary>
    private static async Task<IResult> HandleGetMyFilteredThreads(
        [FromQuery] Guid? gameId,
        [FromQuery] string? agentType,
        [FromQuery] string? status,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        HttpContext context = null!,
        IMediator mediator = null!,
        CancellationToken ct = default)
    {
        var session = context.Items[nameof(SessionStatusDto)] as SessionStatusDto;
        if (session?.Principal?.Subject?.Id is not Guid userId)
        {
            return Results.Unauthorized();
        }

        var safePage = Math.Max(1, page);
        var safePageSize = Math.Clamp(pageSize, 1, 100);

        var query = new GetUserChatThreadsQuery(
            UserId: userId,
            GameId: gameId,
            AgentType: agentType,
            Status: status,
            Search: search,
            Page: safePage,
            PageSize: safePageSize
        );

        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        return Results.Ok(result);
    }

    /// <summary>
    /// #5367 (D9): «Le tue conversazioni». Il gestore riporta la pagina ad almeno 1 e la dimensione fra 1 e 100.
    /// </summary>
    private static async Task<IResult> HandleGetMyConversations(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        HttpContext context = null!,
        IMediator mediator = null!,
        CancellationToken ct = default)
    {
        var session = context.Items[nameof(SessionStatusDto)] as SessionStatusDto;
        if (session?.Principal?.Subject?.Id is not Guid userId)
        {
            return Results.Unauthorized();
        }

        var result = await mediator.Send(new GetMyConversationsQuery(userId, page, pageSize), ct).ConfigureAwait(false);

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetChatThreadById(
        Guid threadId,
        HttpContext context,
        IMediator mediator,
                CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

        var query = new GetChatThreadByIdQuery(threadId);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        if (result == null)
        {
            return Results.NotFound(new { error = "Thread not found" });
        }

        var userId = session!.Principal!.Subject.Id;

        if (result.UserId != userId &&
            !session!.RequireRole(UserRole.Admin).IsAuthorized)
        {
            return Results.Forbid();
        }

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetChatThreadsByGame(
        [FromQuery] Guid? gameId,
        HttpContext context,
        IMediator mediator,
                CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

        if (gameId.HasValue)
        {
            var userId = session!.Principal!.Subject.Id;
            var query = new GetChatThreadsByGameQuery(gameId.Value, userId);
            var results = await mediator.Send(query, ct).ConfigureAwait(false);
            return Results.Ok(new { threads = results, count = results.Count });
        }
        else
        {
            return Results.BadRequest(new { error = "gameId query parameter required" });
        }
    }

    private static async Task<IResult> HandleCreateChatThread(
        CreateChatThreadRequest req,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;

        logger.LogInformation("Creating chat thread for user {UserId}, game {GameId}", userId, req.GameId);

        var command = new CreateChatThreadCommand(
            UserId: userId,
            GameId: req.GameId,
            PrivateGameId: req.PrivateGameId,
            Title: req.Title,
            InitialMessage: req.InitialMessage,
            AgentId: req.AgentId,
            AgentType: req.AgentType, // Issue #4362
            UserRole: session.Principal!.EffectiveActor.Role,
            SelectedKnowledgeBaseIds: req.SelectedKnowledgeBaseIds
        );

        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Created($"/api/v1/chat-threads/{result.Id}", result);
    }

    private static async Task<IResult> HandleDeleteChatThread(
        Guid threadId,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;

        var command = new DeleteChatThreadCommand(threadId, userId);
        await mediator.Send(command, ct).ConfigureAwait(false);

        logger.LogInformation("User {UserId} deleted thread {ThreadId}", userId, threadId);

        return Results.NoContent();
    }

    private static async Task<IResult> HandleCloseThread(
        Guid threadId,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;

        // Verify thread ownership before mutation
        var threadQuery = new GetChatThreadByIdQuery(threadId);
        var existingThread = await mediator.Send(threadQuery, ct).ConfigureAwait(false);

        if (existingThread == null)
        {
            return Results.NotFound(new { error = "Thread not found" });
        }

        if (existingThread.UserId != userId &&
            !session!.RequireRole(UserRole.Admin).IsAuthorized)
        {
            logger.LogWarning("User {UserId} denied access to close thread {ThreadId} (owner: {OwnerId})",
                userId, threadId, existingThread.UserId);
            return Results.Forbid();
        }

        var command = new CloseThreadCommand(threadId);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleReopenThread(
        Guid threadId,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;

        // Verify thread ownership before mutation
        var threadQuery = new GetChatThreadByIdQuery(threadId);
        var existingThread = await mediator.Send(threadQuery, ct).ConfigureAwait(false);

        if (existingThread == null)
        {
            return Results.NotFound(new { error = "Thread not found" });
        }

        if (existingThread.UserId != userId &&
            !session!.RequireRole(UserRole.Admin).IsAuthorized)
        {
            logger.LogWarning("User {UserId} denied access to reopen thread {ThreadId} (owner: {OwnerId})",
                userId, threadId, existingThread.UserId);
            return Results.Forbid();
        }

        var command = new ReopenThreadCommand(threadId);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleUpdateChatThreadTitle(
        Guid threadId,
        UpdateChatThreadTitleRequest req,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;

        if (string.IsNullOrWhiteSpace(req.Title))
        {
            return Results.BadRequest(new { error = "Title is required" });
        }

        // Verify thread ownership before mutation
        var threadQuery = new GetChatThreadByIdQuery(threadId);
        var existingThread = await mediator.Send(threadQuery, ct).ConfigureAwait(false);

        if (existingThread == null)
        {
            return Results.NotFound(new { error = "Thread not found" });
        }

        if (existingThread.UserId != userId &&
            !session!.RequireRole(UserRole.Admin).IsAuthorized)
        {
            logger.LogWarning("User {UserId} denied access to update thread {ThreadId} (owner: {OwnerId})",
                userId, threadId, existingThread.UserId);
            return Results.Forbid();
        }

        var command = new UpdateChatThreadTitleCommand(threadId, req.Title);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);

        logger.LogInformation("User {UserId} updated title for thread {ThreadId}", userId, threadId);

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleSwitchThreadAgent(
        Guid threadId,
        SwitchThreadAgentRequest req,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;

        if (string.IsNullOrWhiteSpace(req.AgentType))
        {
            return Results.BadRequest(new { error = "AgentType is required" });
        }

        var threadQuery = new GetChatThreadByIdQuery(threadId);
        var existingThread = await mediator.Send(threadQuery, ct).ConfigureAwait(false);

        if (existingThread == null)
        {
            return Results.NotFound(new { error = "Thread not found" });
        }

        if (existingThread.UserId != userId &&
            !session!.RequireRole(UserRole.Admin).IsAuthorized)
        {
            logger.LogWarning("User {UserId} denied access to switch agent on thread {ThreadId} (owner: {OwnerId})",
                userId, threadId, existingThread.UserId);
            return Results.Forbid();
        }

        var command = new SwitchThreadAgentCommand(threadId, req.AgentType);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);

        logger.LogInformation("User {UserId} switched agent to {AgentType} on thread {ThreadId}",
            userId, req.AgentType, threadId);

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleAddMessageToThread(
        Guid threadId,
        AddMessageRequest req,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

        if (string.IsNullOrWhiteSpace(req.Content))
        {
            return Results.BadRequest(new { error = "Content is required" });
        }

        var userId = session!.Principal!.Subject.Id;

        // Verify thread ownership before mutation
        var threadQuery = new GetChatThreadByIdQuery(threadId);
        var existingThread = await mediator.Send(threadQuery, ct).ConfigureAwait(false);

        if (existingThread == null)
        {
            return Results.NotFound(new { error = "Thread not found" });
        }

        if (existingThread.UserId != userId &&
            !session!.RequireRole(UserRole.Admin).IsAuthorized)
        {
            logger.LogWarning("User {UserId} denied access to add message to thread {ThreadId} (owner: {OwnerId})",
                userId, threadId, existingThread.UserId);
            return Results.Forbid();
        }

        var command = new AddMessageCommand(
            ThreadId: threadId,
            Content: req.Content,
            Role: req.Role,
            ProfileVersionId: req.ProfileVersionId,
            Language: req.Language
        );

        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleUpdateChatMessage(
        Guid threadId,
        Guid messageId,
        UpdateMessageRequest req,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;

        if (string.IsNullOrWhiteSpace(req.Content))
        {
            return Results.BadRequest(new { error = "Content is required" });
        }

        var command = new UpdateMessageCommand(threadId, messageId, req.Content, userId);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);

        logger.LogInformation("User {UserId} updated message {MessageId} in thread {ThreadId}",
            userId, messageId, threadId);

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleReplaceAssistantAnswer(
        Guid threadId,
        Guid messageId,
        ReplaceAssistantAnswerRequest req,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;

        await mediator.Send(new ReplaceAssistantAnswerCommand(threadId, messageId, req.Content, userId), ct).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleDeleteChatMessage(
        Guid threadId,
        Guid messageId,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;
        var isAdmin = session!.RequireRole(UserRole.Admin).IsAuthorized;

        var command = new DeleteMessageCommand(threadId, messageId, userId, isAdmin);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);

        logger.LogInformation("User {UserId} deleted message {MessageId} from thread {ThreadId} (admin: {IsAdmin})",
            userId, messageId, threadId, isAdmin);

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleExportChatThread(
        Guid threadId,
        [FromQuery] string? format,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;

        // Verify thread ownership before export
        var threadQuery = new GetChatThreadByIdQuery(threadId);
        var existingThread = await mediator.Send(threadQuery, ct).ConfigureAwait(false);

        if (existingThread == null)
        {
            return Results.NotFound(new { error = "Thread not found" });
        }

        if (existingThread.UserId != userId &&
            !session!.RequireRole(UserRole.Admin).IsAuthorized)
        {
            logger.LogWarning("User {UserId} denied access to export thread {ThreadId} (owner: {OwnerId})",
                userId, threadId, existingThread.UserId);
            return Results.Forbid();
        }

        // Default to JSON if no format specified
        var exportFormat = format?.ToLowerInvariant() ?? "json";

        var command = new ExportChatCommand(threadId, exportFormat);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);

        // Generate filename for logging purposes
        var threadTitle = existingThread.Title?.Replace(" ", "_") ?? "chat";
        var sanitizedTitle = string.Concat(threadTitle.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-'));
        var filename = $"{sanitizedTitle}_{threadId.ToString()[..8]}.{result.FileExtension}";

        logger.LogInformation("User {UserId} exported thread {ThreadId} in {Format} format as {Filename}",
            userId, threadId, result.Format, filename);

        return Results.Content(
            result.Content,
            result.ContentType,
            null,
            statusCode: 200);
    }

    private static void MapContextEngineeringEndpoints(RouteGroupBuilder group)
    {
        // ISSUE-3491: Context Engineering Framework - Assemble context from multiple sources
        group.MapPost("/context-engineering/assemble", HandleAssembleContext)
            .WithName("AssembleContext")
            .RequireSession()
            .WithTags("ContextEngineering")
            .WithDescription("Assemble context from multiple sources for AI agent prompts");

        // ISSUE-3491: Context Engineering Framework - Get available context sources
        group.MapGet("/context-engineering/sources", HandleGetContextSources)
            .WithName("GetContextSources")
            .RequireSession()
            .WithTags("ContextEngineering")
            .WithDescription("Retrieve available context sources and their metadata");
    }

    private static async Task<IResult> HandleAssembleContext(
        AssembleContextRequest req,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session!.Principal!.Subject.Id;

        var command = new AssembleContextCommand(
            Query: req.Query,
            GameId: req.GameId,
            UserId: userId,
            SessionId: req.SessionId,
            MaxTotalTokens: req.MaxTotalTokens ?? 8000,
            MinRelevance: req.MinRelevance ?? 0.5,
            SourcePriorities: req.SourcePriorities,
            MinTokensPerSource: req.MinTokensPerSource,
            MaxTokensPerSource: req.MaxTokensPerSource,
            IncludeEmbedding: req.IncludeEmbedding ?? true
        );

        var result = await mediator.Send(command, ct).ConfigureAwait(false);

        logger.LogInformation(
            "User {UserId} assembled context: {ItemCount} items, {TokenCount} tokens, {DurationMs}ms",
            userId, result.Items.Count, result.TotalTokens, result.Metrics.TotalDurationMs);

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetContextSources(
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var query = new GetContextSourcesQuery();
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        logger.LogInformation("Retrieved {SourceCount} context sources", result.Count);

        return Results.Ok(result);
    }

    private static void MapSharedGameKbStatusEndpoint(RouteGroupBuilder group)
    {
        group.MapGet("/shared-games/{gameId:guid}/kb-status", HandleGetSharedGameKbStatus)
            .WithName("GetSharedGameKbStatus")
            .RequireSession()
            .WithTags("KnowledgeBase")
            .WithSummary("Get KB status for a shared game")
            .WithDescription("Returns whether a shared game has indexed KB content available for chat, without requiring library ownership.")
            .Produces<SharedGameKbStatusDto>()
            .Produces(StatusCodes.Status401Unauthorized);
    }

    private static async Task<IResult> HandleGetSharedGameKbStatus(
        Guid gameId,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var query = new GetSharedGameKbStatusQuery(gameId);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static void MapGameDocumentsEndpoint(RouteGroupBuilder group)
    {
        group.MapGet("/knowledge-base/{gameId:guid}/documents", HandleGetGameDocuments)
            .WithName("GetGameDocuments")
            .RequireSession()
            .WithTags("KnowledgeBase")
            .WithSummary("Get KB documents for a game")
            .WithDescription("Returns the list of KB documents linked to a game, ordered by creation date descending.")
            .Produces<IReadOnlyList<GameDocumentDto>>()
            .Produces(StatusCodes.Status401Unauthorized);
    }

    private static void MapKbDocumentEndpoints(RouteGroupBuilder group)
    {
        // Wave 3 Phase 1 (#805 / PR #732 §4.3.5): /discover "Recent KB docs" rail.
        // Registered before the {id:guid} route so the literal "recent" segment is
        // matched first; the :guid constraint also disambiguates at the matcher
        // level but explicit ordering keeps intent obvious (mirror /agents/recent).
        group.MapGet("/kb-docs/recent", HandleGetRecentKbDocs)
            .WithName("GetRecentKbDocs")
            .RequireSession()
            .WithTags("Discover", "KnowledgeBase")
            .WithSummary("Get recently indexed KB documents")
            .WithDescription(
                "Returns the most recently indexed KB documents (ProcessingState == Ready) "
                + "sorted by lastIngestedAt DESC. Powers the SP4 /discover \"Recent KB docs\" "
                + "rail. Cache: 5min via HybridCache. Wave 3 Phase 1 (Issue #805 / PR #732 §4.3.5).")
            .Produces<DiscoverItemsEnvelope<RecentKbDocDto>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status400BadRequest);

        // Wave 3 Phase 3 (Issue #805 / PR #732 §6.3.1): doc detail with 423 Locked.
        group.MapGet("/kb-docs/{id:guid}", HandleGetKbDocumentById)
            .WithName("GetKbDocumentById")
            .RequireSession()
            .WithTags("KnowledgeBase")
            .WithSummary("Get KB document detail (spec §6.3.1)")
            .WithDescription(
                "Returns spec-conformant document detail with gameName + uploaderName joins. "
                + "Returns 423 Locked when processingStatus != 'ready' (Nygard semantic distinct from 404). "
                + "Cache: HybridCache 1h per-viewer, tags ['kb', 'kbDoc:{id}'].")
            .Produces<KbDocumentDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status423Locked);

        // Wave 3 Phase 3 (Issue #805 / PR #732 §6.3.2): cursor-paginated chunks list.
        group.MapGet("/kb-docs/{id:guid}/chunks", HandleGetKbChunks)
            .WithName("GetKbChunks")
            .RequireSession()
            .WithTags("KnowledgeBase")
            .WithSummary("Get cursor-paginated chunks list (spec §6.3.2)")
            .WithDescription(
                "Returns chunks ordered by position with breadcrumb headingPath, opaque cursor "
                + "pagination ((Position, Id) tuple base64-encoded). nextCursor null on last page. "
                + "Cache: HybridCache 30min per-viewer.")
            .Produces<KbChunksListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        // Wave 3 Phase 3 (Issue #805 / PR #732 §6.3.3): chunk detail w/ markdown subset.
        group.MapGet("/kb-docs/{id:guid}/chunks/{chunkId:guid}", HandleGetKbChunkById)
            .WithName("GetKbChunkById")
            .RequireSession()
            .WithTags("KnowledgeBase")
            .WithSummary("Get chunk detail with prev/next navigation (spec §6.3.3)")
            .WithDescription(
                "Returns chunk content sanitized to spec markdown subset (H4-H6 demoted, "
                + "raw HTML stripped, images replaced, footnotes stripped) with prev/nextChunkId "
                + "navigation. Cache: HybridCache 24h (chunks immutable post-ingest).")
            .Produces<KbChunkDetailDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);

        // Issue #730: G3 in-document FTS
        group.MapPost("/kb-docs/{id:guid}/chunks/search", HandleSearchKbChunks)
            .WithName("SearchKbChunks")
            .RequireSession()
            .WithTags("KnowledgeBase")
            .WithSummary("Search chunks within a single document by keyword")
            .WithDescription("PostgreSQL ts_rank_cd ranking with ts_headline highlighting (<mark> tags). Query length 1-200 chars.")
            .Produces<KbChunkSearchResultDto>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status403Forbidden);
    }

    private static void MapUserKbDocsEndpoint(RouteGroupBuilder group)
    {
        // BE-1 #1588: paginated cross-game listing of the caller's KB documents.
        group.MapGet("/kb-docs", HandleListUserKbDocs)
            .WithName("ListUserKbDocs")
            .RequireSession()
            .WithTags("KnowledgeBase")
            .WithSummary("List the authenticated user's KB documents across all games (paginated).")
            .WithDescription(
                "Returns the caller's PDF documents across all games, ordered by ProcessedAt ?? UploadedAt DESC. " +
                "Use ?state=ready (default) to exclude in-flight or failed docs; ?state=all to include every state. " +
                "Pagination via ?page= (1-based) and ?pageSize= (1-100, default 20).")
            .Produces<KbDocsListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status422UnprocessableEntity);

        // Issue #1687: partial-update PATCH for editable KB doc metadata (KbEditorDesktop).
        group.MapPatch("/kb-docs/{id:guid}", HandleUpdateKbDocMetadata)
            .WithName("UpdateKbDocMetadata")
            .RequireSession()
            .WithTags("KnowledgeBase")
            .WithSummary("Update editable metadata (title, documentType, language, tags) for one KB document.")
            .WithDescription(
                "PATCH /api/v1/kb-docs/{id}. JSON null on any field = no-op (partial update); empty string clears Title; " +
                "empty array clears Tags. Owner OR Admin/SuperAdmin only. Returns 404 (NOT 403) when the caller cannot " +
                "see the doc — anti-info-leak per D-2 of the spec panel.")
            .Produces<UserKbDocDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> HandleListUserKbDocs(
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        [FromQuery] string? sortBy,
        [FromQuery] string? state,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var session = context.Items[nameof(SessionStatusDto)] as SessionStatusDto;
        if (session?.Principal?.Subject?.Id is not Guid userId
            || userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var safePage = Math.Max(1, page.GetValueOrDefault(1));
        var safePageSize = Math.Clamp(pageSize.GetValueOrDefault(20), 1, 100);

        var query = new ListUserKbDocsQuery(
            UserId: userId,
            Page: safePage,
            PageSize: safePageSize,
            SortBy: sortBy,
            State: state);

        var result = await mediator.Send(query, cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    /// <summary>
    /// Issue #1687: handler for <c>PATCH /api/v1/kb-docs/{id}</c>. Editable metadata
    /// (title / documentType / language / tags) — partial update via the
    /// <see cref="UpdateKbDocMetadataCommand"/> + handler pipeline.
    ///
    /// Authorization is enforced inside the handler so 404 anti-info-leak (D-2)
    /// is single-sourced. The endpoint only resolves the session principal and
    /// the actor role string.
    /// </summary>
    private static async Task<IResult> HandleUpdateKbDocMetadata(
        Guid id,
        UpdateKbDocMetadataRequest req,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var session = context.Items[nameof(SessionStatusDto)] as SessionStatusDto;
        if (session?.Principal?.Subject?.Id is not Guid userId
            || userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var role = session.Principal!.EffectiveActor.Role ?? "User";

        var command = new UpdateKbDocMetadataCommand(
            DocId: id,
            EditorUserId: userId,
            EditorRole: role,
            Title: req.Title,
            DocumentType: req.DocumentType,
            Language: req.Language,
            Tags: req.Tags);

        var result = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    /// <summary>
    /// Wave 3 Phase 1 (PR #732 §4.3.5 / Issue #805): handler for
    /// <c>GET /api/v1/kb-docs/recent</c>. Clamps the <c>limit</c> query
    /// parameter to <c>[1, 50]</c> with a default of 10. Returns a
    /// <c>{ items: RecentKbDocDto[] }</c> envelope per PR #732 §3.4 empty-state
    /// contract (200 with empty array rather than 404 / 204).
    /// </summary>
    private static async Task<IResult> HandleGetRecentKbDocs(
        [FromQuery] int? limit,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var safeLimit = limit.GetValueOrDefault(10);
        if (safeLimit < 1) safeLimit = 10;
        if (safeLimit > 50) safeLimit = 50;

        var query = new GetRecentKbDocsQuery(safeLimit);
        var items = await mediator.Send(query, cancellationToken).ConfigureAwait(false);

        return Results.Ok(new DiscoverItemsEnvelope<RecentKbDocDto>(items));
    }

    private static async Task<IResult> HandleGetKbDocumentById(
        Guid id,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;
        var userId = session.Principal!.Subject.Id;
        var userIsAdmin = session.RequireRole(UserRole.Admin).IsAuthorized;
        var query = new GetKbDocumentByIdQuery(id, RequestingUserId: userId, UserIsAdmin: userIsAdmin);
        var dto = await mediator.Send(query, cancellationToken).ConfigureAwait(false);
        return Results.Ok(dto);
    }

    /// <summary>
    /// Wave 3 Phase 3 handler for cursor-paginated chunks list.
    /// Decodes opaque cursor; malformed cursor → 400 Bad Request.
    /// </summary>
    private static async Task<IResult> HandleGetKbChunks(
        Guid id,
        [FromQuery] string? cursor,
        [FromQuery] int? limit,
        HttpContext httpContext,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var limitValue = limit ?? 50;

        if (limitValue < 1 || limitValue > 100)
        {
            return Results.BadRequest(new { error = "limit must be between 1 and 100" });
        }

        KbChunksCursor.CursorPayload? decodedCursor;
        try
        {
            decodedCursor = KbChunksCursor.Decode(cursor);
        }
        catch (FormatException ex)
        {
            return Results.BadRequest(new { error = $"Invalid cursor: {ex.Message}" });
        }

        var session = (SessionStatusDto)httpContext.Items[nameof(SessionStatusDto)]!;
        var userId = session.Principal!.Subject.Id;
        var isAdmin = session.RequireRole(UserRole.Admin).IsAuthorized;
        var query = new GetKbChunksQuery(
            id,
            RequestingUserId: userId,
            Cursor: decodedCursor,
            Limit: limitValue,
            UserIsAdmin: isAdmin);
        var result = await mediator.Send(query, cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetKbChunkById(
        Guid id,
        Guid chunkId,
        HttpContext httpContext,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var session = (SessionStatusDto)httpContext.Items[nameof(SessionStatusDto)]!;
        var userId = session.Principal!.Subject.Id;
        var isAdmin = session.RequireRole(UserRole.Admin).IsAuthorized;
        var query = new GetKbChunkByIdQuery(id, RequestingUserId: userId, ChunkId: chunkId, UserIsAdmin: isAdmin);
        var dto = await mediator.Send(query, cancellationToken).ConfigureAwait(false);
        return Results.Ok(dto);
    }

    private static async Task<IResult> HandleSearchKbChunks(
        Guid id,
        [FromBody] SearchKbChunksRequest body,
        HttpContext httpContext,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (body is null || string.IsNullOrWhiteSpace(body.Query) || body.Query.Length > 200)
        {
            return Results.BadRequest(new { error = "query must be between 1 and 200 characters" });
        }

        var session = (SessionStatusDto)httpContext.Items[nameof(SessionStatusDto)]!;
        var userId = session.Principal!.Subject.Id;
        var isAdmin = session.RequireRole(UserRole.Admin).IsAuthorized;
        var query = new SearchKbChunksQuery(id, RequestingUserId: userId, Query: body.Query, Skip: body.Skip ?? 0, Take: body.Take ?? 20, UserIsAdmin: isAdmin);
        var result = await mediator.Send(query, cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetGameDocuments(
        Guid gameId,
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var session = context.Items[nameof(SessionStatusDto)] as SessionStatusDto;
        if (session?.Principal?.Subject?.Id is not Guid userId)
        {
            return Results.Unauthorized();
        }

        logger.LogDebug("GetGameDocuments for game {GameId} by user {UserId}", gameId, userId);

        // #5281: an admin's list is the KB explorer's, a moderation view: every PDF (ADR-101 §8).
        var query = new GetGameDocumentsQuery(gameId, userId, UserIsAdmin: session.RequireRole(UserRole.Admin).IsAuthorized);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        return Results.Ok(result);
    }
}

/// <summary>
/// Request model for knowledge base search.
/// </summary>
internal record KnowledgeBaseSearchRequest(
    string gameId,
    string query,
    int? topK = null,
    double? minScore = null,
    string? searchMode = null,
    string? language = null
);

/// <summary>
/// Request model for updating chat thread title (Issue #2257).
/// </summary>
internal record UpdateChatThreadTitleRequest(
    string Title
);

/// <summary>
/// Issue #1687: Request model for PATCH /api/v1/kb-docs/{id}. Each field is
/// optional; JSON null means "no-op" (partial update / D-4). Empty string
/// clears <see cref="Title"/>; empty array clears <see cref="Tags"/>.
/// </summary>
/// <param name="Title">User-editable display title; max 200 chars after trim.</param>
/// <param name="DocumentType">Case-insensitive <c>DocumentCategory</c> enum value
/// (Rulebook|Expansion|Errata|QuickStart|Reference|PlayerAid|Other).</param>
/// <param name="Language">Case-insensitive ISO 639-1 code from the LanguageCode whitelist
/// (en, it, de, fr, es, pt, pl, nl, ja, zh).</param>
/// <param name="Tags">Replacement tag set; deduped+lowercased+sorted on persist; max 20 / 50 chars.</param>
internal record UpdateKbDocMetadataRequest(
    string? Title,
    string? DocumentType,
    string? Language,
    IReadOnlyList<string>? Tags
);

/// <summary>
/// Request model for switching agent type on a chat thread (Issue #4465).
/// </summary>
internal record SwitchThreadAgentRequest(
    string AgentType
);

/// <summary>
/// Request model for context assembly (Issue #3491).
/// </summary>
internal record AssembleContextRequest(
    string Query,
    Guid? GameId = null,
    Guid? SessionId = null,
    int? MaxTotalTokens = null,
    double? MinRelevance = null,
    IDictionary<string, int>? SourcePriorities = null,
    IDictionary<string, int>? MinTokensPerSource = null,
    IDictionary<string, int>? MaxTokensPerSource = null,
    bool? IncludeEmbedding = null
);

/// <summary>
/// Request body for POST /api/v1/kb-docs/{id}/chunks/search (G3 in-document FTS).
/// </summary>
internal sealed record SearchKbChunksRequest(string Query, int? Skip, int? Take);

/// <summary>
/// Request body for POST /api/v1/knowledge-base/search/global (cross-game search, Issue #1661).
/// User/Role are NOT in the request — they are resolved from the authenticated session.
/// Issue #1686 added optional facet fields (DocType, GameId, Language).
/// </summary>
/// <param name="Query">Natural-language search query (required, max 500 chars).</param>
/// <param name="Limit">Max results per page (default 20, hard cap 50).</param>
/// <param name="Cursor">Opaque pagination cursor from a previous response.</param>
/// <param name="Mode">Search mode (Hybrid by default).</param>
/// <param name="MinScore">Minimum hybrid score; results below threshold are discarded.</param>
/// <param name="DocType">
/// Optional facet (Issue #1686, canonical D-1): list of <c>PdfDocumentEntity.DocumentType</c> values
/// from the allowlist <c>{ "base", "expansion", "errata", "homerule" }</c>
/// (case-insensitive). Hard cap of 10 elements. Null or empty = no filter (D-3 byte-identical legacy).
/// </param>
/// <param name="GameId">
/// Optional facet (Issue #1686, D-5): single SharedGame.Id to narrow results to.
/// When provided AND accessible, search runs only on that game.
/// When provided AND NOT accessible, returns 200 empty (no info leak).
/// </param>
/// <param name="Language">
/// Optional facet (Issue #1686, D-2): ISO 639-1 code from the allowlist
/// <c>{ "en", "it", "de", "fr", "es" }</c> (case-insensitive). Null = no filter.
/// </param>
internal sealed record GlobalKbSearchRequest(
    string Query,
    int Limit = 20,
    string? Cursor = null,
    SearchMode? Mode = null,
    double? MinScore = null,
    IReadOnlyList<string>? DocType = null,
    Guid? GameId = null,
    string? Language = null);

/// <summary>
/// Request body for POST /api/v1/knowledge-base/ask/global (cross-game SSE ask, Issue #1661 PR-2).
/// User/Role are NOT in the request — they are resolved from the authenticated session.
/// </summary>
/// <param name="Query">The natural-language question to ask across all accessible games.</param>
/// <param name="Language">ISO 639-1 language the client asks for; used when the question is too short to detect it (#4168).</param>
/// <remarks>#4168: the number of chunks comes from the published agent profile; a `topK` in the body is ignored.</remarks>
internal sealed record GlobalKbAskRequest(
    string Query,
    string? Language = null);