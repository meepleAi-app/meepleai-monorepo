using System.Text.Json;
using Api.BoundedContexts.Authentication.Application.DTOs;
using Api.SharedKernel.Domain.ValueObjects;
using Api.BoundedContexts.GameManagement.Application;
using Api.BoundedContexts.GameManagement.Application.Commands;
using Api.BoundedContexts.GameManagement.Application.Commands.GameNights;
using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.BoundedContexts.GameManagement.Application.DTOs.Leaderboard;
using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.BoundedContexts.GameManagement.Application.Queries.Leaderboard;
using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.SessionTracking.Application.DTOs;
using Api.BoundedContexts.UserLibrary.Application.Queries;
using SessionTrackingQueries = Api.BoundedContexts.SessionTracking.Application.Queries;
using Api.Extensions;
using Api.Infrastructure.Entities;
using Api.Models.Requests;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Api.Routing;

/// <summary>
/// Game management endpoints.
/// Handles game CRUD operations and listing.
/// </summary>
internal static class GameEndpoints
{
    public static RouteGroupBuilder MapGameEndpoints(this RouteGroupBuilder group)
    {
        MapGameRetrievalEndpoints(group);
        MapGameManagementEndpoints(group);
        MapSessionLifecycleEndpoints(group);
        MapSessionQueryEndpoints(group);
        MapSessionStateEndpoints(group); // Issue #2403

        return group;
    }

    private static void MapGameRetrievalEndpoints(RouteGroupBuilder group)
    {
        // Get all games (DDD/CQRS) with pagination support
        // PUBLIC: Allow unauthenticated access for game discovery
        group.MapGet("/games", HandleGetAllGames)
        .AllowAnonymous()
        .Produces<PaginatedGamesResponse>(200)
        .WithTags("Games")
        .WithSummary("Get all games")
        .WithDescription("Returns paginated list of all board games in the catalog. Supports search filtering and pagination. Public endpoint accessible without authentication.");

        // Get game by ID (DDD/CQRS)
        // PUBLIC: Allow unauthenticated access for game details
        group.MapGet("/games/{id}", HandleGetGameById)
        .AllowAnonymous()
        .Produces<GameDto>(200)
        .Produces(404)
        .WithTags("Games")
        .WithSummary("Get game by ID")
        .WithDescription("Returns detailed information for a specific board game. Public endpoint accessible without authentication.");

        // Get the caller's sessions for a game (DDD/CQRS, #5230)
        // Issue #1675: Frontend needs game sessions listing
        group.MapGet("/games/{id}/sessions", HandleGetGameSessions)
        .RequireAuthenticatedUser() // Issue #1446: Dual authentication (session OR API key)
        .Produces<List<GameSessionDto>>(200)
        .Produces(401)
        .WithTags("Games", "Sessions")
        .WithSummary("Get the caller's sessions for a game")
        // #5230: this used to return every user's sessions on the game, as the description said.
        .WithDescription("Returns a paginated list of the authenticated caller's game sessions (every status) for a specific board game. Requires authentication.");

        // Get game details with extended metadata and statistics (DDD/CQRS)
        // Issue #1196: Supports Game Detail Page (Issue #855)
        group.MapGet("/games/{id}/details", HandleGetGameDetails)
        .RequireAuthenticatedUser() // Issue #1446: Dual authentication (session OR API key)
        .Produces<GameDetailsDto>(200)
        .Produces(401)
        .Produces(404)
        .WithTags("Games")
        .WithSummary("Get game details with statistics")
        .WithDescription("Returns extended game information including metadata, statistics, and session history. Supports Game Detail Page. Requires authentication.");

        // Get rule specifications for a game (DDD/CQRS)
        // Issue #1196: Supports Rules tab in Game Detail Page (Issue #855)
        group.MapGet("/games/{id}/rules", HandleGetGameRules)
        .RequireAuthenticatedUser() // Issue #1446: Dual authentication (session OR API key)
        .Produces<IReadOnlyList<RuleSpecDto>>(200)
        .Produces(401)
        .WithTags("Games", "Rules")
        .WithSummary("Get game rule specifications")
        .WithDescription("Returns all rule specification versions for a game. Supports Rules tab in Game Detail Page. Requires authentication.");

        // Get social leaderboard for a game (DDD/CQRS)
        // Issue #1467: Supports the Stats-tab leaderboard in the Game Detail Page
        group.MapGet("/games/{id}/leaderboard", HandleGetGameLeaderboard)
        .RequireAuthenticatedUser()
        .Produces<GameLeaderboardResponse>(200)
        .Produces(401)
        .WithTags("Games")
        .WithSummary("Get game social leaderboard")
        .WithDescription("Returns the top registered players ranked by wins across the play records visible to the caller (own records plus records of groups the caller belongs to). Supports ?since= and ?limit= (1..50, default 10). Requires authentication.");

        // Get AI agents available for a game
        // Issue #2677: Frontend uses this endpoint for game detail page agent list
        // Note: Agents are game-agnostic, returns all active agents
        group.MapGet("/games/{id}/agents", HandleGetGameAgents)
        .RequireAuthenticatedUser() // Issue #1446: Dual authentication (session OR API key)
        .Produces<List<AgentDto>>(200)
        .Produces(401)
        .Produces(404)
        .WithTags("Games", "Agents")
        .WithSummary("Get AI agents for a game")
        .WithDescription("Returns all active AI agents available for the game. Agents are currently game-agnostic. Requires authentication.");

        // Get similar games based on content-based filtering
        // Issue #3353: Similar Games Discovery with RAG
        group.MapGet("/games/{id}/similar", HandleGetSimilarGames)
        .AllowAnonymous() // Public endpoint for game discovery
        .Produces<GetSimilarGamesResult>(200)
        .Produces(404)
        .WithTags("Games", "Discovery")
        .WithSummary("Get similar games")
        .WithDescription("Returns games similar to the specified game based on categories, mechanics, player count, complexity, and duration. Optionally filters out games already owned by the authenticated user.");
    }

    private static void MapGameManagementEndpoints(RouteGroupBuilder group)
    {
        // NOTE: CreateGame, UpdateGame, PublishGame endpoints removed by #1320 (P2c).
        // Game catalog management is now done exclusively through SharedGameCatalog BC.

        // Upload game image (icon or cover) - Issue #2255
        group.MapPost("/games/upload-image", HandleUploadGameImage)
        .DisableAntiforgery() // Required for multipart/form-data file uploads
        .Produces(200)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .WithTags("Games", "Admin", "Upload")
        .WithSummary("Upload game image")
        .WithDescription("Uploads game icon or cover image. Admin or Editor role required. Accepts multipart/form-data with file, gameId, and imageType fields.");

    }

    private static void MapSessionLifecycleEndpoints(RouteGroupBuilder group)
    {
        // ========================================
        // GameSession CQRS Endpoints
        // ========================================

        // Add player to session
        group.MapPost("/sessions/{id}/players", HandleAddPlayer)
        .RequireSession() // Issue #1446: Automatic session validation
        .Produces<GameSessionDto>(200)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404)
        .WithTags("Sessions")
        .WithSummary("Add player to session")
        // #5230: the caller was not checked, so anyone could add a player to someone else's session.
        .WithDescription("Adds a new player to one of the caller's game sessions; 403 when the session belongs to someone else. Requires active user session.");

        // #3662: RIMOSSI `/sessions/{id}/complete` e `/sessions/{id}/abandon`.
        //
        // Erano superficie pubblica senza consumatori. Verificato prima di rimuoverli:
        //   · frontend — l'unico riferimento a `complete` era un ESEMPIO in un commento
        //     (lib/api/index.ts); `abandon` non era chiamato da nessuna parte;
        //   · backend — `CompleteGameSessionCommand` e `AbandonGameSessionCommand` erano
        //     istanziati una volta sola, proprio da questi due handler.
        //
        // Il comportamento non si perde. Concludere una sessione passa da
        // `/sessions/{id}/end`, che ha un chiamante vero (useActiveSessions.ts:230) e accetta
        // `winnerName`: `complete` ne era un duplicato. Lo stato `Abandoned` resta raggiungibile
        // da `GameSession.TerminateForQuota()`, chiamato da SessionQuotaService, quindi la UI
        // che disegna «abandoned» continua ad avere senso.
        //
        // Restano `pause`, `resume` ed `end`, tutti consumati da useActiveSessions.ts.

        // Pause game session
        group.MapPost("/sessions/{id}/pause", HandlePauseSession)
        .RequireSession() // Issue #1446: Automatic session validation
        .Produces<GameSessionDto>(200)
        .Produces(401)
        .Produces(404)
        .WithTags("Sessions")
        .WithSummary("Pause a game session")
        .WithDescription("Pauses an active game session. Requires active user session.");

        // Resume game session
        group.MapPost("/sessions/{id}/resume", HandleResumeSession)
        .RequireSession() // Issue #1446: Automatic session validation
        .Produces<GameSessionDto>(200)
        .Produces(401)
        .Produces(404)
        .WithTags("Sessions")
        .WithSummary("Resume a paused game session")
        .WithDescription("Resumes a previously paused game session. Requires active user session.");

        // End game session (alias for complete)
        group.MapPost("/sessions/{id}/end", HandleEndSession)
        .RequireSession() // Issue #1446: Automatic session validation
        .Produces<GameSessionDto>(200)
        .Produces(401)
        .Produces(404)
        .WithTags("Sessions")
        .WithSummary("End a game session")
        .WithDescription("Ends a game session (alias for complete). Requires active user session.");

        // Go live: promote an existing DRAFT game-night session (Pending link) to InProgress.
        // Epic #3188 Slice 2 — explicit go-live sub-resource, distinct from create.
        group.MapPost("/sessions/{id}/go-live", HandleGoLiveSession)
        .RequireAuthenticatedUser() // Issue #1446: Dual authentication (session OR API key)
        .Produces<GoLiveSessionResult>(200)
        .Produces(401)
        .Produces(403)
        .Produces(404)
        .Produces(409)
        .WithTags("Sessions")
        .WithSummary("Take a draft game-night session live")
        .WithDescription("Promotes an existing draft game-night session (Pending) to live (InProgress). Organizer-only. Enforces at most one live session per game night; a concurrent go-live loses with 409. Requires authentication.");
    }

    private static void MapSessionQueryEndpoints(RouteGroupBuilder group)
    {
        // Get session by ID
        group.MapGet("/sessions/{id}", HandleGetSessionById)
        .RequireAuthenticatedUser() // Issue #1446: Dual authentication (session OR API key)
        .Produces<GameSessionDto>(200)
        .Produces(401)
        .Produces(404)
        .WithTags("Sessions")
        .WithSummary("Get one of the caller's sessions by ID")
        // #5230: this used to return any session, with its notes, players and scores, to anyone authenticated.
        .WithDescription("Returns detailed information for one of the authenticated caller's game sessions; 404 when it does not exist or belongs to someone else. Requires authentication.");

        // Get the caller's active sessions for a game (#5230)
        group.MapGet("/games/{gameId}/sessions/active", HandleGetActiveSessionsByGame)
        .RequireAuthenticatedUser() // Issue #1446: Dual authentication (session OR API key)
        .Produces<IReadOnlyList<GameSessionDto>>(200)
        .Produces(401)
        .WithTags("Games", "Sessions")
        .WithSummary("Get the caller's active sessions for a game")
        // #5230: this used to return every user's active sessions on the game.
        .WithDescription("Returns the authenticated caller's currently active game sessions (Setup, InProgress, Paused) for a specific board game. Requires authentication.");

        // Issue #2036 — Top session contributors for a game (registered users
        // with at least one finalized session). Public read; used by the
        // SessionContributorsStrip avatar component on /library/[gameId]. Path
        // intentionally uses the literal "session-contributors" to avoid
        // ambiguity with the sharing-based GameContributor endpoint at
        // /shared-games/{id}/contributors (Issue #2746).
        group.MapGet("/games/{gameId:guid}/session-contributors", HandleGetGameSessionContributors)
        .AllowAnonymous()
        .Produces<IReadOnlyList<SessionContributorDto>>(200)
        .WithTags("Games", "Sessions")
        .WithSummary("Get top session contributors for a game")
        .WithDescription("Returns the top N registered users who have participated in at least one finalized session for this game, sorted by descending session count. Limit is clamped to [1,50] (default 8). Public endpoint accessible without authentication.");

        // Get all active sessions (with pagination)
        group.MapGet("/sessions/active", HandleGetActiveSessions)
        .RequireAuthenticatedUser() // Issue #1446: Dual authentication (session OR API key)
        .Produces<PaginatedSessionsResponseDto>(200)
        .Produces(401)
        .WithTags("Sessions")
        .WithSummary("Get the caller's active sessions")
        // #4080: this used to say "all currently active game sessions across all games", and
        // the handler honoured it — any authenticated account, including one created seconds
        // earlier, received every user's sessions with their playerName, notes and scoreData.
        // Admins who need the cross-user view already have GET /api/v1/admin/sessions.
        .WithDescription("Returns a paginated list of the authenticated caller's currently active game sessions (Setup, InProgress, Paused), across the games they created sessions for. Supports limit and offset query parameters. Requires authentication.");

        // Get session history (with filters and pagination)
        group.MapGet("/sessions/history", HandleGetSessionHistory)
        .RequireAuthenticatedUser() // Issue #1446: Dual authentication (session OR API key)
        .Produces<List<GameSessionDto>>(200)
        .Produces(401)
        .WithTags("Sessions")
        .WithSummary("Get the caller's session history")
        // #5230: this used to return every user's finished sessions, with their playerName,
        // notes and scoreData. Admins who need the cross-user view have GET /api/v1/admin/sessions.
        .WithDescription("Returns a paginated list of the authenticated caller's completed or abandoned game sessions, with optional date and game filtering. Requires authentication.");

        // Get session statistics (aggregated stats with filters)
        group.MapGet("/sessions/statistics", HandleGetSessionStats)
        .RequireAuthenticatedUser() // Issue #1446: Dual authentication (session OR API key)
        .Produces<SessionStatsDto>(200)
        .Produces(401)
        .WithTags("Sessions", "Statistics")
        .WithSummary("Get the caller's session statistics")
        // #5230: this used to aggregate every user's sessions, top players included.
        .WithDescription("Returns statistics aggregated over the authenticated caller's completed or abandoned game sessions — totals, average duration and the top winners at the caller's tables — with optional filtering by game, date range, and top players limit. Requires authentication.");
    }


    private static async Task<IResult> HandleGetAllGames(
        [FromQuery] string? search,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        IMediator mediator,
                CancellationToken ct)
    {
        var query = new GetAllGamesQuery(
            Search: search,
            Page: page ?? 1,
            PageSize: pageSize ?? 20
        );
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetGameById(
        Guid id,
        IMediator mediator,
                CancellationToken ct)
    {
        var query = new GetGameByIdQuery(id);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        return result != null ? Results.Ok(result) : Results.NotFound();
    }

    private static async Task<IResult> HandleGetGameSessions(
        Guid id,
        [FromQuery] int? pageNumber,
        [FromQuery] int? pageSize,
        HttpContext httpContext,
        IMediator mediator,
                CancellationToken ct)
    {
        // #5230: scope to the caller. Without this the query carried no identity at all.
        var userId = httpContext.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var query = new GetGameSessionsQuery(OwnerUserId: userId, GameId: id, PageNumber: pageNumber, PageSize: pageSize);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetGameDetails(
        Guid id,
        IMediator mediator,
                CancellationToken ct)
    {
        var query = new GetGameDetailsQuery(id);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        return result != null ? Results.Ok(result) : Results.NotFound();
    }

    private static async Task<IResult> HandleGetGameLeaderboard(
        Guid id,
        [FromQuery] DateTime? since,
        [FromQuery] int? limit,
        HttpContext httpContext,
        IMediator mediator,
        CancellationToken ct)
    {
        var userId = httpContext.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var query = new GetGameLeaderboardQuery(id, userId, since, limit ?? 10);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetGameRules(
        Guid id,
        IMediator mediator,
                CancellationToken ct)
    {
        var query = new GetRuleSpecsQuery(id);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        return Results.Ok(result);
    }

    /// <summary>
    /// Get AI agents available for a game.
    /// Issue #2677: Frontend uses this endpoint for game detail page agent list.
    /// Note: Agents are currently game-agnostic, returns all active agents.
    /// </summary>
    private static async Task<IResult> HandleGetGameAgents(
        Guid id,
        IMediator mediator,
        CancellationToken ct)
    {
        // Validate game exists first
        var gameQuery = new GetGameByIdQuery(id);
        var game = await mediator.Send(gameQuery, ct).ConfigureAwait(false);

        if (game == null)
        {
            return Results.NotFound(new { error = $"Game {id} not found" });
        }

        // Get all active system agents (game-agnostic in current design)
        var agentsQuery = new GetAllAgentsQuery(ActiveOnly: true);
        var agents = await mediator.Send(agentsQuery, ct).ConfigureAwait(false);
        var agentList = agents.ToList();

        // Issue #4138: a second entry used to be appended here, synthesized from the caller's
        // per-game library agent config (user_library_entries.CustomAgentConfigJson). That
        // config reached no answer and is retired; the system agents above are the whole list.

        return Results.Ok(new { success = true, agents = agentList, count = agentList.Count });
    }

    private static async Task<IResult> HandleAddPlayer(
        Guid id,
        SessionPlayerRequest request,
        HttpContext httpContext,
        IMediator mediator,
                ILogger<Program> logger,
        CancellationToken ct)
    {
        // #5230: the command carried no caller; the handler now checks the session creator.
        var userId = httpContext.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var command = new AddPlayerToSessionCommand(
            SessionId: id,
            RequesterId: userId,
            PlayerName: request.PlayerName,
            PlayerOrder: request.PlayerOrder,
            Color: request.Color
        );

        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        logger.LogInformation("Added player {PlayerName} to session {SessionId}", request.PlayerName, id);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandlePauseSession(
        Guid id,
        HttpContext httpContext,
        IMediator mediator,
                CancellationToken ct)
    {
        var userId = httpContext.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var command = new PauseGameSessionCommand(SessionId: id, RequesterId: userId);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleResumeSession(
        Guid id,
        HttpContext httpContext,
        IMediator mediator,
                CancellationToken ct)
    {
        var userId = httpContext.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var command = new ResumeGameSessionCommand(SessionId: id, RequesterId: userId);
        var result = await mediator.Send(command, ct).ConfigureAwait(false);

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleEndSession(
        Guid id,
        CompleteSessionRequest? request,
        HttpContext httpContext,
        IMediator mediator,
                CancellationToken ct)
    {
        var userId = httpContext.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var command = new EndGameSessionCommand(
            SessionId: id,
            RequesterId: userId,
            WinnerName: request?.WinnerName
        );

        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    /// <summary>
    /// Takes an existing draft game-night session live (Pending → InProgress).
    /// Epic #3188 Slice 2. Organizer-only (403 otherwise), not-found → 404, max-1-live /
    /// concurrent go-live → 409 (all mapped from domain exceptions by the API exception middleware).
    /// </summary>
    private static async Task<IResult> HandleGoLiveSession(
        Guid id,
        HttpContext httpContext,
        IMediator mediator,
        CancellationToken ct)
    {
        var userId = httpContext.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var result = await mediator.Send(new GoLiveSessionCommand(id, userId), ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetSessionById(
        Guid id,
        HttpContext httpContext,
        IMediator mediator,
                CancellationToken ct)
    {
        // #5230: scope to the caller. Without this the query carried no identity at all.
        var userId = httpContext.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var query = new GetGameSessionByIdQuery(SessionId: id, RequesterId: userId);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        return result != null ? Results.Ok(result) : Results.NotFound();
    }

    private static async Task<IResult> HandleGetActiveSessionsByGame(
        Guid gameId,
        HttpContext httpContext,
        IMediator mediator,
                CancellationToken ct)
    {
        // #5230: scope to the caller. Without this the query carried no identity at all.
        var userId = httpContext.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var query = new GetActiveSessionsByGameQuery(OwnerUserId: userId, GameId: gameId);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetGameSessionContributors(
        Guid gameId,
        [FromQuery] int? limit,
        IMediator mediator,
        CancellationToken ct)
    {
        // Issue #2036 — Limit ergonomics: omit → default 8 (mockup), explicit
        // values outside [1,50] are clamped by the handler so the FE can pass
        // any value safely.
        var query = new SessionTrackingQueries.GetGameSessionContributorsQuery(gameId, limit ?? 8);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetActiveSessions(
        [FromQuery] int? limit,
        [FromQuery] int? offset,
        HttpContext httpContext,
        IMediator mediator,
                CancellationToken ct)
    {
        // #4080: scope to the caller. Without this the query carried no identity at all.
        var userId = httpContext.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var query = new GetActiveSessionsQuery(OwnerUserId: userId, Limit: limit, Offset: offset);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetSessionHistory(
        [FromQuery] Guid? gameId,
        [FromQuery] DateTime? startDate,
        [FromQuery] DateTime? endDate,
        [FromQuery] int? limit,
        [FromQuery] int? offset,
        HttpContext httpContext,
        IMediator mediator,
                CancellationToken ct)
    {
        // #5230: scope to the caller. Without this the query carried no identity at all.
        var userId = httpContext.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var query = new GetSessionHistoryQuery(
            OwnerUserId: userId,
            GameId: gameId,
            StartDate: startDate,
            EndDate: endDate,
            Limit: limit,
            Offset: offset
        );

        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetSessionStats(
        [FromQuery] Guid? gameId,
        [FromQuery] DateTime? startDate,
        [FromQuery] DateTime? endDate,
        [FromQuery] int topPlayersLimit,
        HttpContext httpContext,
        IMediator mediator,
                CancellationToken ct)
    {
        // #5230: scope to the caller. Without this the query carried no identity at all.
        var userId = httpContext.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        // Default topPlayersLimit to 5 if not specified or invalid, cap at 100 for performance
        if (topPlayersLimit <= 0)
            topPlayersLimit = 5;
        if (topPlayersLimit > 100)
            topPlayersLimit = 100;

        var query = new GetSessionStatsQuery(
            OwnerUserId: userId,
            GameId: gameId,
            StartDate: startDate,
            EndDate: endDate,
            TopPlayersLimit: topPlayersLimit
        );

        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }


#pragma warning disable MA0051 // Method is too long - Complex image upload endpoint with security validation
    private static async Task<IResult> HandleUploadGameImage(
        HttpContext context,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        // Auth check - Admin/Editor only
        var (authorized, _, error) = context.RequireAdminOrEditorSession();
        if (!authorized) return error!;

        // SECURITY FIX: Validate Content-Type is multipart/form-data
        // Code review finding: Explicit validation improves error messages
        if (!context.Request.HasFormContentType)
        {
            return Results.BadRequest(new
            {
                error = "validation_failed",
                message = "Request must be multipart/form-data"
            });
        }

        // Read multipart form data
        var form = await context.Request.ReadFormAsync(ct).ConfigureAwait(false);
        var file = form.Files.GetFile("file");

        if (file == null || file.Length == 0)
        {
            return Results.BadRequest(new
            {
                error = "validation_failed",
                details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["file"] = "No file provided"
                }
            });
        }

        // Parse form fields
        var gameId = form["gameId"].ToString();
        var imageTypeStr = form["imageType"].ToString();

        if (string.IsNullOrWhiteSpace(gameId))
        {
            return Results.BadRequest(new
            {
                error = "validation_failed",
                details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["gameId"] = "Game ID is required"
                }
            });
        }

        if (!Enum.TryParse<ImageType>(imageTypeStr, ignoreCase: true, out var imageType))
        {
            return Results.BadRequest(new
            {
                error = "validation_failed",
                details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["imageType"] = "Invalid image type. Must be 'Icon' or 'Image'"
                }
            });
        }

        // Create command with file stream
        // SECURITY FIX: Copy to MemoryStream to avoid disposal issues with MediatR
        // Code review finding: Using statement may dispose before handler completes
        var memoryStream = new MemoryStream();
        try
        {
            var fileStream = file.OpenReadStream();
            await using (fileStream.ConfigureAwait(false))
            {
                await fileStream.CopyToAsync(memoryStream, ct).ConfigureAwait(false);
                memoryStream.Position = 0; // Reset for handler to read

                var command = new UploadGameImageCommand(
                    FileStream: memoryStream,
                    FileName: file.FileName,
                    GameId: gameId,
                    ImageType: imageType
                );

                var result = await mediator.Send(command, ct).ConfigureAwait(false);

                if (!result.Success)
                {
                    logger.LogWarning(
                        "Image upload failed for game {GameId}, type {ImageType}: {Error}",
                        gameId,
                        imageType,
                        result.ErrorMessage
                    );

                    return Results.BadRequest(new
                    {
                        error = "upload_failed",
                        message = result.ErrorMessage
                    });
                }

                logger.LogInformation(
                    "Successfully uploaded {ImageType} for game {GameId}: {FileId} ({Size} bytes)",
                    imageType,
                    gameId,
                    result.FileId,
                    result.FileSizeBytes
                );

                return Results.Ok(new
                {
                    success = true,
                    fileId = result.FileId,
                    fileUrl = result.FileUrl,
                    fileSizeBytes = result.FileSizeBytes
                });
            }
        }
        finally
        {
            // RESOURCE FIX: Dispose MemoryStream after use
            // Code review finding: Proper disposal of IDisposable resources
            await memoryStream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static void MapSessionStateEndpoints(RouteGroupBuilder group)
    {
        // ========================================
        // GameSessionState Endpoints - Issue #2403
        // ========================================
        // 🔴 #5236: every route here answers only for the CALLER'S session (GameSession.CreatedByUserId,
        // the rule of #5230/#2655). Reads of someone else's session answer 404 exactly like an unknown
        // id; writes answer 403 like pause/resume/end/players. The caller comes from the authenticated
        // session, never from the request.

        // Initialize game state
        group.MapPost("/sessions/{sessionId}/state/initialize", HandleInitializeGameState)
        .RequireSession()
        .Produces<GameSessionStateDto>(200)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404)
        .Produces(409)
        .WithTags("Sessions", "State")
        .WithSummary("Initialize the game state of the caller's session")
        .WithDescription("Creates the initial game state of a session from a template. Only the session creator: " +
            "403 for anyone else, 404 for an unknown session, 409 if the state already exists (#5236).");

        // Get current game state
        group.MapGet("/sessions/{sessionId}/state", HandleGetGameState)
        .RequireAuthenticatedUser()
        .Produces<GameSessionStateDto>(200)
        .Produces(401)
        .Produces(404)
        .WithTags("Sessions", "State")
        .WithSummary("Get the game state of the caller's session")
        .WithDescription("Returns the current game state of a session, with its snapshots. Only the session creator: " +
            "for anyone else the session is not found, like an unknown id (#5236).");

        // Update game state
        group.MapPatch("/sessions/{sessionId}/state", HandleUpdateGameState)
        .RequireSession()
        .Produces<GameSessionStateDto>(200)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404)
        .WithTags("Sessions", "State")
        .WithSummary("Update the game state of the caller's session")
        .WithDescription("Replaces the current game state of a session. Only the session creator: " +
            "403 for anyone else, 404 for an unknown session or one without state (#5236).");

        // Create state snapshot
        group.MapPost("/sessions/{sessionId}/state/snapshots", HandleCreateStateSnapshot)
        .RequireSession()
        .Produces<GameStateSnapshotDto>(201)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404)
        .WithTags("Sessions", "State", "Snapshots")
        .WithSummary("Snapshot the game state of the caller's session")
        .WithDescription("Saves a snapshot of the current game state for save/restore. Only the session creator: " +
            "403 for anyone else, 404 for an unknown session or one without state (#5236).");

        // Get state snapshots
        group.MapGet("/sessions/{sessionId}/state/snapshots", HandleGetStateSnapshots)
        .RequireAuthenticatedUser()
        .Produces<List<GameStateSnapshotDto>>(200)
        .Produces(401)
        .Produces(404)
        .WithTags("Sessions", "State", "Snapshots")
        .WithSummary("Get the state snapshots of the caller's session")
        .WithDescription("Returns the saved snapshots of a session's game state. Only the session creator: " +
            "for anyone else the session is not found, like an unknown id (#5236).");

        // Restore from snapshot
        group.MapPost("/sessions/{sessionId}/state/restore/{snapshotId}", HandleRestoreStateSnapshot)
        .RequireSession()
        .Produces<GameSessionStateDto>(200)
        .Produces(401)
        .Produces(403)
        .Produces(404)
        .WithTags("Sessions", "State", "Snapshots")
        .WithSummary("Restore the caller's session from a snapshot")
        .WithDescription("Restores the game state from one of the session's snapshots. Only the session creator: " +
            "403 for anyone else, 404 for an unknown session, state or snapshot (#5236).");

        // Apply a move suggestion to game state
        group.MapPost("/sessions/{sessionId}/apply-suggestion", HandleApplySuggestion)
        .RequireSession()
        .Produces<GameSessionStateDto>(200)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404)
        .WithTags("Sessions", "AI", "PlayerMode")
        .WithSummary("Apply an AI move suggestion to the caller's session")
        .WithDescription("Applies a suggested move to the game state and snapshots the result. Only the session creator: " +
            "403 for anyone else, 404 for an unknown session or one without state (#5236).");
    }

    // Issue #2403: GameSessionState handlers. #5236: each one passes the authenticated caller.
    private static async Task<IResult> HandleInitializeGameState(
        Guid sessionId,
        [FromBody] InitializeGameStateRequest request,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var userId = context.User.GetUserId();
        if (userId == Guid.Empty)
            return Results.Unauthorized();

        var command = new InitializeGameStateCommand(
            GameSessionId: sessionId,
            RequesterId: userId,
            TemplateId: request.TemplateId,
            InitialState: request.InitialState
        );

        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetGameState(
        Guid sessionId,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var userId = context.User.GetUserId();
        if (userId == Guid.Empty)
            return Results.Unauthorized();

        var query = new GetGameStateQuery(GameSessionId: sessionId, RequesterId: userId);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        return result != null ? Results.Ok(result) : Results.NotFound();
    }

    private static async Task<IResult> HandleUpdateGameState(
        Guid sessionId,
        [FromBody] UpdateGameStateRequest request,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var userId = context.User.GetUserId();
        if (userId == Guid.Empty)
            return Results.Unauthorized();

        // Parse JSON with error handling
        JsonDocument parsedState;
        try
        {
            parsedState = JsonDocument.Parse(request.NewState);
        }
        catch (JsonException ex)
        {
            return Results.BadRequest(new { error = "Invalid JSON in NewState", details = ex.Message });
        }

        var command = new UpdateGameStateCommand(
            GameSessionId: sessionId,
            RequesterId: userId,
            NewState: parsedState
        );

        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleCreateStateSnapshot(
        Guid sessionId,
        [FromBody] CreateStateSnapshotRequest request,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var userId = context.User.GetUserId();
        if (userId == Guid.Empty)
            return Results.Unauthorized();

        var command = new CreateStateSnapshotCommand(
            GameSessionId: sessionId,
            RequesterId: userId,
            TurnNumber: request.TurnNumber,
            Description: request.Description
        );

        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Created($"/sessions/{sessionId}/state/snapshots/{result.Id}", result);
    }

    private static async Task<IResult> HandleGetStateSnapshots(
        Guid sessionId,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var userId = context.User.GetUserId();
        if (userId == Guid.Empty)
            return Results.Unauthorized();

        var query = new GetStateSnapshotsQuery(GameSessionId: sessionId, RequesterId: userId);
        var result = await mediator.Send(query, ct).ConfigureAwait(false);

        return result != null ? Results.Ok(result) : Results.NotFound();
    }

    private static async Task<IResult> HandleRestoreStateSnapshot(
        Guid sessionId,
        Guid snapshotId,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var userId = context.User.GetUserId();
        if (userId == Guid.Empty)
            return Results.Unauthorized();

        var command = new RestoreStateSnapshotCommand(
            GameSessionId: sessionId,
            RequesterId: userId,
            SnapshotId: snapshotId
        );

        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleApplySuggestion(
        Guid sessionId,
        [FromBody] ApplySuggestionRequest request,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

        var command = new ApplySuggestionCommand(
            SessionId: sessionId,
            SuggestionId: request.SuggestionId,
            StateChanges: request.StateChanges,
            UserId: session.Principal!.Subject.Id
        );

        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    // Issue #3353: Similar Games Discovery handler
    private static async Task<IResult> HandleGetSimilarGames(
        Guid id,
        HttpContext context,
        IMediator mediator,
        [FromQuery] int? limit,
        [FromQuery] double? minSimilarity,
        CancellationToken ct)
    {
        // Try to get user ID if authenticated (for filtering owned games)
        Guid? userId = null;
        if (context.Items.TryGetValue(nameof(SessionStatusDto), out var sessionObj) &&
            sessionObj is SessionStatusDto session &&
            session.Principal?.Subject != null)
        {
            userId = session.Principal!.Subject.Id;
        }

        var query = new GetSimilarGamesQuery(
            GameId: id,
            UserId: userId,
            TopK: limit ?? 10,
            MinSimilarity: minSimilarity ?? 0.3
        );

        var result = await mediator.Send(query, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }
}
