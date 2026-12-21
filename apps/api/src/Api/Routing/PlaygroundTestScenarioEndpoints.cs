using Api.BoundedContexts.Authentication.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Commands.PlaygroundTestScenario;
using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.PlaygroundTestScenario;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.Extensions;
using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Api.Routing;

/// <summary>
/// CRUD endpoints for PlaygroundTestScenario management.
/// Issue #4396: PlaygroundTestScenario Entity + CRUD
/// </summary>
internal static class PlaygroundTestScenarioEndpoints
{
    public static void MapPlaygroundTestScenarioEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/admin/playground/scenarios");

        // GET /api/v1/admin/playground/scenarios
        group.MapGet("/", async (
            [FromQuery] int? category,
            [FromQuery] Guid? agentDefinitionId,
            [FromQuery] bool? activeOnly,
            HttpContext context,
            IMediator mediator,
            CancellationToken ct) =>
        {
            _ = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

            var query = new GetPlaygroundTestScenariosQuery(
                Category: category.HasValue ? (ScenarioCategory)category.Value : null,
                AgentDefinitionId: agentDefinitionId,
                ActiveOnly: activeOnly ?? true);

            var results = await mediator.Send(query, ct).ConfigureAwait(false);
            return Results.Ok(new { success = true, scenarios = results, count = results.Count });
        })
        .RequireAdminSession()
        .WithName("GetPlaygroundTestScenarios")
        .WithTags("Playground", "Admin")
        .WithSummary("Get all playground test scenarios")
        .Produces<object>(200)
        .Produces(500);

        // GET /api/v1/admin/playground/scenarios/{id}
        group.MapGet("/{id:guid}", async (
            Guid id,
            HttpContext context,
            IMediator mediator,
            CancellationToken ct) =>
        {
            _ = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

            var query = new GetPlaygroundTestScenarioByIdQuery(id);
            var result = await mediator.Send(query, ct).ConfigureAwait(false);

            return result is null
                ? Results.NotFound(new { error = $"Scenario {id} not found" })
                : Results.Ok(result);
        })
        .RequireAdminSession()
        .WithName("GetPlaygroundTestScenarioById")
        .WithTags("Playground", "Admin")
        .WithSummary("Get a playground test scenario by ID")
        .Produces<PlaygroundTestScenarioDto>(200)
        .Produces(404)
        .Produces(500);

        // POST /api/v1/admin/playground/scenarios
        group.MapPost("/", async (
            CreatePlaygroundTestScenarioRequest req,
            HttpContext context,
            IMediator mediator,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

            var command = new CreatePlaygroundTestScenarioCommand(
                Name: req.Name,
                Description: req.Description,
                Category: req.Category,
                Messages: ToMessages(req.Messages),
                CreatedBy: session.Principal!.Subject.Id,
                ExpectedOutcome: req.ExpectedOutcome,
                AgentDefinitionId: req.AgentDefinitionId,
                Tags: req.Tags);

            var result = await mediator.Send(command, ct).ConfigureAwait(false);

            logger.LogInformation(
                "Created PlaygroundTestScenario {ScenarioId} by user {UserId}",
                result.Id, session.Principal!.Subject.Id);

            return Results.Created($"/api/v1/admin/playground/scenarios/{result.Id}", result);
        })
        .RequireAdminSession()
        .WithName("CreatePlaygroundTestScenario")
        .WithTags("Playground", "Admin")
        .WithSummary("Create a new playground test scenario")
        .Produces<PlaygroundTestScenarioDto>(201)
        .Produces(400)
        .Produces(500);

        // PUT /api/v1/admin/playground/scenarios/{id}
        group.MapPut("/{id:guid}", async (
            Guid id,
            UpdatePlaygroundTestScenarioRequest req,
            HttpContext context,
            IMediator mediator,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

            var command = new UpdatePlaygroundTestScenarioCommand(
                Id: id,
                Name: req.Name,
                Description: req.Description,
                Category: req.Category,
                Messages: ToMessages(req.Messages),
                ExpectedOutcome: req.ExpectedOutcome,
                Tags: req.Tags);

            await mediator.Send(command, ct).ConfigureAwait(false);

            logger.LogInformation(
                "Updated PlaygroundTestScenario {ScenarioId} by user {UserId}",
                id, session.Principal!.Subject.Id);

            return Results.NoContent();
        })
        .RequireAdminSession()
        .WithName("UpdatePlaygroundTestScenario")
        .WithTags("Playground", "Admin")
        .WithSummary("Update an existing playground test scenario")
        .Produces(204)
        .Produces(400)
        .Produces(404)
        .Produces(500);

        // DELETE /api/v1/admin/playground/scenarios/{id}
        group.MapDelete("/{id:guid}", async (
            Guid id,
            HttpContext context,
            IMediator mediator,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            var session = (SessionStatusDto)context.Items[nameof(SessionStatusDto)]!;

            var command = new DeletePlaygroundTestScenarioCommand(id);
            await mediator.Send(command, ct).ConfigureAwait(false);

            logger.LogInformation(
                "Deactivated PlaygroundTestScenario {ScenarioId} by user {UserId}",
                id, session.Principal!.Subject.Id);

            return Results.NoContent();
        })
        .RequireAdminSession()
        .WithName("DeletePlaygroundTestScenario")
        .WithTags("Playground", "Admin")
        .WithSummary("Soft-delete a playground test scenario")
        .Produces(204)
        .Produces(404)
        .Produces(500);
    }

    /// <summary>
    /// #5387: a missing list stays null and a null element stays null, so the validator refuses them with a 422. Mapped
    /// here, before MediatR, they threw: <c>Select</c> on a null list (400), <c>m.Role</c> on a null element (500).
    /// </summary>
    private static List<ScenarioMessage>? ToMessages(List<ScenarioMessageRequest?>? messages) =>
        messages?.Select(m => m is null
            ? null!
            : new ScenarioMessage { Role = m.Role, Content = m.Content, DelayMs = m.DelayMs }).ToList();
}

// Request DTOs.
// #5387: the frontend sent userMessage and systemMessage, which bound to nothing without an error, while messages
// arrived null. An unknown field is now refused (400), and a missing category or list reaches the validator (422).
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreatePlaygroundTestScenarioRequest(
    string Name,
    string Description,
    ScenarioCategory? Category,
    List<ScenarioMessageRequest?>? Messages,
    string? ExpectedOutcome = null,
    Guid? AgentDefinitionId = null,
    List<string>? Tags = null
);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UpdatePlaygroundTestScenarioRequest(
    string Name,
    string Description,
    ScenarioCategory? Category,
    List<ScenarioMessageRequest?>? Messages,
    string? ExpectedOutcome = null,
    List<string>? Tags = null
);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ScenarioMessageRequest(
    string Role,
    string Content,
    int? DelayMs = null
);
