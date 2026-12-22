using Api.BoundedContexts.Authentication.Application.Commands.EmailChange;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Api.Routing;

/// <summary>
/// #5449: the two links of an email change. Anonymous, like the registration verification: whoever follows them may
/// not be signed in on that device, and the token is the proof. The change itself starts from
/// <c>PUT /users/profile</c>.
/// </summary>
internal static class EmailChangeEndpoints
{
    public static RouteGroupBuilder MapEmailChangeEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/auth/email/change/confirm", async (
            [FromBody] EmailChangeLinkPayload payload,
            IMediator mediator,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(payload.Token))
            {
                return InvalidLink();
            }

            await mediator.Send(new ConfirmEmailChangeCommand(payload.Token), ct).ConfigureAwait(false);
            return Results.Json(new { ok = true, message = "Email changed" });
        })
        .WithName("ConfirmEmailChange")
        .WithTags("Authentication", "Email Verification")
        .WithSummary("Confirm an email change from the link sent to the new address")
        .WithDescription("Moves the account to the new address, verified. 400 `email_change_link_invalid` for a link that does not exist, was voided by a later change or a cancellation, expired (24 hours), or whose change the owner of the old address reverted; 409 `email_taken` when another account took the address meanwhile; 409 `concurrent_edit` when the cancellation of the same request was written at the same instant. A link already followed answers 200 again.")
        .Produces(200)
        .Produces(400)
        .Produces(409);

        group.MapPost("/auth/email/change/cancel", async (
            [FromBody] EmailChangeLinkPayload payload,
            IMediator mediator,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(payload.Token))
            {
                return InvalidLink();
            }

            var result = await mediator.Send(new CancelEmailChangeCommand(payload.Token), ct).ConfigureAwait(false);
            return Results.Json(new
            {
                ok = true,
                message = result.Reverted
                    ? "Email change reverted: the account is back on this address, every session is closed"
                    : "Email change cancelled",
                reverted = result.Reverted,
            });
        })
        .WithName("CancelEmailChange")
        .WithTags("Authentication", "Email Verification")
        .WithSummary("Cancel or revert an email change from the link of the notice sent to the previous address")
        .WithDescription("While the account is on the address the notice went to, stops every change still waiting from it (`reverted: false`). Within 7 days of a confirmed change from that address, brings the account back with the verification it had there, revokes every session and voids every open password reset link (`reverted: true`). 400 `email_change_link_invalid` for an unknown link; 409 `email_change_account_moved` when the account changed address again since; 409 `email_change_revert_expired` after the 7 days; 409 `email_change_old_address_taken` when another account took the previous address; 409 `concurrent_edit` when the confirmation of the same request was written at the same instant.")
        .Produces(200)
        .Produces(400)
        .Produces(409);

        return group;
    }

    private static IResult InvalidLink() => Results.Json(
        new { error = EmailChangeErrorCodes.LinkInvalid, message = "The email change link is not valid" },
        statusCode: StatusCodes.Status400BadRequest);
}

/// <summary>#5449: the token of either link of an email change.</summary>
internal record EmailChangeLinkPayload
{
    public string Token { get; init; } = string.Empty;
}
