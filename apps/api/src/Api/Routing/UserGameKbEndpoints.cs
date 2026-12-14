using Api.BoundedContexts.KnowledgeBase.Application.Commands.SubmitKbFeedback;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetUserGameKbStatus;
using Api.Extensions;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Api.Routing;

/// <summary>
/// User-facing endpoints for per-game Knowledge Base operations.
/// KB-06: POST feedback on a KB chat response.
/// </summary>
internal static class UserGameKbEndpoints
{
    public static RouteGroupBuilder MapUserGameKbEndpoints(this RouteGroupBuilder group)
    {
        // KB-03: stato KB per un gioco (utente)
        group.MapGet("/games/{gameId:guid}/knowledge-base", async (
            Guid gameId,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var (authenticated, session, error) = httpContext.TryGetActiveSession();
            if (!authenticated) return error!;

            // #5288: the KB of whoever asks, the PDFs the answers read for them (#5281), like the session gate.
            // #5332: and whether they may rebuild it, by who acts, as the reindex route decides.
            var dto = await mediator.Send(
                    new GetUserGameKbStatusQuery(
                        gameId, session.Principal!.Subject.Id, session.Principal!.EffectiveActor.Role),
                    ct)
                .ConfigureAwait(false);
            return Results.Ok(dto);
        })
        .RequireSession()
        .WithName("GetUserGameKbStatus")
        .WithTags("Games", "KnowledgeBase")
        .WithSummary("Stato della Knowledge Base per il gioco");

        // KB-06: feedback utente su risposta chat
        group.MapPost("/games/{gameId:guid}/knowledge-base/feedback", async (
            Guid gameId,
            [FromBody] KbFeedbackRequest request,
            HttpContext httpContext,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var (authenticated, session, error) = httpContext.TryGetActiveSession();
            if (!authenticated) return error!;

            await mediator.Send(new SubmitKbFeedbackCommand(
                session.Principal!.Subject.Id,
                gameId,
                request.ChatSessionId,
                request.MessageId,
                request.Outcome,
                request.Comment), ct).ConfigureAwait(false);

            return Results.NoContent();
        })
        .RequireSession()
        .WithName("SubmitKbFeedback")
        .WithTags("Games", "KnowledgeBase")
        .WithSummary("Invia feedback utente su una risposta chat KB");

        return group;
    }

    private sealed record KbFeedbackRequest(
        Guid ChatSessionId,
        Guid MessageId,
        string Outcome,
        string? Comment);
}
