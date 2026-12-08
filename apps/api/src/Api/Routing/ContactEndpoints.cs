using Api.BoundedContexts.Administration.Application.Commands.Contact;
using Api.BoundedContexts.Administration.Application.Queries.Contact;
using Api.Extensions;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Api.Routing;

/// <summary>
/// Contact form endpoints.
/// Public: the form submission, anonymous and rate limited.
/// Admin: the read-only list of the messages received (#5266).
/// </summary>
internal static class ContactEndpoints
{
    public static RouteGroupBuilder MapContactEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/contact", async (SendContactMessageCommand cmd, IMediator mediator, CancellationToken ct) =>
        {
            var messageId = await mediator.Send(cmd, ct).ConfigureAwait(false);
            return Results.Ok(messageId);
        })
        .WithName("SendContactMessage")
        .WithSummary("Submit a contact form message")
        .WithTags("Contact")
        .AllowAnonymous()
        .RequireRateLimiting("ContactForm");

        group.MapGet("/admin/contact-messages", async (
            HttpContext context,
            IMediator mediator,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20,
            CancellationToken ct = default) =>
        {
            var (authorized, _, error) = context.RequireAdminSession();
            if (!authorized) return error!;

            var result = await mediator.Send(new GetContactMessagesQuery(page, pageSize), ct).ConfigureAwait(false);
            return Results.Ok(result);
        })
        .WithName("GetContactMessages")
        .WithSummary("List the contact form messages (admin, read-only)")
        .WithTags("Contact")
        .RequireAdminSession();

        return group;
    }
}
