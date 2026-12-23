using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Application.Queries;
using Api.Extensions;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Api.Routing;

/// <summary>
/// Vision snapshot endpoints for board photo capture. #5467 retired the AI extraction of the game state: nothing
/// writes it any more, and the game-state route returns what an older version stored.
/// <para>
/// #5485: the session is a SessionTracking <c>Session</c>, despite the <c>/live-sessions/</c> prefix, and only its owner
/// or a registered participant may use these routes: the handlers call <c>ISessionAccessGuard</c> with the caller taken
/// from the principal. Before, the only filter was <c>RequireAuthenticatedUser</c>.
/// </para>
/// </summary>
internal static class VisionSnapshotEndpoints
{
    public static RouteGroupBuilder MapVisionSnapshotEndpoints(this RouteGroupBuilder group)
    {
        var snapshotGroup = group.MapGroup("/live-sessions/{sessionId:guid}/vision-snapshots")
            .WithTags("SessionTracking", "Vision");

        // POST / — create snapshot (multipart form)
        snapshotGroup.MapPost("", HandleCreateSnapshot)
            .RequireAuthenticatedUser()
            .DisableAntiforgery()
            .Produces<CreateVisionSnapshotResult>(201)
            .Produces(400)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .Produces(409)
            .WithSummary("Upload board photo(s) to create a vision snapshot")
            .WithDescription(
                "Creates a vision snapshot with uploaded images. " +
                "Accepts multipart/form-data with files and optional caption/turnNumber fields. " +
                "Only the session owner or a registered participant.");

        // GET / — list snapshots
        snapshotGroup.MapGet("", HandleGetSnapshots)
            .RequireAuthenticatedUser()
            .Produces<List<VisionSnapshotDto>>()
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .WithSummary("List all vision snapshots for a session")
            .WithDescription(
                "Returns snapshots with presigned image download URLs. Only the session owner or a registered participant.");

        // GET /game-state — latest game state
        snapshotGroup.MapGet("/game-state", HandleGetLatestGameState)
            .RequireAuthenticatedUser()
            .Produces<GameStateResult>()
            .Produces(204)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .WithSummary("Get the latest extracted game state")
            .WithDescription(
                "Returns the most recent vision snapshot and its extracted game state, if any. " +
                "Returns 204 if the session has no snapshot. Only the session owner or a registered participant.");

        return group;
    }

    private static async Task<IResult> HandleCreateSnapshot(
        Guid sessionId,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct,
        [FromForm] string? caption = null,
        [FromForm] int turnNumber = 0)
    {
        var userId = context.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        // Read uploaded files from multipart form
        var form = await context.Request.ReadFormAsync(ct).ConfigureAwait(false);
        var images = new List<VisionSnapshotImageUpload>();

        foreach (var file in form.Files)
        {
            if (file.Length == 0) continue;

            using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct).ConfigureAwait(false);

            images.Add(new VisionSnapshotImageUpload(
                ms.ToArray(),
                file.ContentType,
                file.FileName));
        }

        var command = new CreateVisionSnapshotCommand(
            sessionId,
            userId,
            turnNumber,
            caption,
            images);

        var result = await mediator.Send(command, ct).ConfigureAwait(false);
        return Results.Created(
            $"/api/v1/live-sessions/{sessionId}/vision-snapshots",
            result);
    }

    private static async Task<IResult> HandleGetSnapshots(
        Guid sessionId,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var userId = context.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var result = await mediator.Send(new GetVisionSnapshotsQuery(sessionId, userId), ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetLatestGameState(
        Guid sessionId,
        HttpContext context,
        IMediator mediator,
        CancellationToken ct)
    {
        var userId = context.User.GetUserId();
        if (userId == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        var result = await mediator.Send(new GetLatestGameStateQuery(sessionId, userId), ct).ConfigureAwait(false);
        return result is null ? Results.NoContent() : Results.Ok(result);
    }
}
