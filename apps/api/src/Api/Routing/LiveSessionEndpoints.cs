using System.Text.Json;
using Api.BoundedContexts.GameManagement.Application.Commands.GameNight;
using Api.BoundedContexts.GameManagement.Application.Commands.GameNights;
using Api.Observability;
using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.BoundedContexts.GameManagement.Application.DTOs.GameSessionContext;
using Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;
using Api.BoundedContexts.GameManagement.Application.DTOs.SessionSnapshot;
using Api.BoundedContexts.GameManagement.Application.DTOs.ToolState;
using Api.BoundedContexts.GameManagement.Application.Queries.GameNight;
using Api.BoundedContexts.GameManagement.Application.Queries.GameSessionContext;
using Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;
using Api.BoundedContexts.GameManagement.Application.Queries.ToolState;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Entities.SessionSnapshot;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Models;
using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.Extensions;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Domain.ValueObjects;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Api.Routing;

/// <summary>
/// Live game session endpoints for real-time session management.
/// Issue #4749: CQRS commands/queries + API endpoints for live sessions.
/// </summary>
internal static class LiveSessionEndpoints
{
    public static RouteGroupBuilder MapLiveSessionEndpoints(this RouteGroupBuilder group)
    {
        // === Commands ===

        group.MapPost("/live-sessions", HandleCreateSession)
            .RequireAuthenticatedUser()
            .Produces<Guid>(201)
            .Produces(400)  // QuotaExceededException with startImmediately: 400 with error "quota_exceeded" (#5315)
            .Produces(401)
            .Produces(404)  // #5315: a private game that is not the caller's (or does not exist)
            .Produces(422)  // FluentValidation: gameId with privateGameId, more than 10 players, a bad name
            .WithTags("LiveSessions")
            .WithSummary("Create a live game session")
            .WithDescription("Creates a new live game session with optional game link (catalog gameId or the caller's privateGameId) and scoring config. #5315: with initialPlayers and startImmediately the game is created, seated and started in one transaction — a refused start (quota) leaves nothing behind.");

        group.MapPost("/live-sessions/{sessionId}/start", HandleStartSession)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces(204)
            .Produces(400)  // QuotaExceededException (400, error "quota_exceeded", #5315) or zero active players
            .Produces(403)  // Non-creator caller (#2608: only the creator may start; maps to ForbiddenException → 403)
            .Produces(404)
            .Produces(409)  // DbUpdateConcurrencyException (xmin race — concurrent start)
            .WithTags("LiveSessions")
            .WithSummary("Start a live session")
            .WithDescription("Transitions session from Created/Setup to InProgress. Only the session creator may start (403). Quota limit returns 400. Concurrent start race returns 409.");

        group.MapPost("/live-sessions/{sessionId}/pause", HandlePauseSession)
            .RequireAuthenticatedUser()
            .RequireLiveSessionCreator() // #4763: only the creator controls the lifecycle
            .Produces(403)
            .Produces(204)
            .Produces(404)
            .Produces(409)
            .WithTags("LiveSessions")
            .WithSummary("Pause a live session");

        group.MapPost("/live-sessions/{sessionId}/resume", HandleResumeSession)
            .RequireAuthenticatedUser()
            .RequireLiveSessionCreator() // #4763: only the creator controls the lifecycle
            .Produces(403)
            .Produces(204)
            .Produces(404)
            .Produces(409)
            .WithTags("LiveSessions")
            .WithSummary("Resume a paused session");

        group.MapPost("/live-sessions/{sessionId}/complete", HandleCompleteSession)
            .RequireAuthenticatedUser()
            .RequireLiveSessionCreator() // #4763: only the creator controls the lifecycle
            .Produces(403)
            .Produces(204)
            .Produces(404)
            .Produces(409)
            .WithTags("LiveSessions")
            .WithSummary("Complete a live session")
            .WithDescription("Completes the session and triggers PlayRecord generation.");

        group.MapPost("/live-sessions/{sessionId}/save", HandleSaveSession)
            .RequireAuthenticatedUser()
            .RequireLiveSessionCreator() // #4763: only the creator controls the lifecycle
            .Produces(403)
            .Produces(204)
            .Produces(404)
            .Produces(409)
            .WithTags("LiveSessions")
            .WithSummary("Save session state");

        group.MapPost("/live-sessions/{sessionId}/players", HandleAddPlayer)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces<Guid>(201)
            .Produces(400)
            .Produces(403) // #4398: only the session host adds players
            .Produces(404)
            .Produces(422) // #5368: a userId with no account that can be proposed: "player_not_found"
            .WithTags("LiveSessions")
            .WithSummary("Add a player to the session")
            .WithDescription("#5368: a userId other than the caller's is a proposal: the seat is a guest with the given name until that account accepts (POST /live-sessions/{sessionId}/seat-proposal/accept). The caller's own userId is linked at once.");

        // #5368: the account a seat was proposed to answers. Only the authenticated caller, never an id of the request: the
        // caller is not a participant yet, so there is no participant filter, and the handler finds the seat proposed to them.
        group.MapPost("/live-sessions/{sessionId}/seat-proposal/accept", HandleAcceptSeatProposal)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(401)
            .Produces(404) // no seat of this game is proposed to the caller
            .Produces(409) // the game is completed: the seat stays a guest
            .WithTags("LiveSessions")
            .WithSummary("Accept the seat proposed to the caller")
            .WithDescription("#5368: links the seat proposed to the caller to their account, with the name of their profile written by the server (a name already taken becomes «Name (2)»).");

        group.MapPost("/live-sessions/{sessionId}/seat-proposal/decline", HandleDeclineSeatProposal)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(401)
            .Produces(404) // no seat of this game is proposed to the caller (already answered, removed, or the game closed)
            .WithTags("LiveSessions")
            .WithSummary("Decline the seat proposed to the caller")
            .WithDescription("#5368: drops the proposal; the seat stays a guest with its name.");

        group.MapDelete("/live-sessions/{sessionId}/players/{playerId}", HandleRemovePlayer)
            .RequireAuthenticatedUser()
            .RequireLiveSessionCreator() // #4763: only the creator controls the lifecycle
            .Produces(403)
            .Produces(204)
            .Produces(404)
            .Produces(409)
            .WithTags("LiveSessions")
            .WithSummary("Remove a player from the session");

        group.MapPut("/live-sessions/{sessionId}/turn-order", HandleUpdateTurnOrder)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces(204)
            .Produces(400)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Update player turn order");

        group.MapPost("/live-sessions/{sessionId}/teams", HandleCreateTeam)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces<Guid>(201)
            .Produces(400)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Create a team in the session");

        group.MapPut("/live-sessions/{sessionId}/teams/{teamId}/players/{playerId}", HandleAssignPlayerToTeam)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces(204)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Assign a player to a team");

        group.MapPost("/live-sessions/{sessionId}/scores", HandleRecordScore)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces<LiveSessionScoreWriteDto>(200)
            .Produces(400)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Record a score entry");

        group.MapPut("/live-sessions/{sessionId}/scores", HandleEditScore)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces<LiveSessionScoreWriteDto>(200)
            .Produces(400)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Edit an existing score entry");

        group.MapPost("/live-sessions/{sessionId}/scores/undo", HandleUndoScore)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces(204)
            .Produces(400)
            .Produces(404)
            .Produces(409)
            .WithTags("LiveSessions")
            .WithSummary("Undo a score write")
            .WithDescription("Puts back the value a write replaced, or empties the cell the write filled (#4728). " +
                "The body names the written value and the replaced one, as the write answered them; 409 " +
                "score_changed when the cell no longer holds the written value.");

        group.MapPost("/live-sessions/{sessionId}/advance-turn", HandleAdvanceTurn)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces(204)
            .Produces(404)
            .Produces(409)
            .WithTags("LiveSessions")
            .WithSummary("Advance to the next turn");

        group.MapPost("/live-sessions/{sessionId}/advance-phase", HandleAdvancePhase)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces(204)
            .Produces(400)
            .Produces(404)
            .Produces(409)
            .WithTags("LiveSessions")
            .WithSummary("Advance to the next turn phase")
            .WithDescription("Advances the current turn phase. If at the last phase, wraps to phase 0. Issue #4761.");

        group.MapPut("/live-sessions/{sessionId}/phases", HandleConfigurePhases)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces(204)
            .Produces(400)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Configure turn phases")
            .WithDescription("Sets the phase names for the session's turn structure. Issue #4761.");

        group.MapPut("/live-sessions/{sessionId}/notes", HandleUpdateNotes)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces(204)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Update session notes");

        group.MapPut("/live-sessions/{sessionId}/game-state", HandleUpdateGameState)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces(204)
            .Produces(403)
            .Produces(404)
            .Produces(409)
            .WithTags("LiveSessions")
            .WithSummary("Update the live game-state (#3025 L1)");

        group.MapPost("/live-sessions/{sessionId}/save-complete", HandleSaveComplete)
            .RequireAuthenticatedUser()
            .RequireLiveSessionCreator() // #4763: only the creator controls the lifecycle
            .Produces(403)
            .Produces<SessionSaveResultDto>(200)
            .Produces(404)
            .Produces(409)
            .WithTags("LiveSessions")
            .WithSummary("Save complete session state")
            .WithDescription("Save complete session state with pause + snapshot + agent persist. Issue #122.");

        group.MapPost("/live-sessions/{sessionId}/setup-checklist", HandleGenerateSetupChecklist)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces<SetupChecklistData>(200)
            .Produces(400)
            .Produces(404)
            .Produces(401)
            .Produces(403) // #4206: RAG_OWNERSHIP_REQUIRED, il cancello della guida alla preparazione
            .WithTags("LiveSessions")
            .WithSummary("Generate setup checklist from game rulebook via RAG")
            .WithDescription("Generates a player-count-specific setup checklist by querying the game's PDF rulebook through the KnowledgeBase RAG pipeline.");

        group.MapPut("/live-sessions/{sessionId}/setup-checklist", HandleUpdateSetupChecklist)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces(204)
            .Produces(400)
            .Produces(404)
            .Produces(401)
            .WithTags("LiveSessions")
            .WithSummary("Update setup checklist state")
            .WithDescription("Replaces the setup checklist data, used when the user toggles components or completes steps in the setup wizard.");

        // === Diary (SP3) ===

        group.MapPost("/live-sessions/{sessionId}/diary", HandleAddDiaryEntry)
            .RequireAuthenticatedUser()
            .Produces<Guid>(201)
            .Produces(400)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .Produces(409)
            .WithTags("LiveSessions")
            .WithSummary("Add a diary entry to a live session")
            .WithDescription("Appends an immutable diary entry to the session. Returns the new entry id. 403 if caller is not a participant. 409 if session is Completed. Issue #2570 SP3.");

        group.MapGet("/live-sessions/{sessionId}/diary", HandleGetDiary)
            .RequireAuthenticatedUser()
            .Produces<IReadOnlyList<DiaryEntryDto>>(200)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Get diary entries for a live session")
            .WithDescription("Returns all diary entries ordered by CreatedAt ascending. 403 if caller is not a session participant. 404 if session not found. Issue #2570 SP3.");

        // The structured dispute v2 (open / respond / timeout / vote / tally) was retired by #4936: no client
        // since #1423, no path ever set its verdict, and it trusted player ids written in the request body.
        // The Arbitro tab uses SubmitRuleDispute and reads DisputesJson through the two GETs below.

        group.MapGet("/live-sessions/{sessionId}/disputes", HandleGetSessionDisputes)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces<GetSessionDisputesResult>(200)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Get the dispute history for a live session")
            .WithDescription("Returns all rule disputes recorded in a single live session, ordered by timestamp ascending. Powers the Arbitro tab's REST hydration on reload (#3391).");

        // #4769: administrators only. The handler reads DisputesJson of EVERY session of the game, whoever
        // took part: descriptions, verdicts (derived from the indexed rulebook, #4768), references and
        // RaisedByPlayerName. A participant reads their own session through /live-sessions/{id}/disputes.
        // The admin-route probe (NoDuplicateRouteTests.EveryAdminRoute_RejectsAPlainUser) covers this route by prefix.
        group.MapGet("/games/{gameId}/dispute-history", HandleGetDisputeHistory)
            .RequireAdminSession()
            .Produces<GetGameDisputeHistoryResult>(200)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Get game dispute history (admin)")
            .WithDescription("Admin only. Returns all rule dispute entries across every session played for a given game. Participants read their own session's disputes from GET /live-sessions/{sessionId}/disputes.");

        // === Queries ===
        // NOTE: Literal-segment routes MUST be registered before parameterized {sessionId} route
        // to prevent ASP.NET Core from trying to parse "active"/"code" as a Guid.

        group.MapGet("/live-sessions/active", HandleGetActiveSessions)
            .RequireAuthenticatedUser()
            .Produces<IReadOnlyList<LiveSessionSummaryDto>>(200)
            .WithTags("LiveSessions")
            .WithSummary("Get user's active sessions")
            .WithDescription("Retrieves all active (non-completed) sessions for the authenticated user.");

        // #5315: la pagina del gioco e il foglio «Chi gioca?». Sono letture dell'utente, non di una partita: come
        // /live-sessions/active, basta l'autenticazione, e ciascuna legge solo le partite del chiamante.
        group.MapGet("/live-sessions/game-summary", HandleGetGamePlaySummary)
            .RequireAuthenticatedUser()
            .Produces<GamePlaySummaryDto>(200)
            .Produces(401)
            .Produces(404)  // a private game that is not the caller's (or does not exist)
            .Produces(422)  // FluentValidation: neither gameId nor privateGameId, or both
            .WithTags("LiveSessions")
            .WithSummary("Get the caller's unfinished and last completed game on a game")
            .WithDescription("For the game page: the most recent unfinished live session (for «Riprendi», with playerCount: the seated players, without spectators or removed players) and the last completed one (date, duration, and players in seat order, without spectators or removed players, each with userId — null for a guest — and isWinner, true only for the sole player in first place) on a catalog game (gameId) or on the caller's private game (privateGameId), exactly one of the two. Counts only the sessions the caller created: a game created by someone else is not the caller's even if they sit in it with their account (decision of 2026-12-13). A player with an account has their profile name as other players see it (never the account's e-mail address nor a name shaped like one, at most 50 characters), the seat label when the profile has no usable one. Issue #5315.");

        // #5464: la barra «in corso» in cima a ogni pagina. Letterale, come game-summary: sta prima delle rotte con
        // {sessionId}.
        group.MapGet("/live-sessions/in-progress", HandleGetInProgressLiveSession)
            .RequireAuthenticatedUser()
            .Produces<InProgressLiveSessionDto>(200)
            .Produces(204)  // no game in progress
            .Produces(401)
            .WithTags("LiveSessions")
            .WithSummary("Get the live session the caller is playing")
            .WithDescription("For the bar at the top of every page: the live session the caller created that has started and is not finished (InProgress or Paused, with a start time), the most recently touched if there are several, with its status, startedAt, pausedAt (null while playing), playerCount (the seated players, without spectators or removed players) and its game (id, isPrivate, title, tint, coverUrl; a name-only session, a deleted game or a private game that is not the caller's has id null, the session's own name, the house tint and no cover). 204 when there is none. A session still in Created or Setup does not count: it has no start to show. Counts only the sessions the caller created, like game-summary (decision of 2026-12-13). Issue #5464.");

        group.MapGet("/live-sessions/recent-companions", HandleGetRecentCompanions)
            .RequireAuthenticatedUser()
            .Produces<IReadOnlyList<RecentCompanionDto>>(200)
            .Produces(401)
            .WithTags("LiveSessions")
            .WithSummary("Get the people the caller played with recently")
            .WithDescription("For the «Chi gioca?» sheet: the other players of the live sessions of the last 90 days the caller created (not the ones created by someone else, even with the caller seated: decision of 2026-12-13), accounts grouped by userId with their profile name as other players see it (never the account's e-mail address nor a name shaped like one, at most 50 characters like a seat; the seat label when the profile has no usable one) and guests by normalized name, most recent first, at most 8. Issue #5315.");

        group.MapGet("/live-sessions/code/{code}", HandleGetSessionByCode)
            .RequireAuthenticatedUser()
            // #4912: same bucket as GET /game-sessions/code/{code} — a guessed code is a guessed code.
            .RequireRateLimiting(RateLimitingServiceExtensions.SessionCodeReadPolicy)
            .Produces<LiveSessionDto>(200)
            .Produces(404)
            .Produces(429)
            .WithTags("LiveSessions")
            .WithSummary("Get live session by join code");

        group.MapGet("/live-sessions/code/{code}/public", HandleGetPublicSessionByCode)
            .AllowAnonymous()
            .RequireRateLimiting("LiveSessionCodeReadPublic")
            .Produces<PublicLiveSessionDto>(200)
            .Produces(404)
            .Produces(429)
            .WithTags("LiveSessions")
            .WithSummary("Get a live session lobby by join code (public, read-only)")
            .WithDescription("Public QR-code endpoint. Returns a narrow read-only lobby/scoreboard projection (no UserIds/Notes/scores history). Code-as-capability, optional auth. Rate-limited 60/min per IP. Issue #2590.");

        group.MapGet("/live-sessions/{sessionId}", HandleGetSession)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces<LiveSessionDto>(200)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Get live session by ID")
            .WithDescription("Retrieves full session details including players, scores, and teams.");

        group.MapGet("/live-sessions/{sessionId}/scores", HandleGetSessionScores)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces<IReadOnlyList<LiveSessionRoundScoreDto>>(200)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Get scores for a session");

        group.MapGet("/live-sessions/{sessionId}/players", HandleGetSessionPlayers)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces<IReadOnlyList<LiveSessionPlayerDto>>(200)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Get players in a session");

        group.MapGet("/live-sessions/{sessionId}/phases", HandleGetTurnPhases)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces<TurnPhasesDto>(200)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Get current turn phases")
            .WithDescription("Returns the current phase configuration and state. Issue #4761.");

        group.MapGet("/live-sessions/{sessionId}/tools", HandleGetSessionTools)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces<SessionToolsDto>(200)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Get session toolkit")
            .WithDescription("Returns the four implicit base tools and any custom ToolState items for the session. Issue #4969.");

        group.MapGet("/live-sessions/{sessionId}/context", HandleGetSessionContext)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces<GameSessionContextDto>(200)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Get game session context")
            .WithDescription("Builds a cross-context view of the session including expansions, KB cards, rulebook analyses, and degradation level. Issue #5579.");

        group.MapPost("/live-sessions/{sessionId}/context/refresh", HandleRefreshSessionContext)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces<GameSessionContextDto>(200)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Refresh game session context")
            .WithDescription("Rebuilds the session context, useful after indexing new PDFs or linking expansions. Issue #5579.");

        group.MapGet("/live-sessions/{sessionId}/resume-context", HandleGetResumeContext)
            .RequireAuthenticatedUser()
            .RequireLiveSessionParticipant()
            .Produces<SessionResumeContextDto>(200)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Get session resume context")
            .WithDescription("Get session resume context with recap, scores, and photos. Issue #122.");

        // NOTE: /{sessionId:guid}/stream uses a sub-segment and does NOT collide with /{sessionId:guid}
        // because ASP.NET Core route matching considers the trailing /stream literal.
        group.MapGet("/live-sessions/{sessionId:guid}/stream", HandleStreamAsync)
            .RequireAuthenticatedUser()
            .Produces(200)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .WithTags("LiveSessions")
            .WithSummary("Native SSE stream for live session events")
            .WithDescription(
                "Server-Sent Events stream for real-time live session updates via ILiveSessionStreamGateway. " +
                "Returns X-Warning-Code: stream-not-linked when session has no companion (TrackingSessionId null): " +
                "the session's own events still arrive, on the live channel, but are not replayed on reconnection. " +
                "Issue #2561 SP2 T4.");

        return group;
    }

    #region Command Handlers

    private static async Task<IResult> HandleCreateSession(
        [FromBody] CreateSessionRequest request,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();

        // #5315: il foglio «Chi gioca?» crea, fa sedere e avvia in una richiesta sola (il gestore lo fa in una
        // transazione). Un elemento nullo del roster diventa un nome vuoto, che il validatore rifiuta con un 422.
        var command = new CreateLiveSessionCommand(
            userId,
            request.GameName,
            request.GameId,
            request.Visibility,
            request.GroupId,
            request.ScoringDimensions,
            request.DimensionUnits,
            request.AgentMode,
            InitialPlayers: request.InitialPlayers?
                .Select(p => new LiveSessionInitialPlayer(p?.UserId, p?.DisplayName ?? string.Empty))
                .ToList(),
            StartImmediately: request.StartImmediately,
            PrivateGameId: request.PrivateGameId);

        var sessionId = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.Created($"/api/v1/live-sessions/{sessionId}", sessionId);
    }

    private static async Task<IResult> HandleStartSession(
        Guid sessionId,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // Issue #2587 Slice 1: Resolve user identity for quota enforcement and GameSession correlation.
        var (authenticated, session, error) = httpContext.TryGetActiveSession();
        if (!authenticated) return error!;

        var userId = session!.Principal!.Subject.Id;
        var userTier = UserTier.Parse(session.Principal!.Subject.Tier);
        var userRole = Role.Parse(session.Principal!.EffectiveActor.Role);

        await mediator.Send(
            new StartLiveSessionCommand(sessionId, userId, userTier, userRole),
            cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandlePauseSession(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.Send(new PauseLiveSessionCommand(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleResumeSession(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.Send(new ResumeLiveSessionCommand(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleCompleteSession(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        try
        {
            await mediator.Send(new CompleteLiveSessionCommand(sessionId), cancellationToken).ConfigureAwait(false);
        }
        catch (ConflictException)
        {
            // A second «Termina partita» on a game that is already completed answers 409, as it always
            // did — but it must still repair a night whose first follow-up failed (#4752): the link stuck
            // InProgress keeps «Concludi serata» and «Aggiungi partita» off, and without this nothing would
            // ever close it. The follow-up is idempotent and best-effort: it acts only on a COMPLETED live
            // game whose link is still open, so for any other conflict it does nothing.
            await mediator.Send(new CompleteNightLinkForLiveSessionCommand(sessionId), cancellationToken).ConfigureAwait(false);
            throw;
        }

        // #4752: a live game played from a game night closes that night's sitting too. A separate
        // command (best-effort, see its summary) because it opens its own transaction; a game that
        // belongs to no night is a no-op.
        await mediator.Send(new CompleteNightLinkForLiveSessionCommand(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleSaveSession(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.Send(new SaveLiveSessionCommand(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleAddPlayer(
        Guid sessionId,
        [FromBody] AddPlayerRequest request,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // #4398: il filtro della rotta controlla la partecipazione; che chi chiede sia il proprietario lo controlla
        // l'handler.
        var command = new AddPlayerToLiveSessionCommand(
            sessionId,
            request.DisplayName,
            request.Color,
            request.UserId,
            request.Role,
            request.AvatarUrl,
            RequestedByUserId: httpContext.User.GetUserId());

        var playerId = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.Created($"/api/v1/live-sessions/{sessionId}/players/{playerId}", playerId);
    }

    /// <summary>#5368: the caller accepts the seat proposed to them; the caller comes from the principal.</summary>
    private static async Task<IResult> HandleAcceptSeatProposal(
        Guid sessionId,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        await mediator.Send(
            new AcceptLiveSeatProposalCommand(sessionId, httpContext.User.GetUserId()),
            cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    /// <summary>#5368: the caller declines the seat proposed to them; the caller comes from the principal.</summary>
    private static async Task<IResult> HandleDeclineSeatProposal(
        Guid sessionId,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        await mediator.Send(
            new DeclineLiveSeatProposalCommand(sessionId, httpContext.User.GetUserId()),
            cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleRemovePlayer(
        Guid sessionId,
        Guid playerId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.Send(new RemovePlayerFromLiveSessionCommand(sessionId, playerId), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleUpdateTurnOrder(
        Guid sessionId,
        [FromBody] UpdateTurnOrderRequest request,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.Send(new UpdatePlayerOrderCommand(sessionId, request.PlayerIds), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleCreateTeam(
        Guid sessionId,
        [FromBody] CreateTeamRequest request,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var command = new CreateLiveSessionTeamCommand(sessionId, request.Name, request.Color);
        var teamId = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.Created($"/api/v1/live-sessions/{sessionId}/teams/{teamId}", teamId);
    }

    private static async Task<IResult> HandleAssignPlayerToTeam(
        Guid sessionId,
        Guid teamId,
        Guid playerId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.Send(new AssignPlayerToTeamCommand(sessionId, playerId, teamId), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleRecordScore(
        Guid sessionId,
        [FromBody] RecordScoreRequest request,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var command = new RecordLiveSessionScoreCommand(
            sessionId, request.PlayerId, request.Round, request.Dimension, request.Value, request.Unit);
        // #4728: the write answers with the value it replaced, so the score sheet can say what changed.
        var written = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.Ok(written);
    }

    private static async Task<IResult> HandleEditScore(
        Guid sessionId,
        [FromBody] RecordScoreRequest request,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var command = new EditLiveSessionScoreCommand(
            sessionId, request.PlayerId, request.Round, request.Dimension, request.Value, request.Unit);
        // #4728: the write answers with the value it replaced, so the score sheet can say what changed.
        var written = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.Ok(written);
    }

    private static async Task<IResult> HandleUndoScore(
        Guid sessionId,
        [FromBody] UndoScoreRequest request,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var command = new UndoLiveSessionScoreCommand(
            sessionId, request.PlayerId, request.Round, request.Dimension, request.WrittenValue, request.PreviousValue);
        await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleAdvanceTurn(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.Send(new AdvanceLiveSessionTurnCommand(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleAdvancePhase(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.Send(new AdvanceLiveSessionPhaseCommand(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleConfigurePhases(
        Guid sessionId,
        [FromBody] ConfigurePhasesRequest request,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.Send(new ConfigureLiveSessionPhasesCommand(sessionId, request.PhaseNames), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleUpdateNotes(
        Guid sessionId,
        [FromBody] UpdateNotesRequest request,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.Send(new UpdateLiveSessionNotesCommand(sessionId, request.Notes), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleSaveComplete(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(
            new SaveCompleteSessionStateCommand(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGenerateSetupChecklist(
        Guid sessionId,
        [FromBody] GenerateSetupChecklistRequest request,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // #4234: passa chi chiede, che deve essere un partecipante. La guida alla preparazione legge
        // la KB del gioco, e il cancello RAG valuta l'accesso dell'host della sessione.
        var (authenticated, session, error) = httpContext.TryGetActiveSession();
        if (!authenticated) return error!;

        var checklist = await mediator.Send(
            new GenerateSetupChecklistCommand(
                sessionId,
                request.PlayerCount,
                session!.Principal!.Subject.Id),
            cancellationToken).ConfigureAwait(false);
        return Results.Ok(checklist);
    }

    private static async Task<IResult> HandleUpdateSetupChecklist(
        Guid sessionId,
        [FromBody] SetupChecklistData checklist,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.Send(
            new UpdateSetupChecklistCommand(sessionId, checklist), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    // === Diary handlers (SP3 T5) ===

    /// <summary>
    /// POST /api/v1/live-sessions/{sessionId}/diary — Issue #2570 SP3 T5.
    /// AuthorId is taken from the authenticated user's claims (not from the body).
    /// 409 (Completed session) and 404 (not found) propagate from the command handler via middleware.
    /// </summary>
    private static async Task<IResult> HandleAddDiaryEntry(
        Guid sessionId,
        [FromBody] AddDiaryEntryRequest request,
        HttpContext httpContext,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var authorId = httpContext.User.GetUserId();

        var entryId = await mediator.Send(
            new AddDiaryEntryCommand(sessionId, authorId, request.Text),
            cancellationToken).ConfigureAwait(false);

        return Results.Created($"/api/v1/live-sessions/{sessionId}/diary/{entryId}", entryId);
    }

    /// <summary>
    /// PUT /api/v1/live-sessions/{sessionId}/game-state — #3025 L1.
    /// Replaces the opaque live game-state. 204 on success; 403 non-participant;
    /// 404 session not found; 409 if the session is Completed.
    /// </summary>
    private static async Task<IResult> HandleUpdateGameState(
        Guid sessionId,
        [FromBody] UpdateGameStateRequest request,
        HttpContext httpContext,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();

        await mediator.Send(
            new UpdateLiveGameStateCommand(sessionId, userId, request.State),
            cancellationToken).ConfigureAwait(false);

        return Results.NoContent();
    }

    /// <summary>
    /// GET /api/v1/live-sessions/{sessionId}/diary — Issue #2570 SP3 T5.
    /// Returns all diary entries ordered by CreatedAt ascending. 404 if session not found.
    /// 403 if the caller is not the session creator or an active participant.
    /// </summary>
    private static async Task<IResult> HandleGetDiary(
        Guid sessionId,
        HttpContext httpContext,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();

        var entries = await mediator.Send(
            new GetLiveSessionDiaryQuery(sessionId, userId),
            cancellationToken).ConfigureAwait(false);

        return Results.Ok(entries);
    }

    private static async Task<IResult> HandleGetDisputeHistory(
        Guid gameId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(
            new GetGameDisputeHistoryQuery(gameId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetSessionDisputes(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(
            new GetSessionDisputesQuery(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    #endregion

    #region Query Handlers

    private static async Task<IResult> HandleGetSession(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetLiveSessionQuery(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetSessionByCode(
        string code,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // #4939: the full session is for the creator or an active player; anyone else gets the 404 of an unknown
        // code. The lobby preview for whoever holds the code is the /public route below (#2590).
        var userId = httpContext.User.GetUserId();
        var result = await mediator.Send(new GetLiveSessionByCodeQuery(code, userId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    /// <summary>
    /// GET /api/v1/live-sessions/code/{code}/public — Issue #2590.
    /// Public, anonymous, rate-limited narrow lobby projection. Returns 404 for an unknown code.
    /// </summary>
    private static async Task<IResult> HandleGetPublicSessionByCode(
        string code,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator
            .Send(new GetPublicLiveSessionByCodeQuery(code), cancellationToken)
            .ConfigureAwait(false);

        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> HandleGetActiveSessions(
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var result = await mediator.Send(new GetUserActiveSessionsQuery(userId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    /// <summary>
    /// GET /api/v1/live-sessions/game-summary?gameId=|privateGameId= — #5315. 422 senza nessuno dei due o con
    /// entrambi (validatore); 404 per il gioco privato di un altro utente.
    /// </summary>
    private static async Task<IResult> HandleGetGamePlaySummary(
        [FromQuery] Guid? gameId,
        [FromQuery] Guid? privateGameId,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var result = await mediator
            .Send(new GetGamePlaySummaryQuery(userId, gameId, privateGameId), cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }

    /// <summary>GET /api/v1/live-sessions/in-progress — #5464. 204 se il chiamante non ha una partita iniziata.</summary>
    private static async Task<IResult> HandleGetInProgressLiveSession(
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var result = await mediator.Send(new GetInProgressLiveSessionQuery(userId), cancellationToken).ConfigureAwait(false);
        return result is null ? Results.NoContent() : Results.Ok(result);
    }

    /// <summary>GET /api/v1/live-sessions/recent-companions — #5315.</summary>
    private static async Task<IResult> HandleGetRecentCompanions(
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var result = await mediator.Send(new GetRecentCompanionsQuery(userId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetSessionScores(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetSessionScoresQuery(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetSessionPlayers(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetSessionPlayersQuery(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetTurnPhases(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetTurnPhasesQuery(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetSessionTools(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetSessionToolsQuery(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetSessionContext(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetGameSessionContextQuery(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleRefreshSessionContext(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new RefreshGameSessionContextQuery(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetResumeContext(
        Guid sessionId,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(
            new GetSessionResumeContextQuery(sessionId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    /// <summary>
    /// Native SSE stream for live session events — Issue #2561 SP2 T4.
    /// Mirrors the v2 legacy loop in SessionQueryEndpoints.cs:319-418 but uses
    /// ILiveSessionStreamGateway (GameManagement ACL) instead of ISessionBroadcastService.
    /// </summary>
    private static async Task<IResult> HandleStreamAsync(
        Guid sessionId,
        HttpContext httpContext,
        [FromServices] IMediator mediator,
        [FromServices] ILiveSessionStreamGateway gateway,
        [FromQuery] string? lastEventId,
        CancellationToken ct)
    {
        var userId = httpContext.User.GetUserId();
        if (userId == Guid.Empty)
            return Results.Unauthorized();

        // CQRS authz + companion-presence check — no direct repo injection in endpoints.
        var ctx = await mediator
            .Send(new GetLiveSessionStreamContextQuery(sessionId, userId), ct)
            .ConfigureAwait(false);

        if (!ctx.Found)
            return Results.NotFound(new { error = "Live session not found" });

        if (!ctx.Authorized)
            return Results.StatusCode(403);

        // SP5-c (#2600 Task 2): lazily provision a companion for legacy GameId-backed sessions
        // that pre-date the SP0 Saga (TrackingSessionId == null && GameId != null).
        // The handler is idempotent and is a no-op for free-form (GameId == null) sessions and
        // for sessions that already have a companion. The gateway re-reads the session inside
        // SubscribeAsync so it will pick up the freshly-persisted TrackingSessionId.
        //
        // EnsureCompanionCommand returns the post-ensure TrackingSessionId:
        //   non-null → session is now linked (pre-existing OR just created on this subscribe)
        //   null     → free-form session; genuinely unlinked: no companion events, and the session's
        //              own events arrive on the live channel without replay (#4114).
        // We use this POST-ensure value for the warning header to avoid emitting a stale
        // "stream-not-linked" on the exact subscribe that just fixed the session (final-review fix).
        bool isLinkedAfterEnsure;
        if (ctx.HasCompanion)
        {
            // Already linked before we ran — skip the command, preserve the known state.
            isLinkedAfterEnsure = true;
        }
        else
        {
            var ensuredTrackingId = await mediator
                .Send(new EnsureCompanionCommand(sessionId), ct)
                .ConfigureAwait(false);
            isLinkedAfterEnsure = ensuredTrackingId.HasValue;
        }

        // Set SSE response headers — must happen before the first Write call.
        httpContext.Response.Headers.Append("Content-Type", "text/event-stream");
        httpContext.Response.Headers.Append("Cache-Control", "no-cache");
        httpContext.Response.Headers.Append("Connection", "keep-alive");
        httpContext.Response.Headers.Append("X-Accel-Buffering", "no");

        // Warn caller when session has no companion: no companion events, and no replay of the
        // session's own events, which the gateway publishes on the live channel (#4114).
        // The connection stays open with heartbeats so the client can reconnect after SP0 is provisioned.
        // Uses the POST-ensure value so a lazy-created companion on this subscribe does NOT trigger the warning.
        if (!isLinkedAfterEnsure)
            httpContext.Response.Headers.Append("X-Warning-Code", "stream-not-linked");

        // Commit the 200 status + SSE headers immediately, before any blocking gateway call.
        // Without this flush, TestHost and some proxies hold off sending the response until
        // the first body write — meaning an unhandled exception could still produce a 500 here.
        httpContext.Response.StatusCode = 200;
        await httpContext.Response.Body.FlushAsync(ct).ConfigureAwait(false);

        // AC-OBS-1 (#2561 SP2 T12): track active connections + reconnects.
        // Inc happens after auth + header flush so only live connections count.
        MeepleAiMetrics.IncrementLiveSseActiveConnections();
        if (!string.IsNullOrEmpty(lastEventId))
            MeepleAiMetrics.RecordLiveSseReconnect();

        // Heartbeat task: write a comment every 30 s to keep the connection alive.
        using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var heartbeatTask = Task.Run(async () =>
        {
            while (!heartbeatCts.Token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), heartbeatCts.Token).ConfigureAwait(false);
                    await httpContext.Response.WriteAsync(
                        $"event: heartbeat\ndata: {{\"timestamp\":\"{DateTime.UtcNow:O}\"}}\n\n",
                        heartbeatCts.Token).ConfigureAwait(false);
                    await httpContext.Response.Body.FlushAsync(heartbeatCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, heartbeatCts.Token);

        try
        {
            // Without a companion the gateway still reads the live channels (toolkit, widgets, and the
            // session's own events since #4114); only the companion pump is skipped.
            await foreach (var evt in gateway
                .SubscribeAsync(sessionId, userId, lastEventId, ct)
                .ConfigureAwait(false)
                .WithCancellation(ct))
            {
                var json = JsonSerializer.Serialize(evt.Data, SseJsonOptions);

                if (evt.Id is not null)
                    await httpContext.Response.WriteAsync($"id: {evt.Id}\n", ct).ConfigureAwait(false);

                await httpContext.Response.WriteAsync($"event: {evt.Type}\n", ct).ConfigureAwait(false);
                await httpContext.Response.WriteAsync($"data: {json}\n\n", ct).ConfigureAwait(false);
                await httpContext.Response.Body.FlushAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected: client disconnected or server shutting down — do not propagate to middleware.
        }
        catch (Exception)
        {
            // I/O write fault on an already-committed 200 SSE stream (e.g. IOException,
            // ConnectionResetException) — swallow to avoid a spurious 500 in middleware logs.
            // The connection is already broken; nothing meaningful can be written.
        }
        finally
        {
            // AC-OBS-1 (#2561 SP2 T12): decrement active-connections gauge on every exit path.
            MeepleAiMetrics.DecrementLiveSseActiveConnections();

            await heartbeatCts.CancelAsync().ConfigureAwait(false);
            // Wait for heartbeat task to finish (it's already watching ct).
            // Both OperationCanceledException (normal) and any other I/O exception are benign here —
            // the heartbeat loop already exited because the connection is closing.
            try
            {
                await heartbeatTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected: CancellationToken was cancelled — heartbeat task exited normally.
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                // I/O error after client disconnect — ignore, we're already in teardown.
            }
        }

        return Results.Empty;
    }

    private static readonly JsonSerializerOptions SseJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    #endregion

    #region Request Models

    private sealed record CreateSessionRequest(
        string GameName,
        Guid? GameId = null,
        PlayRecordVisibility Visibility = PlayRecordVisibility.Private,
        Guid? GroupId = null,
        List<string>? ScoringDimensions = null,
        Dictionary<string, string>? DimensionUnits = null,
        AgentSessionMode AgentMode = AgentSessionMode.None,
        Guid? PrivateGameId = null,
        List<InitialPlayerRequest>? InitialPlayers = null,
        bool StartImmediately = false);

    /// <summary>#5315: un giocatore del foglio «Chi gioca?»; senza <c>UserId</c> è un ospite senza account.</summary>
    private sealed record InitialPlayerRequest(string DisplayName, Guid? UserId = null);

    private sealed record AddPlayerRequest(
        string DisplayName,
        PlayerColor Color,
        Guid? UserId = null,
        PlayerRole? Role = null,
        string? AvatarUrl = null);

    private sealed record UpdateTurnOrderRequest(List<Guid> PlayerIds);

    private sealed record CreateTeamRequest(string Name, string Color);

    private sealed record RecordScoreRequest(
        Guid PlayerId,
        int Round,
        string Dimension,
        int Value,
        string? Unit = null);

    private sealed record UndoScoreRequest(
        Guid PlayerId,
        int Round,
        string Dimension,
        int WrittenValue,
        int? PreviousValue);

    private sealed record UpdateNotesRequest(string? Notes);

    private sealed record ConfigurePhasesRequest(string[] PhaseNames);

    private sealed record GenerateSetupChecklistRequest(int PlayerCount);

    // Diary (SP3) request model
    private sealed record AddDiaryEntryRequest(string Text);

    /// <summary>Body for PUT /live-sessions/{id}/game-state. Opaque JSON (#3025 L1).</summary>
    private sealed record UpdateGameStateRequest(System.Text.Json.JsonElement State);

    #endregion
}
