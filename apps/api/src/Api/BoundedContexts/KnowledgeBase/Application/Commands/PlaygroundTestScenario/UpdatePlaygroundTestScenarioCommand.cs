using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using MediatR;

namespace Api.BoundedContexts.KnowledgeBase.Application.Commands.PlaygroundTestScenario;

/// <summary>
/// Command to update an existing playground test scenario.
/// Issue #4396: PlaygroundTestScenario Entity + CRUD
/// </summary>
/// <remarks>
/// #5387: <c>Category</c> and <c>Messages</c> are nullable, so a request that lacks them reaches the validator and gets
/// a 422. Non-nullable, a missing category bound to <c>Greeting</c> without a word and a missing list threw in the
/// endpoint (400).
/// </remarks>
public sealed record UpdatePlaygroundTestScenarioCommand(
    Guid Id,
    string Name,
    string Description,
    ScenarioCategory? Category,
    List<ScenarioMessage>? Messages,
    string? ExpectedOutcome = null,
    List<string>? Tags = null
) : IRequest;
