using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Application.DTOs;
using Api.BoundedContexts.SessionTracking.Domain.Enums;
using Api.Extensions;
using MediatR;

namespace Api.Routing;

/// <summary>
/// Core session command endpoints: create, update score, add participant, add note, finalize, roll dice.
/// </summary>
internal static class SessionCommandEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        MapCreateSessionEndpoint(group);
        MapUpdateScoreEndpoint(group);
        MapUpdateSessionScoresEndpoint(group); // T10 #1896 — polymorphic
        MapAddParticipantEndpoint(group);
        MapAddNoteEndpoint(group);
        MapFinalizeSessionEndpoint(group);
        MapRollDiceEndpoint(group);
    }

    /// <summary>
    /// Asse A semantic alignment #1896 (T10, DEC-1): request DTO for the polymorphic
    /// scores update endpoint. Distinct from <see cref="UpdateScoreCommand"/> (per-participant
    /// score entry) — this carries the polymorphic <c>ScoringType</c> + <c>ScoreData</c>
    /// JSON payload validated by per-type IScoringStrategy.
    /// </summary>
    public record UpdateSessionScoresRequest(ScoreType ScoringType, string ScoreData);

    /// <summary>
    /// #2920: request body for <c>POST /game-sessions</c>. Deliberately EXCLUDES the internal-only
    /// orchestration flags on <see cref="CreateSessionCommand"/> — <c>GamebookCampaignId</c>,
    /// <c>SkipGameNightEnvelope</c>, <c>SkipKbReadinessGate</c> — so a client cannot forge them.
    /// Those are set only by internal MediatR orchestrators (StartGameNight / AttachGamebookCampaign
    /// / the standalone gamebook handler). Binding the command directly let a client send e.g.
    /// <c>skipKbReadinessGate: true</c> to bypass the KB-readiness gate.
    ///
    /// <para>Also EXCLUDES <c>UserId</c>: the session owner is derived from the authenticated
    /// principal in the endpoint, never from the request body. Binding a body-supplied UserId
    /// was an IDOR (owner spoofing + victim concurrent-session-quota exhaustion) — any authenticated
    /// caller could create a session owned by an arbitrary victim.</para>
    /// </summary>
    public record CreateSessionRequest(
        Guid GameId,
        string SessionType,
        DateTime? SessionDate,
        string? Location,
        List<ParticipantDto> Participants,
        Guid? GameNightEventId = null,
        IReadOnlyList<string>? GuestNames = null,
        GameStateTier StateTier = GameStateTier.Minimal)
    {
        /// <summary>
        /// Maps to <see cref="CreateSessionCommand"/> for the given server-derived owner
        /// <paramref name="userId"/> (the authenticated principal), leaving the internal-only flags
        /// (<c>GamebookCampaignId</c>, <c>SkipGameNightEnvelope</c>, <c>SkipKbReadinessGate</c>)
        /// at their safe defaults (<c>null</c>/<c>false</c>/<c>false</c>).
        /// </summary>
        public CreateSessionCommand ToCommand(Guid userId) => new(
            userId,
            GameId,
            SessionType,
            SessionDate,
            Location,
            Participants,
            GameNightEventId: GameNightEventId,
            GuestNames: GuestNames,
            StateTier: StateTier);
    }

    private static void MapCreateSessionEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/game-sessions", async (
            CreateSessionRequest request,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            // IDOR guard: derive the session owner from the authenticated principal,
            // never from the request body — a client must not be able to create a
            // session owned by (or consume the concurrent-session quota of) another user.
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            // #5338: the owner's seat is the caller's, whatever the body says; every other seat is a guest or the caller.
            SeatLinkGuard.EnsureOnlyTheCaller(userId, (request.Participants ?? []).Where(p => !p.IsOwner).Select(p => p.UserId));

            var result = await mediator.Send(request.ToCommand(userId), ct).ConfigureAwait(false);
            return Results.Created($"/api/v1/game-sessions/{result.SessionId}", result);
        })
        .RequireAuthenticatedUser()
        .WithName("CreateSession")
        .WithTags("SessionTracking")
        .WithSummary("Create a new collaborative game session")
        .Produces(201)
        .Produces(400)  // validation, and #5362 the tracking-session quota of the caller's tier: {"error":"quota_exceeded"}
        .Produces(401)
        .Produces(403)  // #5315: gameNightEventId of a night the caller does not sit at (organizer, RSVP member, accepted email guest)
        .Produces(404)  // gameNightEventId of a night that does not exist
        .Produces(409)  // a night that takes no more games (not Published/InProgress, or 5 open sessions), or a concurrent attach
        .Produces(422); // #5338: a participant other than the owner linked to a userId that is not the caller's;
                        // #5362: the game's rulebook is not ready yet: {"error":"kb_not_ready"} (CreateSessionCommandHandler)
    }

    /// <summary>
    /// DEPRECATED (#2433): per-participant score entry endpoint. Superseded by the
    /// polymorphic <see cref="MapUpdateSessionScoresEndpoint"/> at
    /// <c>PUT /game-sessions/{id}/scores-polymorphic</c> (Asse A #1896 T10).
    /// Slated for removal after a 30-day deprecation window starting on the merge
    /// date of #2433. New clients MUST migrate. Existing callers receive RFC 8594
    /// <c>Deprecation: true</c> and <c>Link: ...; rel="successor-version"</c>
    /// response headers and the OpenAPI operation is flagged <c>deprecated</c>.
    /// </summary>
    private static void MapUpdateScoreEndpoint(RouteGroupBuilder group)
    {
        group.MapPut("/game-sessions/{sessionId:guid}/scores", HandleUpdateScoreLegacy)
        .RequireAuthenticatedUser()
        .WithName("UpdateScore")
        .WithTags("SessionTracking")
        .WithSummary("[DEPRECATED #2433] Update participant score — migrate to /scores-polymorphic")
        .WithDescription(
            "DEPRECATED (#2433): per-participant score entry. New clients MUST use " +
            "PUT /game-sessions/{id}/scores-polymorphic (Asse A #1896 T10), which accepts a " +
            "polymorphic ScoringType + ScoreData JSON payload with per-type schema validation. " +
            "Removal scheduled after a 30-day deprecation window from the merge of #2433.")
        .AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Deprecated = true;
            return Task.CompletedTask;
        })
        .WithMetadata(new ObsoleteAttribute(
            "#2433: legacy per-participant score endpoint. Use UpdateSessionScoresCommand at " +
            "PUT /game-sessions/{id}/scores-polymorphic. Removal scheduled after a 30-day " +
            "deprecation window from #2433 merge."))
        .Produces(200)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404);
    }

    // RFC 8594 deprecation metadata for the legacy PUT /scores endpoint (#2433).
    // Deprecation: the date this endpoint was marked deprecated (this PR's intended
    //              merge date — locked at code authoring time so the wire format is
    //              a static HTTP-date, per RFC 8594 §2 + RFC 7231 §7.1.1.1).
    // Sunset:      the planned removal date (Deprecation + 30 days), so consumers
    //              have a machine-readable cutoff (RFC 8594 §4).
    // The values stay valid even if the merge slips by a day — the headers are an
    // advance warning, not a hard contract.
    private const string DeprecationDate = "Sun, 21 Jun 2026 00:00:00 GMT";
    private const string SunsetDate = "Tue, 21 Jul 2026 00:00:00 GMT";

    private static async Task<IResult> HandleUpdateScoreLegacy(
        Guid sessionId,
        UpdateScoreCommand command,
        HttpContext httpContext,
        IMediator mediator,
        HttpResponse response,
        CancellationToken ct)
    {
        // Ensure route parameter matches command
        if (sessionId != command.SessionId)
        {
            return Results.BadRequest(new { error = "Session ID mismatch" });
        }

        // IDOR guard: derive the caller identity from the authenticated principal and
        // authoritatively override any body-supplied RequestedBy. The handler verifies the
        // caller is the session owner or a registered participant.
        var userId = httpContext.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var result = await mediator.Send(command with { RequestedBy = userId }, ct).ConfigureAwait(false);

        // RFC 8594 deprecation signalling — set AFTER the command succeeds so the
        // headers do not leak onto error responses produced by exception middleware.
        // - Deprecation: when the deprecation started (HTTP-date per RFC 8594 §2).
        // - Sunset:      when the endpoint is scheduled for removal (RFC 8594 §4).
        // - Link:        successor endpoint, for HATEOAS-aware auto-discovery.
        response.Headers.Append("Deprecation", DeprecationDate);
        response.Headers.Append("Sunset", SunsetDate);
        response.Headers.Append(
            "Link",
            $"</api/v1/game-sessions/{sessionId}/scores-polymorphic>; rel=\"successor-version\"");

        return Results.Ok(result);
    }

    /// <summary>
    /// Asse A semantic alignment #1896 (T10, DEC-1): polymorphic mid-game score update
    /// endpoint. Mounted at <c>/game-sessions/{id}/scores-polymorphic</c> to avoid clashing
    /// with the legacy <see cref="UpdateScoreCommand"/> endpoint at
    /// <c>/game-sessions/{id}/scores</c> (per-participant score entry).
    ///
    /// <para>Payload: <c>{ scoringType: Points|BinaryWin|Objectives|Ranking, scoreData: "JSON string" }</c>.
    /// FluentValidation enforces per-type JSON schema via <c>ScoringStrategyFactory</c>.
    /// Returns the computed winner playerId when a single winner can be determined.</para>
    /// </summary>
    private static void MapUpdateSessionScoresEndpoint(RouteGroupBuilder group)
    {
        group.MapPut("/game-sessions/{sessionId:guid}/scores-polymorphic", async (
            Guid sessionId,
            UpdateSessionScoresRequest request,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            // IDOR guard (security review high-priority): extract authenticated user id
            // from claims; handler verifies the caller is the session owner or a participant.
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            var command = new UpdateSessionScoresCommand(sessionId, request.ScoringType, request.ScoreData, userId);
            var result = await mediator.Send(command, ct).ConfigureAwait(false);
            return Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("UpdateSessionScoresPolymorphic")
        .WithTags("SessionTracking")
        .WithSummary("Update session polymorphic scores (Points/BinaryWin/Objectives/Ranking)")
        .WithDescription("Asse A #1896 (T10): replaces ScoringType + ScoreData atomically with per-type JSON schema validation. Caller must be session owner or registered participant (IDOR-protected).")
        .Produces(200)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404);
    }

    private static void MapAddParticipantEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/game-sessions/{sessionId:guid}/participants", async (
            Guid sessionId,
            AddParticipantCommand command,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            if (sessionId != command.SessionId)
            {
                return Results.BadRequest(new { error = "Session ID mismatch" });
            }

            // IDOR guard: derive the caller identity from the authenticated principal and
            // authoritatively override any body-supplied RequestedBy. The handler verifies the
            // caller is the session owner or a registered participant.
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            SeatLinkGuard.EnsureOnlyTheCaller(userId, command.UserId); // #5338

            var result = await mediator.Send(command with { RequestedBy = userId }, ct).ConfigureAwait(false);
            return Results.Created($"/api/v1/sessions/{sessionId}/participants/{result.ParticipantId}", result);
        })
        .RequireAuthenticatedUser()
        .WithName("AddParticipant")
        .WithTags("SessionTracking")
        .WithSummary("Add participant to session")
        .Produces(201)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404)
        .Produces(422); // #5338: a userId that is not the caller's
    }

    private static void MapAddNoteEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/game-sessions/{sessionId:guid}/notes", async (
            Guid sessionId,
            AddNoteCommand command,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            if (sessionId != command.SessionId)
            {
                return Results.BadRequest(new { error = "Session ID mismatch" });
            }

            // IDOR guard: derive the caller identity from the authenticated principal and
            // authoritatively override any body-supplied RequestedBy. The handler verifies the
            // caller is the session owner or a registered participant.
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            var result = await mediator.Send(command with { RequestedBy = userId }, ct).ConfigureAwait(false);
            return Results.Created($"/api/v1/sessions/{sessionId}/notes/{result.NoteId}", result);
        })
        .RequireAuthenticatedUser()
        .WithName("AddNote")
        .WithTags("SessionTracking")
        .WithSummary("Add note to session")
        .Produces(201)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404);
    }

    private static void MapFinalizeSessionEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/game-sessions/{sessionId:guid}/finalize", async (
            Guid sessionId,
            FinalizeSessionCommand command,
            HttpContext httpContext,
            IMediator mediator,
            HttpResponse response,
            CancellationToken ct) =>
        {
            if (sessionId != command.SessionId)
            {
                return Results.BadRequest(new { error = "Session ID mismatch" });
            }

            // IDOR guard: derive the caller identity from the authenticated principal and
            // authoritatively override any body-supplied RequestedBy. The handler verifies the
            // caller is the session owner or a registered participant.
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            var result = await mediator.Send(command with { RequestedBy = userId }, ct).ConfigureAwait(false);

            // Invariante #13 (#1896 WP2 T4): non-blocking warning header for FE toast when
            // a draft+live session coexist in the same GameNightEvent. The operation itself
            // succeeded (200 OK); the header is purely informational.
            if (result.LiveActiveWarning)
            {
                response.Headers.Append("X-Warning-Code", "SAVED_WHILE_LIVE_ACTIVE");
            }

            return Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("FinalizeSession")
        .WithTags("SessionTracking")
        .WithSummary("Finalize session with final rankings")
        .Produces(200)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404);
    }

    private static void MapRollDiceEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/game-sessions/{sessionId:guid}/dice", async (
            Guid sessionId,
            RollDiceCommand command,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            if (sessionId != command.SessionId)
            {
                return Results.BadRequest(new { error = "Session ID mismatch" });
            }

            // IDOR guard: derive the caller identity from the authenticated principal and
            // authoritatively override any body-supplied RequestedBy. The handler verifies the
            // caller is the session owner or a registered participant.
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            var result = await mediator.Send(command with { RequestedBy = userId }, ct).ConfigureAwait(false);
            return Results.Created($"/api/v1/game-sessions/{sessionId}/dice/{result.DiceRollId}", result);
        })
        .RequireAuthenticatedUser()
        .WithName("RollDice")
        .WithTags("SessionTracking", "Dice")
        .WithSummary("Roll dice in a session")
        .WithDescription("Rolls dice using standard formulas (e.g., 2d6+3, 1d20-2). Broadcasts result via SSE.")
        .Produces(201)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404)
        .Produces(409);
    }
}
