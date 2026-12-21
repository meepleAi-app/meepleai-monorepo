using System.Text.Json;
using Api.BoundedContexts.GameManagement.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Application.Queries;
using Api.BoundedContexts.SessionTracking.Application.Services;
using Api.BoundedContexts.SessionTracking.Domain.Enums;
using Api.Extensions;
using Api.Infrastructure;
using Api.SharedKernel.Domain.ValueObjects;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Api.Routing;

/// <summary>
/// Session Flow v2.1 — T9 routing.
/// Exposes the HTTP surface for the "1-click start → play → pause/resume → diary"
/// session flow:
/// <list type="bullet">
///   <item><c>GET  /games/{gameId}/kb-readiness</c> — pre-session KB probe (T3)</item>
///   <item><c>POST /sessions/{sessionId}/pause</c> — pause an active session (T5)</item>
///   <item><c>POST /sessions/{sessionId}/resume</c> — resume a paused session (T5)</item>
///   <item><c>PUT  /sessions/{sessionId}/turn-order</c> — manual or seeded-random turn order (T6)</item>
///   <item><c>POST /sessions/{sessionId}/scores-with-diary</c> — upsert score with diary (T8)</item>
///   <item><c>GET  /sessions/{sessionId}/diary</c> — read single-session diary (T9)</item>
///   <item><c>GET  /game-nights/{gameNightId}/diary</c> — read cross-session night diary (T9)</item>
///   <item><c>GET  /sessions/current</c> — orphan recovery probe (Plan 1bis T4)</item>
/// </list>
/// <para>
/// The score endpoint uses <c>/scores-with-diary</c> to avoid colliding with the
/// pre-existing <c>PUT /game-sessions/{id}/scores</c> route (GST-003) which wires
/// the legacy <see cref="UpdateScoreCommand"/>. Session Flow v2.1 dispatches the
/// diary-aware <see cref="UpsertScoreWithDiaryCommand"/>.
/// </para>
/// </summary>
internal static class SessionFlowEndpoints
{
    public static void MapSessionFlowEndpoints(this IEndpointRouteBuilder app)
    {
        // KB readiness probe (read)
        app.MapGet("/games/{gameId:guid}/kb-readiness", async (
            Guid gameId,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            // #5281: ready for whom asks — the PDFs the answers read for them (ADR-101).
            var viewer = PdfViewer.Of(httpContext.User.GetUserId());
            var result = await mediator.Send(new GetKbReadinessQuery(gameId, viewer), ct).ConfigureAwait(false);
            return Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("SessionFlow_GetKbReadiness")
        .WithTags("SessionFlow")
        .WithSummary("Probe whether the Knowledge Base for a game is ready to power an agent.")
        .Produces(200)
        .Produces(401);

        // #3662: era `/sessions/{sessionId:guid}/pause`, che COLLIDEVA con
        // `GameEndpoints.MapPost("/sessions/{id}/pause")`. Le due route stanno sotto lo stesso
        // prefisso /api/v1 e appartengono a bounded context diversi: questa opera su
        // SessionTracking.Session, quella su GameSession. La variante con vincolo `:guid` e' piu'
        // specifica, quindi vinceva SEMPRE il match -- gli id sono GUID -- e rendeva l'altra
        // irraggiungibile.
        //
        // Conseguenza in produzione: la lista delle sessioni attive mostra GameSession (arrivano
        // da /sessions/active, servito da IGameSessionRepository) e mettere in pausa dalla lista
        // mandava quell'id qui, ottenendo 404. `useActiveSessions` era rotto.
        //
        // Le sessioni di SessionTracking si creano su `POST /api/v1/game-sessions`: e' li' che
        // appartengono le loro operazioni di ciclo di vita. Spostandole si toglie la collisione
        // senza perdere nessuno dei due comportamenti.
        app.MapPost("/game-sessions/{sessionId:guid}/pause", async (
            Guid sessionId,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            await mediator.Send(new PauseSessionCommand(sessionId, userId), ct).ConfigureAwait(false);
            return Results.NoContent();
        })
        .RequireAuthenticatedUser()
        .WithName("SessionFlow_PauseSession")
        .WithTags("SessionFlow")
        .WithSummary("Pause an active session.")
        .Produces(204)
        .Produces(401)
        .Produces(403)
        .Produces(404)
        .Produces(409);

        // Resume session
        app.MapPost("/game-sessions/{sessionId:guid}/resume", async (
            Guid sessionId,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            await mediator.Send(new ResumeSessionCommand(sessionId, userId), ct).ConfigureAwait(false);
            return Results.NoContent();
        })
        .RequireAuthenticatedUser()
        .WithName("SessionFlow_ResumeSession")
        .WithTags("SessionFlow")
        .WithSummary("Resume a paused session (auto-pausing any other active session in the same night).")
        .Produces(204)
        .Produces(401)
        .Produces(403)
        .Produces(404)
        .Produces(409);

        // Set turn order
        app.MapPut("/sessions/{sessionId:guid}/turn-order", async (
            Guid sessionId,
            SetTurnOrderRequestBody body,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            if (body is null || string.IsNullOrWhiteSpace(body.Method))
            {
                return Results.BadRequest(new { error = "Method is required." });
            }

            if (!Enum.TryParse<TurnOrderMethod>(body.Method, ignoreCase: true, out var method))
            {
                return Results.BadRequest(new { error = $"Unknown turn order method: {body.Method}" });
            }

            var result = await mediator
                .Send(new SetTurnOrderCommand(sessionId, userId, method, body.Order), ct)
                .ConfigureAwait(false);
            return Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("SessionFlow_SetTurnOrder")
        .WithTags("SessionFlow")
        .WithSummary("Set the turn order for a session (manual list or cryptographic shuffle).")
        .Produces(200)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404);

        // Advance turn (Plan 1bis T1)
        app.MapPost("/sessions/{sessionId:guid}/turn/advance", async (
            Guid sessionId,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            var result = await mediator
                .Send(new AdvanceTurnCommand(sessionId, userId), ct)
                .ConfigureAwait(false);
            return Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("SessionFlow_AdvanceTurn")
        .WithTags("SessionFlow")
        .WithSummary("Advance the turn index to the next participant (cyclic) and emit a turn_advanced diary event.")
        .Produces(200)
        .Produces(401)
        .Produces(403)
        .Produces(404)
        .Produces(409);

        // Upsert score with diary
        app.MapPost("/sessions/{sessionId:guid}/scores-with-diary", async (
            Guid sessionId,
            ScoreUpsertRequestBody body,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            if (body is null)
            {
                return Results.BadRequest(new { error = "Request body is required." });
            }

            var result = await mediator.Send(
                new UpsertScoreWithDiaryCommand(
                    SessionId: sessionId,
                    ParticipantId: body.ParticipantId,
                    RequesterId: userId,
                    NewValue: body.NewValue,
                    RoundNumber: body.RoundNumber,
                    Category: body.Category,
                    Reason: body.Reason),
                ct).ConfigureAwait(false);
            return Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("SessionFlow_UpsertScoreWithDiary")
        .WithTags("SessionFlow")
        .WithSummary("Upsert a participant score and emit a score_updated diary event.")
        .Produces(200)
        .Produces(400)
        .Produces(401)
        .Produces(403)
        .Produces(404);

        // Session diary (read) — C2 fix: passes RequesterId for ownership check
        app.MapGet("/sessions/{sessionId:guid}/diary", async (
            Guid sessionId,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct,
            string? eventTypes = null,
            DateTime? since = null,
            int? limit = null) =>
        {
            var userId = httpContext.User.GetUserId();
            var types = string.IsNullOrWhiteSpace(eventTypes)
                ? null
                : eventTypes
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToArray();

            var result = await mediator
                .Send(new GetSessionDiaryQuery(sessionId, userId, types, since, limit ?? 100), ct)
                .ConfigureAwait(false);
            return Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("SessionFlow_GetSessionDiary")
        .WithTags("SessionFlow")
        .WithSummary("Read the append-only diary for a single session (chronological).")
        .Produces(200)
        .Produces(401);

        // NOTE (#2633 C2): the GameNight diary GET used to be registered HERE too
        // ("/game-nights/{gameNightId}/diary") — colliding with GameNightEndpoints' canonical
        // "GetGameNightDiary" on the same v1 group → AmbiguousMatchException (HTTP 500) on every
        // diary GET. Retired: the canonical, participant-guarded endpoint is
        // GameNightEndpoints.HandleGetGameNightDiary (GameManagement, returns GameNightDiaryDto with
        // server-side Descriptions). The SessionTracking GetGameNightDiaryQuery (5-arg, raw
        // SessionEventDto[]) remains for unit-test coverage but is no longer routed.

        // Current session probe (orphan recovery — NFR-9)
        app.MapGet("/sessions/current", async (
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            var result = await mediator
                .Send(new GetCurrentSessionQuery(userId), ct)
                .ConfigureAwait(false);
            return result is null ? Results.NoContent() : Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("SessionFlow_GetCurrentSession")
        .WithTags("SessionFlow")
        .WithSummary("Return the caller's latest Active or Paused session (orphan recovery after reload/crash).")
        .Produces(200)
        .Produces(204)
        .Produces(401);

        // SSE diary stream (Issue #376)
        app.MapGet("/sessions/{sessionId:guid}/diary/stream", async (
            Guid sessionId,
            HttpContext httpContext,
            IDiaryStreamService diaryStream,
            MeepleAiDbContext db,
            CancellationToken ct) =>
        {
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            // #5369: il proprietario può mancare (account cancellato): la sessione c'è, e il suo diario non è di nessuno.
            var session = await db.SessionTrackingSessions
                .AsNoTracking()
                .Where(s => s.Id == sessionId)
                .Select(s => new { s.UserId })
                .FirstOrDefaultAsync(ct)
                .ConfigureAwait(false);

            if (session is null) return Results.NotFound();
            if (session.UserId != userId) return Results.Forbid();

            httpContext.Response.ContentType = "text/event-stream";
            httpContext.Response.Headers.CacheControl = "no-cache";
            httpContext.Response.Headers.Connection = "keep-alive";

            var reader = diaryStream.Subscribe(sessionId);

            try
            {
                var jsonOpts = new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                };
                await foreach (var entry in reader.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    var json = JsonSerializer.Serialize(entry, jsonOpts);
                    await httpContext.Response.WriteAsync($"id:{entry.Id}\ndata:{json}\n\n", ct).ConfigureAwait(false);
                    await httpContext.Response.Body.FlushAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Client disconnected — expected
            }
            finally
            {
                diaryStream.Unsubscribe(sessionId);
            }

            return Results.Empty;
        })
        .RequireAuthenticatedUser()
        .WithName("SessionFlow_DiaryStream")
        .WithTags("SessionFlow")
        .WithSummary("SSE stream of diary events for a session (real-time push).")
        .Produces(200, contentType: "text/event-stream")
        .Produces(401)
        .Produces(403)
        .Produces(404);

        // Complete game night (cascade finalize all sessions)
        app.MapPost("/game-nights/{gameNightId:guid}/complete", async (
            Guid gameNightId,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var userId = httpContext.User.GetUserId();
            if (userId == Guid.Empty)
            {
                return Results.Unauthorized();
            }

            var result = await mediator
                .Send(new CompleteGameNightCommand(gameNightId, userId), ct)
                .ConfigureAwait(false);
            return Results.Ok(result);
        })
        .RequireAuthenticatedUser()
        .WithName("SessionFlow_CompleteGameNight")
        .WithTags("SessionFlow")
        .WithSummary("Complete an ad-hoc game night: cascade-finalize all sessions and emit diary events.")
        .Produces(200)
        .Produces(401)
        .Produces(403)
        .Produces(404)
        .Produces(409);
    }

    /// <summary>
    /// HTTP body for <c>PUT /sessions/{sessionId}/turn-order</c>.
    /// </summary>
    public sealed record SetTurnOrderRequestBody(string Method, IReadOnlyList<Guid>? Order);

    /// <summary>
    /// HTTP body for <c>POST /sessions/{sessionId}/scores-with-diary</c>.
    /// </summary>
    public sealed record ScoreUpsertRequestBody(
        Guid ParticipantId,
        decimal NewValue,
        int? RoundNumber,
        string? Category,
        string? Reason);
}
