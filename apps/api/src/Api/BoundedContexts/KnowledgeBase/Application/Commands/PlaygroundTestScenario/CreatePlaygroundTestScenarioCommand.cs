using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using MediatR;

namespace Api.BoundedContexts.KnowledgeBase.Application.Commands.PlaygroundTestScenario;

/// <summary>
/// Command to create a new playground test scenario.
/// Issue #4396: PlaygroundTestScenario Entity + CRUD
/// </summary>
/// <remarks>
/// #5387: <c>Category</c> and <c>Messages</c> are nullable, so a request that lacks them reaches the validator and gets
/// a 422. Non-nullable, a missing category bound to <c>Greeting</c> without a word and a missing list threw in the
/// endpoint (400).
/// </remarks>
public sealed record CreatePlaygroundTestScenarioCommand(
    string Name,
    string Description,
    ScenarioCategory? Category,
    List<ScenarioMessage>? Messages,
    Guid CreatedBy,
    string? ExpectedOutcome = null,
    Guid? AgentDefinitionId = null,
    List<string>? Tags = null
) : IRequest<PlaygroundTestScenarioDto>;
