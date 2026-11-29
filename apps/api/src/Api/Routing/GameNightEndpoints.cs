using Api.BoundedContexts.GameManagement.Application.Commands.GameNights;
using Api.BoundedContexts.GameManagement.Application.DTOs.GameNights;
using Api.BoundedContexts.GameManagement.Application.Queries.GameNights;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Extensions;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Api.Routing;

/// <summary>
/// Game night event endpoints for creating, managing, and RSVPing to game nights.
/// Issue #46: GameNight API endpoints.
/// </summary>
internal static class GameNightEndpoints
{
    public static RouteGroupBuilder MapGameNightEndpoints(this RouteGroupBuilder group)
    {
        var gameNights = group.MapGroup("/game-nights")
            .WithTags("GameNights");

        // Commands
        gameNights.MapPost("/", HandleCreateGameNight)
            .RequireAuthenticatedUser()
            .Produces<Guid>(201)
            .Produces(400)
            .Produces(401)
            .Produces(409)
            .WithName("CreateGameNight")
            .WithSummary("Create a new game night event")
            .WithDescription(
                "Creates a new game night event in Draft status. The optional `id` is chosen by the caller: "
                + "sending the same creation again with the same `id` returns the game night already made "
                + "(its pending invitations are sent again) instead of creating another; the `id` of a game "
                + "night that belongs to another organizer answers 409.");

        gameNights.MapGet("/", HandleGetUpcomingGameNights)
            .RequireAuthenticatedUser()
            .Produces<IReadOnlyList<GameNightDto>>(200)
            .Produces(401)
            .WithName("GetUpcomingGameNights")
            .WithSummary("Get upcoming game nights")
            .WithDescription("Retrieves the caller's upcoming published game nights (as organizer or invitee) ordered by scheduled date.");

        gameNights.MapGet("/mine", HandleGetMyGameNights)
            .RequireAuthenticatedUser()
            .Produces<IReadOnlyList<GameNightDto>>(200)
            .Produces(401)
            .WithName("GetMyGameNights")
            .WithSummary("Get my game nights")
            .WithDescription("Retrieves game nights where the user is organizer or invited.");

        // F20 #1974 (audit 2026-06-07): dashboard "Recenti" slot — recently
        // completed game nights for the Asse C P2 dashboard surface.
        gameNights.MapGet("/completed", HandleGetCompletedGameNights)
            .RequireAuthenticatedUser()
            .Produces<IReadOnlyList<GameNightDto>>(200)
            .Produces(401)
            .WithName("GetCompletedGameNights")
            .WithSummary("Get recently completed game nights")
            .WithDescription("Retrieves the caller's recently completed (or scheduled-in-the-past published) game nights, as organizer or invitee, ordered DESC by ScheduledAt. Limit defaults to 5.");

        // Issue #950 (W1-PR2): regulars feed for Step 3 wizard suggestion list.
        gameNights.MapGet("/regulars", HandleGetRegulars)
            .RequireAuthenticatedUser()
            .Produces<IReadOnlyList<RegularDto>>(200)
            .Produces(401)
            .WithName("GetRegulars")
            .WithSummary("Get my regular co-participants")
            .WithDescription("Returns registered users invited to past game nights organized by the current user (12-month window), ranked by event count. Spec §7b.2.");

        // Issue #950 (W1-PR2): conflict-check feed for Step 1 wizard date warning.
        gameNights.MapGet("/check-conflict", HandleCheckConflict)
            .RequireAuthenticatedUser()
            .Produces<ConflictCheckDto>(200)
            .Produces(400)
            .Produces(401)
            .WithName("CheckGameNightConflict")
            .WithSummary("Check for game night scheduling conflicts")
            .WithDescription("Returns conflicts within ±2 hours of the proposed start time for the current user's calendar (as organizer or invitee). Spec §7b.3.");

        gameNights.MapGet("/{id:guid}", HandleGetGameNightById)
            .RequireAuthenticatedUser()
            .Produces<GameNightDto>(200)
            .Produces(403)
            .Produces(404)
            .Produces(401)
            .WithName("GetGameNightById")
            .WithSummary("Get a game night by ID")
            .WithDescription("Retrieves full details of a game night event.");

        // #2633 Slice A: night-live read model (header + session progression) for useGameNightLive.
        gameNights.MapGet("/{id:guid}/live", HandleGetGameNightLive)
            .RequireAuthenticatedUser()
            .Produces<GameNightLiveDto>(200)
            .Produces(403)
            .Produces(404)
            .Produces(401)
            .WithName("GetGameNightLive")
            .WithSummary("Get the night-live read model")
            .WithDescription("Returns the game night header + its session progression (status/winner/timing per game) for the live view.");

        gameNights.MapPut("/{id:guid}", HandleUpdateGameNight)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(400)
            .Produces(404)
            .Produces(401)
            .WithName("UpdateGameNight")
            .WithSummary("Update a game night")
            .WithDescription("Updates a game night event. Only the organizer can update.");

        gameNights.MapPost("/{id:guid}/publish", HandlePublishGameNight)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(404)
            .Produces(409)
            .Produces(401)
            .WithName("PublishGameNight")
            .WithSummary("Publish a game night")
            .WithDescription("Publishes a draft game night, making it visible and sending invitations.");

        gameNights.MapPost("/{id:guid}/cancel", HandleCancelGameNight)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(404)
            .Produces(409)
            .Produces(401)
            .WithName("CancelGameNight")
            .WithSummary("Cancel a game night")
            .WithDescription("Cancels a game night event. Only the organizer can cancel.");

        gameNights.MapPost("/{id:guid}/invite", HandleInviteToGameNight)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(404)
            .Produces(409)
            .Produces(401)
            .WithName("InviteToGameNight")
            .WithSummary("Invite users to a game night")
            .WithDescription("Invites additional users to a published game night.");

        gameNights.MapGet("/{id:guid}/rsvps", HandleGetGameNightRsvps)
            .RequireAuthenticatedUser()
            .Produces<IReadOnlyList<GameNightRsvpDto>>(200)
            .Produces(403)
            .Produces(404)
            .Produces(401)
            .WithName("GetGameNightRsvps")
            .WithSummary("Get game night RSVPs")
            .WithDescription("Retrieves all RSVPs for a game night.");

        gameNights.MapGet("/{id:guid}/guest-invitations", HandleGetGameNightGuestInvitations)
            .RequireAuthenticatedUser()
            .Produces<IReadOnlyList<GameNightGuestInvitationDto>>(200)
            .Produces(403)
            .Produces(404)
            .Produces(401)
            .WithName("GetGameNightGuestInvitations")
            .WithSummary("Get the guests invited by email")
            .WithDescription("Lists the guests invited to a game night by email, with their state. Organizer only (#4706).");

        gameNights.MapDelete("/{id:guid}/guest-invitations/{invitationId:guid}", HandleCancelGuestInvitation)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(403)
            .Produces(404)
            .Produces(409)
            .Produces(401)
            .WithName("CancelGameNightGuestInvitation")
            .WithSummary("Withdraw an invitation sent by email")
            .WithDescription("Organizer only. A pending or accepted invitation is cancelled: its link answers 410 and an accepted guest loses the seat. Declined and expired invitations stay as history (409). Repeating the request is not an error (#4721).");

        gameNights.MapPost("/{id:guid}/guest-invitations/{invitationId:guid}/resend", HandleResendGuestInvitation)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(403)
            .Produces(404)
            .Produces(409)
            .Produces(429)
            .Produces(401)
            .WithName("ResendGameNightGuestInvitation")
            .WithSummary("Send an invitation by email again")
            .WithDescription("Organizer only. A pending invitation of a published night that has not begun is emailed again with the same link; an expired one gets its expiry renewed. At most once an hour per invitation (429). Answered or withdrawn invitations, and nights no longer open, are refused (409) (#4706).");

        gameNights.MapPost("/{id:guid}/rsvp", HandleRespondToGameNight)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(400)
            .Produces(404)
            .Produces(401)
            .WithName("RespondToGameNight")
            .WithSummary("Respond to a game night invitation")
            .WithDescription("Submits an RSVP response (Accepted, Declined, Maybe) to a game night invitation.");

        // ── Public Token-Based RSVP Endpoints (Issue #607) ──────────────────

        gameNights.MapGet("/invitations/{token}", HandleGetGameNightInvitationByToken)
            .AllowAnonymous()
            .RequireRateLimiting("GameNightTokenRead")
            .Produces<PublicGameNightInvitationDto>(200)
            .Produces(404)
            .Produces(429)
            .WithName("GetGameNightInvitationByToken")
            .WithSummary("Get a game night invitation by token")
            .WithDescription("Public endpoint to retrieve a game night invitation by its opaque token. A link that is no longer alive (withdrawn, expired, or the night was cancelled) answers 200 with only its state, the host name and, for a cancelled night, nightCancelled=true: title, time, place, game and counts are empty (#4745, #4856). The respond endpoint answers 410 for those. Rate-limited at 60 req/min per IP (issue #1169).");

        gameNights.MapPost("/invitations/{token}/respond", HandleRespondToGameNightInvitationByToken)
            .AllowAnonymous()
            .RequireRateLimiting("GameNightTokenRespond")
            .Produces<PublicGameNightInvitationDto>(200)
            .Produces(400)
            .Produces(404)
            .Produces(409)
            .Produces(410)
            .Produces(429)
            .WithName("RespondToGameNightInvitationByToken")
            .WithSummary("Respond to a game night invitation by token")
            .WithDescription("Public endpoint to submit an Accepted or Declined response, optionally with a guest display name (issue #1169). Optional auth: authenticated callers have their UserId attached. Idempotent on same-state; conflicts on switching across statuses; 410 when the invitation is withdrawn or expired, or the night was cancelled (#4856). Rate-limited at 10 req/min per IP.");

        gameNights.MapPost("/guest-unsubscribe/{unsubscribeKey}", HandleOptOutGameNightGuestEmail)
            .AllowAnonymous()
            .RequireRateLimiting("GameNightGuestUnsubscribe")
            .Produces(204)
            .Produces(404)
            .Produces(429)
            .WithName("OptOutGameNightGuestEmail")
            .WithSummary("Stop receiving game night emails at the address behind an invitation")
            .WithDescription("Public endpoint (#4846). The unsubscribe key of an invitation, written in the emails that go to its address, is the credential: the address it names goes on the opt-out list and gets no more game night emails. It is not the RSVP token (which is in the same emails and never goes back to the organizer, #4874). Works whatever the state of the invitation (answered, cancelled, expired). Idempotent. Rate-limited at 10 req/min per IP, in a bucket of its own so a guest behind a shared address does not compete with RSVPs.");

        gameNights.MapPost("/{gameNightId:guid}/invitations", HandleCreateGameNightInvitationByEmail)
            .RequireAuthenticatedUser()
            .Produces<GameNightInvitationDto>(201)
            .Produces(400)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .Produces(409)
            .Produces(422)
            .WithName("CreateGameNightInvitationByEmail")
            .WithSummary("Create a token-addressable invitation by email")
            .WithDescription("Organizer-only endpoint to issue an opaque-token invitation to a non-platform email. The response carries the invitation id and state, not the RSVP token: the token is the anonymous credential of the respond endpoint and goes only to the guest, in the email (#4874). Returns 409 if a pending invitation for the same email already exists.");

        // ── Game Night Experience v2 Endpoints ──────────────────────────────

        gameNights.MapPost("/{id:guid}/sessions", HandleStartGameNightSession)
            .RequireAuthenticatedUser()
            .Produces<StartGameNightSessionResult>(201)
            .Produces(400)
            .Produces(403)
            .Produces(404)
            .Produces(409)
            .Produces(401)
            .WithName("StartGameNightSession")
            .WithSummary("Start next game in the night")
            .WithDescription("Creates and starts a new game session within the game night. Only the organizer can start sessions.");

        // #2632 (SI-1b): attach a libro-game campaign to a Published game night as a live sitting.
        gameNights.MapPost("/{id:guid}/gamebook-sessions", HandleAttachGamebookCampaign)
            .RequireAuthenticatedUser()
            .Produces<AttachGamebookCampaignToGameNightResult>(201)
            .Produces(400)
            .Produces(403)
            .Produces(404)
            .Produces(409)
            .Produces(401)
            .WithName("AttachGamebookCampaignToGameNight")
            .WithSummary("Play a libro-game campaign in the night")
            .WithDescription("Creates a Session linked to the libro-game campaign and starts it within the game night (#15 promotion + #10 max-1-live apply). Only the organizer can attach; shared-game campaigns only.");

        gameNights.MapPost("/{id:guid}/sessions/complete", HandleCompleteGameNightSession)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(403)
            .Produces(404)
            .Produces(409)
            .Produces(401)
            .WithName("CompleteGameNightSession")
            .WithSummary("Complete current game in the night")
            .WithDescription("Completes the currently in-progress game session, optionally recording a winner.");

        gameNights.MapPost("/{id:guid}/finalize", HandleFinalizeGameNight)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(403)
            .Produces(404)
            .Produces(409)
            .Produces(401)
            .WithName("FinalizeGameNight")
            .WithSummary("Finalize the game night")
            .WithDescription("Ends the entire game night, transitioning to Completed status. All sessions must be finished.");

        gameNights.MapGet("/{id:guid}/diary", HandleGetGameNightDiary)
            .RequireAuthenticatedUser()
            .Produces<GameNightDiaryDto>(200)
            .Produces(403)
            .Produces(404)
            .Produces(401)
            .WithName("GetGameNightDiary")
            .WithSummary("Get game night diary timeline")
            .WithDescription("Retrieves the cross-game diary timeline with all session events for the game night. Participant-scoped (organizer or RSVP'd player).");

        // ── Candidate voting (approval model) — Issue #2700 ─────────────────

        gameNights.MapPost("/{id:guid}/votes", HandleCastGameNightVote)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(400)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .Produces(409)
            .WithName("CastGameNightVote")
            .WithSummary("Approve a candidate game")
            .WithDescription("Casts an approval vote for a candidate game. Confirmed participants only; voting closes 1h before the event. Idempotent for a repeated approval.");

        gameNights.MapDelete("/{id:guid}/votes/{candidateGameId:guid}", HandleRetractGameNightVote)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(401)
            .Produces(404)
            .Produces(409)
            .WithName("RetractGameNightVote")
            .WithSummary("Retract a candidate approval")
            .WithDescription("Retracts a previously-cast approval vote. Idempotent when absent; voting must still be open.");

        gameNights.MapPost("/{id:guid}/votes/resolve-tie", HandleResolveGameNightVotingTie)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(400)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .Produces(409)
            .WithName("ResolveGameNightVotingTie")
            .WithSummary("Resolve a voting tie")
            .WithDescription("Organiser chooses the winner among the tied leaders after voting closes.");

        gameNights.MapGet("/{id:guid}/votes/tally", HandleGetGameNightVoteTally)
            .RequireAuthenticatedUser()
            .Produces<GameNightVoteTallyDto>(200)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .WithName("GetGameNightVoteTally")
            .WithSummary("Get the candidate-vote tally")
            .WithDescription("Returns per-candidate approval counts, leader(s), tie flag, resolved winner, and the caller's own approvals. Participant-scoped (organizer or RSVP'd player).");

        // ── Summary + share-token + archive — Issue #2702 ───────────────────

        gameNights.MapGet("/{id:guid}/summary", HandleGetGameNightSummary)
            .RequireAuthenticatedUser()
            .Produces<GameNightSummaryDto>(200)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .WithName("GetGameNightSummary")
            .WithSummary("Get the game night summary")
            .WithDescription("Returns the post-finalize summary (MVP + KPIs + per-game recap). Participant-scoped (organizer or RSVP'd player). The share token is only included for the organizer.");

        gameNights.MapPost("/{id:guid}/share-token", HandleGenerateGameNightShareToken)
            .RequireAuthenticatedUser()
            .Produces<GameNightShareLinkDto>(201)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .WithName("GenerateGameNightShareToken")
            .WithSummary("Share the game night summary")
            .WithDescription("Organizer-only. Generates (or rotates) a public share token for the summary; returns the token.");

        gameNights.MapDelete("/{id:guid}/share-token", HandleRevokeGameNightShareToken)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .WithName("RevokeGameNightShareToken")
            .WithSummary("Stop sharing the game night summary")
            .WithDescription("Organizer-only. Revokes the public share token.");

        gameNights.MapPost("/{id:guid}/archive", HandleSetGameNightArchived)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .Produces(409)
            .WithName("SetGameNightArchived")
            .WithSummary("Archive or restore a game night")
            .WithDescription("Organizer-only. Archives a completed night (409 if not completed) or restores an archived one.");

        gameNights.MapGet("/shared/{token}/summary", HandleGetSharedGameNightSummary)
            .AllowAnonymous()
            .RequireRateLimiting("GameNightTokenRead")
            .Produces<GameNightSummaryDto>(200)
            .Produces(404)
            .Produces(429)
            .WithName("GetSharedGameNightSummary")
            .WithSummary("Get a shared game night summary by token")
            .WithDescription("Public endpoint to read a shared summary by its opaque token. Returns 404 when the token is unknown or sharing was revoked. Rate-limited per IP.");

        // ── Recap photo gallery — Issue #2724 ────────────────────────────────

        gameNights.MapPost("/{id:guid}/photos", HandleUploadGameNightPhoto)
            .RequireAuthenticatedUser()
            .DisableAntiforgery()
            .Produces<GameNightPhotoUploadResult>(201)
            .Produces(400)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .WithName("UploadGameNightPhoto")
            .WithSummary("Upload a photo to the game night recap gallery")
            .WithDescription("Multipart upload (field 'file', optional 'caption', optional 'extractScoreFromPhoto'). Participant-scoped (organizer or RSVP'd player). Idempotent on identical bytes.");

        gameNights.MapGet("/{id:guid}/photos", HandleGetGameNightPhotos)
            .RequireAuthenticatedUser()
            .Produces<IReadOnlyList<GameNightPhotoDto>>(200)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .WithName("GetGameNightPhotos")
            .WithSummary("List the game night recap photos")
            .WithDescription("Participant-scoped (organizer or RSVP'd player). URLs are presigned.");

        gameNights.MapDelete("/{id:guid}/photos/{photoId:guid}", HandleDeleteGameNightPhoto)
            .RequireAuthenticatedUser()
            .Produces(204)
            .Produces(401)
            .Produces(403)
            .Produces(404)
            .WithName("DeleteGameNightPhoto")
            .WithSummary("Delete a game night recap photo")
            .WithDescription("Uploader- or organizer-only.");

        gameNights.MapGet("/shared/{token}/photos", HandleGetSharedGameNightPhotos)
            .AllowAnonymous()
            .RequireRateLimiting("GameNightTokenRead")
            .Produces<IReadOnlyList<GameNightPhotoDto>>(200)
            .Produces(404)
            .Produces(429)
            .WithName("GetSharedGameNightPhotos")
            .WithSummary("Get shared game night photos by token")
            .WithDescription("Public endpoint to read a shared night's recap photos by its opaque token. Returns 404 when the token is unknown or sharing was revoked. Rate-limited per IP.");

        return group;
    }

    #region Command Handlers

    private static async Task<IResult> HandleCreateGameNight(
        [FromBody] CreateGameNightRequest request,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();

        var command = new CreateGameNightCommand(
            UserId: userId,
            Title: request.Title,
            ScheduledAt: request.ScheduledAt,
            Description: request.Description,
            Location: request.Location,
            MaxPlayers: request.MaxPlayers,
            GameIds: request.GameIds,
            InvitedUserIds: request.InvitedUserIds,
            InvitedEmails: request.InvitedEmails,
            Id: request.Id,
            TimeZoneId: request.TimeZoneId);

        var id = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.Created($"/api/v1/game-nights/{id}", id);
    }

    private static async Task<IResult> HandleUpdateGameNight(
        Guid id,
        [FromBody] UpdateGameNightRequest request,
        [FromServices] IMediator mediator,
        [FromServices] IValidator<UpdateGameNightCommand> validator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();

        var command = new UpdateGameNightCommand(
            GameNightId: id,
            UserId: userId,
            Title: request.Title,
            ScheduledAt: request.ScheduledAt,
            Description: request.Description,
            Location: request.Location,
            MaxPlayers: request.MaxPlayers,
            GameIds: request.GameIds,
            TimeZoneId: request.TimeZoneId);

        // 🔴 Validazione a mano, come già fa `HandleRespondToInvitationByToken` poche righe sopra
        // e per la stessa ragione: `UpdateGameNightCommand` è un `ICommand`, cioè un `IRequest`
        // **non generico**, e `ValidationBehavior<TRequest,TResponse>` è vincolato
        // `where TRequest : IRequest<TResponse>` — su un command void il vincolo non si chiude e il
        // behavior non gira. `UpdateGameNightCommandValidator` **esiste** ed era completamente
        // inerte: misurato, un PUT con `title: "ab"` (il validator pretende almeno 3 caratteri)
        // rispondeva 204, e uno con `scheduledAt` nel passato pure.
        //
        // Si lancia la stessa `ValidationException` di FluentValidation che il behavior lancerebbe,
        // così `ApiExceptionHandlerMiddleware` la mappa al **422** con lo stesso corpo del POST:
        // i due verbi devono rispondere allo stesso modo allo stesso input sbagliato.
        //
        // Vale per ogni command void del progetto, non solo per questo: la classe è registrata in
        // #4063 insieme all'altro difetto emerso da #4055.
        var validazione = await validator.ValidateAsync(command, cancellationToken).ConfigureAwait(false);
        if (!validazione.IsValid)
        {
            throw new ValidationException(validazione.Errors);
        }

        await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandlePublishGameNight(
        Guid id,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var command = new PublishGameNightCommand(id, userId);
        await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleCancelGameNight(
        Guid id,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var command = new CancelGameNightCommand(id, userId);
        await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleInviteToGameNight(
        Guid id,
        [FromBody] InviteToGameNightRequest request,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var command = new InviteToGameNightCommand(id, userId, request.UserIds);
        await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleRespondToGameNight(
        Guid id,
        [FromBody] RespondToGameNightRequest request,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();

        if (!Enum.TryParse<RsvpStatus>(request.Response, true, out var rsvpStatus) || rsvpStatus == RsvpStatus.Pending)
            return Results.BadRequest(new { error = "Invalid RSVP response. Must be Accepted, Declined, or Maybe." });

        var command = new RespondToGameNightCommand(id, userId, rsvpStatus);
        await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    // ── Candidate voting (approval model) — Issue #2700 ─────────────────────

    private static async Task<IResult> HandleCastGameNightVote(
        Guid id,
        [FromBody] CastVoteRequest request,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var command = new CastGameNightVoteCommand(id, userId, request.CandidateGameId);
        await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleRetractGameNightVote(
        Guid id,
        Guid candidateGameId,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var command = new RetractGameNightVoteCommand(id, userId, candidateGameId);
        await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleResolveGameNightVotingTie(
        Guid id,
        [FromBody] ResolveVotingTieRequest request,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var command = new ResolveGameNightVotingTieCommand(id, userId, request.WinningCandidateGameId);
        await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleGetGameNightVoteTally(
        Guid id,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var result = await mediator
            .Send(new GetGameNightVoteTallyQuery(id, userId), cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }

    // ── Summary + share-token + archive — Issue #2702 ───────────────────────

    private static async Task<IResult> HandleGetGameNightSummary(
        Guid id,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var result = await mediator
            .Send(new GetGameNightSummaryQuery(id, userId), cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleUploadGameNightPhoto(
        Guid id,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var form = await httpContext.Request.ReadFormAsync(cancellationToken).ConfigureAwait(false);
        var file = form.Files.GetFile("file");
        if (file is null || file.Length == 0)
            return Results.BadRequest(new { error = "File is required" });

        var extractScore = form.TryGetValue("extractScoreFromPhoto", out var raw)
            && bool.TryParse(raw.ToString(), out var b) && b;
        var caption = form.TryGetValue("caption", out var cap) ? cap.ToString() : null;

        using var stream = file.OpenReadStream();
        var command = new UploadGameNightPhotoCommand(
            id, httpContext.User.GetUserId(), stream, file.Length, file.ContentType, extractScore, caption);

        // Exceptions propagate to ApiExceptionHandlerMiddleware (ForbiddenException→403,
        // NotFoundException→404, ValidationException→400).
        var result = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.Created($"/api/v1/game-nights/{id}/photos/{result.PhotoId}", result);
    }

    private static async Task<IResult> HandleGetGameNightPhotos(
        Guid id,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var result = await mediator
            .Send(new GetGameNightPhotosQuery(id, userId), cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleDeleteGameNightPhoto(
        Guid id,
        Guid photoId,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        await mediator
            .Send(new DeleteGameNightPhotoCommand(id, photoId, userId), cancellationToken)
            .ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleGetSharedGameNightPhotos(
        string token,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator
            .Send(new GetGameNightPhotosByShareTokenQuery(token), cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGenerateGameNightShareToken(
        Guid id,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var token = await mediator
            .Send(new GenerateGameNightShareTokenCommand(id, userId), cancellationToken)
            .ConfigureAwait(false);
        return Results.Created($"/api/v1/game-nights/shared/{token}/summary", new GameNightShareLinkDto(token));
    }

    private static async Task<IResult> HandleRevokeGameNightShareToken(
        Guid id,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        await mediator
            .Send(new RevokeGameNightShareTokenCommand(id, userId), cancellationToken)
            .ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleSetGameNightArchived(
        Guid id,
        [FromBody] SetGameNightArchivedRequest request,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        await mediator
            .Send(new SetGameNightArchivedCommand(id, userId, request.Archived), cancellationToken)
            .ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleGetSharedGameNightSummary(
        string token,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator
            .Send(new GetGameNightSummaryByShareTokenQuery(token), cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleCreateGameNightInvitationByEmail(
        Guid gameNightId,
        [FromBody] CreateInvitationByEmailRequest request,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();

        var command = new CreateGameNightInvitationByEmailCommand(
            GameNightId: gameNightId,
            Email: request.Email,
            OrganizerUserId: userId);

        var dto = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.Created($"/api/v1/game-nights/{gameNightId}/invitations/{dto.Id}", dto);
    }

    private static async Task<IResult> HandleRespondToGameNightInvitationByToken(
        string token,
        [FromBody] RespondToInvitationByTokenRequest request,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<GameNightInvitationStatus>(request.Response, ignoreCase: true, out var status)
            || (status != GameNightInvitationStatus.Accepted && status != GameNightInvitationStatus.Declined))
        {
            return Results.BadRequest(new { error = "Invalid response. Must be Accepted or Declined." });
        }

        // Issue #1169: optional guest display name. Trim here so the persisted
        // form matches what the UI will echo back via PublicGameNightInvitationDto.RespondedByName.
        // Length is enforced at the endpoint because RespondToGameNightInvitationByTokenCommand
        // is `ICommand` (no TResponse) and MediatR's pipeline behaviors are
        // registered against IRequest<TResponse> — the FluentValidation
        // ValidationBehavior therefore does NOT run for void commands here.
        // The aggregate's NormalizeRespondedByName is defense-in-depth only.
        var displayName = string.IsNullOrWhiteSpace(request.DisplayName)
            ? null
            : request.DisplayName.Trim();

        if (displayName is not null
            && displayName.Length > Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent
                .GameNightInvitation.MaxRespondedByNameLength)
        {
            return Results.BadRequest(new
            {
                error = $"Display name must be "
                    + $"{Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent.GameNightInvitation.MaxRespondedByNameLength}"
                    + " characters or fewer."
            });
        }

        var rawUserId = httpContext.User.GetUserId();
        var responderUserId = rawUserId == Guid.Empty ? (Guid?)null : rawUserId;

        var command = new RespondToGameNightInvitationByTokenCommand(
            Token: token,
            Response: status,
            ResponderUserId: responderUserId,
            ResponderDisplayName: displayName);

        await mediator.Send(command, cancellationToken).ConfigureAwait(false);

        var updated = await mediator.Send(
            new GetGameNightInvitationByTokenQuery(token), cancellationToken).ConfigureAwait(false);

        return updated is null ? Results.NotFound() : Results.Ok(updated);
    }

    private static async Task<IResult> HandleOptOutGameNightGuestEmail(
        string unsubscribeKey,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.Send(new OptOutGameNightGuestEmailCommand(unsubscribeKey), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleStartGameNightSession(
        Guid id,
        [FromBody] StartGameNightSessionRequest request,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();

        var command = new StartGameNightSessionCommand(
            GameNightId: id,
            GameId: request.GameId,
            GameTitle: request.GameTitle,
            UserId: userId,
            GuestInvitationIds: request.GuestInvitationIds);

        var result = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.Created($"/api/v1/game-nights/{id}/sessions/{result.GameNightSessionId}", result);
    }

    private static async Task<IResult> HandleAttachGamebookCampaign(
        Guid id,
        [FromBody] AttachGamebookCampaignRequest request,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();

        var command = new AttachGamebookCampaignToGameNightCommand(
            GameNightId: id,
            CampaignId: request.CampaignId,
            CallerUserId: userId);

        var result = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.Created($"/api/v1/game-nights/{id}/sessions/{result.GameNightSessionId}", result);
    }

    private static async Task<IResult> HandleCompleteGameNightSession(
        Guid id,
        [FromBody] CompleteGameNightSessionRequest? request,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();

        var command = new CompleteGameNightSessionCommand(
            GameNightId: id,
            WinnerId: request?.WinnerId,
            UserId: userId);

        await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleFinalizeGameNight(
        Guid id,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var command = new FinalizeGameNightCommand(id, userId);
        await mediator.Send(command, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    #endregion

    #region Query Handlers

    private static async Task<IResult> HandleGetGameNightDiary(
        Guid id,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // #2633 C2: participant-scoped — pass the caller so the handler can 403 a non-participant.
        var userId = httpContext.User.GetUserId();
        var result = await mediator.Send(new GetGameNightDiaryQuery(id, userId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetUpcomingGameNights(
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // #4748: the list holds only the viewer's nights (organizer or invitee). #2989 inv#17: the same
        // viewer also lets the DTO carry their RSVP status (pending-RSVP card).
        var userId = httpContext.User.GetUserId();
        var result = await mediator.Send(new GetUpcomingGameNightsQuery(userId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    // F20 #1974 (audit 2026-06-07): dashboard "Recenti" slot.
    private static async Task<IResult> HandleGetCompletedGameNights(
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken,
        [FromQuery] int? limit = null)
    {
        // #4748: only the viewer's nights — the list used to hold every user's completed nights.
        var userId = httpContext.User.GetUserId();
        var query = limit.HasValue ? new GetCompletedGameNightsQuery(userId, limit.Value) : new GetCompletedGameNightsQuery(userId);
        var result = await mediator.Send(query, cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetMyGameNights(
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var result = await mediator.Send(new GetMyGameNightsQuery(userId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    // Issue #950 (W1-PR2): regulars feed for Step 3 wizard suggestion list. Spec §7b.2.
    private static async Task<IResult> HandleGetRegulars(
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken,
        [FromQuery] int? limit = null)
    {
        var userId = httpContext.User.GetUserId();

        // Spec §7b.2: default limit 10, max 30. Clamp server-side to prevent
        // unbounded queries via query-string manipulation.
        var clamped = Math.Clamp(limit ?? 10, 1, 30);

        var result = await mediator.Send(new GetRegularsQuery(userId, clamped), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    // Issue #950 (W1-PR2): conflict-check feed for Step 1 wizard date warning. Spec §7b.3.
    private static async Task<IResult> HandleCheckConflict(
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        [FromQuery] DateTimeOffset? at,
        CancellationToken cancellationToken)
    {
        if (!at.HasValue)
        {
            return Results.BadRequest(new { error = "Query parameter 'at' is required (ISO 8601 datetime offset)." });
        }

        // Spec §7b.3: reject horizons further than 2 years out — defensive bound
        // against accidental Unix-epoch-style overflows from clients.
        if (at.Value > DateTimeOffset.UtcNow.AddYears(2))
        {
            return Results.BadRequest(new { error = "Query parameter 'at' cannot be more than 2 years in the future." });
        }

        var userId = httpContext.User.GetUserId();
        var result = await mediator.Send(new CheckGameNightConflictQuery(userId, at.Value), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetGameNightById(
        Guid id,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var result = await mediator.Send(new GetGameNightByIdQuery(id, userId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetGameNightLive(
        Guid id,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var result = await mediator.Send(new GetGameNightLiveQuery(id, userId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetGameNightRsvps(
        Guid id,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var result = await mediator.Send(new GetGameNightRsvpsQuery(id, userId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleGetGameNightGuestInvitations(
        Guid id,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        var result = await mediator.Send(new GetGameNightGuestInvitationsQuery(id, userId), cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> HandleCancelGuestInvitation(
        Guid id,
        Guid invitationId,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        await mediator.Send(new CancelGameNightInvitationCommand(id, invitationId, userId), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleResendGuestInvitation(
        Guid id,
        Guid invitationId,
        [FromServices] IMediator mediator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var userId = httpContext.User.GetUserId();
        await mediator.Send(new ResendGameNightInvitationCommand(id, invitationId, userId), cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> HandleGetGameNightInvitationByToken(
        string token,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(
            new GetGameNightInvitationByTokenQuery(token), cancellationToken).ConfigureAwait(false);

        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    #endregion

    #region Request Records

    private sealed record CreateGameNightRequest(
        string Title,
        DateTimeOffset ScheduledAt,
        string? Description = null,
        string? Location = null,
        int? MaxPlayers = null,
        List<Guid>? GameIds = null,
        List<Guid>? InvitedUserIds = null,
        List<string>? InvitedEmails = null,
        Guid? Id = null,
        string? TimeZoneId = null);

    private sealed record UpdateGameNightRequest(
        string Title,
        DateTimeOffset ScheduledAt,
        string? Description = null,
        string? Location = null,
        int? MaxPlayers = null,
        List<Guid>? GameIds = null,
        string? TimeZoneId = null);

    private sealed record InviteToGameNightRequest(List<Guid> UserIds);

    private sealed record RespondToGameNightRequest(string Response);

    // Public token-based RSVP request records (Issue #607)
    private sealed record CreateInvitationByEmailRequest(string Email);

    /// <summary>
    /// Public RSVP-by-token request body. <c>DisplayName</c> is optional
    /// (issue #1169): when omitted the response is recorded anonymously;
    /// when present it is trimmed and capped at 120 characters by the
    /// validator before reaching the aggregate.
    /// </summary>
    private sealed record RespondToInvitationByTokenRequest(
        string Response,
        string? DisplayName = null);

    // Game Night Experience v2 request records
    private sealed record CastVoteRequest(Guid CandidateGameId);
    private sealed record ResolveVotingTieRequest(Guid WinningCandidateGameId);
    private sealed record SetGameNightArchivedRequest(bool Archived);
    // #4780 PR 4: GuestInvitationIds — the email invitations accepted without an account the organizer seats as guests.
    private sealed record StartGameNightSessionRequest(Guid GameId, string GameTitle, IReadOnlyList<Guid>? GuestInvitationIds = null);
    private sealed record AttachGamebookCampaignRequest(Guid CampaignId);
    private sealed record CompleteGameNightSessionRequest(Guid? WinnerId);

    #endregion
}
