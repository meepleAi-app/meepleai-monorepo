using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.Filters;
using System.Text.Json.Serialization;
using Api.Infrastructure.Serialization;
using MediatR;

namespace Api.Routing;

/// <summary>
/// Agent Playground endpoints for testing agents with real AgentDefinition integration.
/// Issue #4392: Replace placeholder with real SSE streaming via AgentDefinition pipeline.
/// Epic #3710: Agent Playground.
/// </summary>
internal static class AgentPlaygroundEndpoints
{
    public static void MapAgentPlaygroundEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/admin/agent-definitions/{agentId:guid}/playground")
            .AddEndpointFilter<RequireAdminSessionFilter>();

        // POST /api/v1/admin/agent-definitions/{agentId}/playground/chat
        // SSE streaming chat endpoint with real AgentDefinition integration
        group.MapPost("/chat", async (
            Guid agentId,
            PlaygroundChatRequest request,
            HttpContext context,
            IMediator mediator,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            var command = new PlaygroundChatCommand(
                AgentDefinitionId: agentId,
                Message: request.Message ?? string.Empty,
                GameId: Guid.TryParse(request.GameId, out var gid) ? gid : null,
                Strategy: request.Strategy,
                ModelOverride: request.ModelOverride,
                SystemMessage: request.SystemMessage);

            // #5387: the first event is read before the response starts. The validation (StreamValidationBehavior) runs
            // at the first MoveNextAsync, so a refused request leaves from here and the middleware answers 422 with the
            // errors, instead of a 200 stream carrying an error event. The same pattern as SessionAssistantEndpoints.
            var events = mediator.CreateStream(command, ct).GetAsyncEnumerator(ct);
            await using var disposal = events.ConfigureAwait(false);
            if (!await events.MoveNextAsync().ConfigureAwait(false))
            {
                return;
            }

            context.Response.ContentType = "text/event-stream";
            context.Response.Headers["Cache-Control"] = "no-cache";
            context.Response.Headers["Connection"] = "keep-alive";

            try
            {
                do
                {
                    await context.Response.WriteAsync(
                        $"data: {System.Text.Json.JsonSerializer.Serialize(events.Current, SseJsonOptions.Default)}\n\n",
                        ct).ConfigureAwait(false);

                    await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);
                }
                while (await events.MoveNextAsync().ConfigureAwait(false));
            }
            catch (OperationCanceledException ex)
            {
                logger.LogInformation(ex, "Playground chat cancelled for agent {AgentId}", agentId);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error in playground chat for agent {AgentId}", agentId);

                var errorEvent = new Api.Models.RagStreamingEvent(
                    Api.Models.StreamingEventType.Error,
                    new Api.Models.StreamingError(ex.Message, "INTERNAL_ERROR"),
                    DateTime.UtcNow);

                await context.Response.WriteAsync(
                    $"data: {System.Text.Json.JsonSerializer.Serialize(errorEvent, SseJsonOptions.Default)}\n\n",
                    ct).ConfigureAwait(false);

                await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);
            }
        })
        .WithName("AgentPlaygroundChat")
        .WithTags("Agent Playground", "Admin")
        .WithSummary("Test agent in playground with SSE streaming (real AgentDefinition)")
        .WithDescription(
            "Send message to agent and receive streaming response. " +
            "Uses real AgentDefinition config (model, temperature, prompts) for LLM generation. " +
            "An optional systemMessage replaces the agent's system prompt for this request; the agent's language " +
            "instruction stays in front (#5423). The model id alone picks the provider; there is no provider field " +
            "(#5460). An unknown field is refused with 400. " +
            "Returns RagStreamingEvent format: StateUpdate → Token(s) → FollowUpQuestions → Complete.");
    }
}

/// <remarks>
/// #5387: no data annotations. Nothing ran them (the API registers no annotation validation), and they disagreed with
/// the validator; <c>PlaygroundChatCommandValidator</c> holds the rules, and now runs.
/// <para>
/// #5423: the playground sent <c>systemMessage</c> and this record had no field for it, so it was dropped without an
/// error and the agent's own prompt reached the model. An unknown field is now refused (400), as for the scenarios.
/// </para>
/// <para>
/// #5460: <c>providerOverride</c> was accepted and never read, so the agent's usual provider answered. The model id
/// alone picks the provider, so the field is gone, and a client that still sends it gets the 400 of any unknown field.
/// </para>
/// </remarks>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PlaygroundChatRequest(
    string? Message,
    string? GameId = null,
    string? Strategy = null,
    string? ModelOverride = null,
    string? SystemMessage = null);
