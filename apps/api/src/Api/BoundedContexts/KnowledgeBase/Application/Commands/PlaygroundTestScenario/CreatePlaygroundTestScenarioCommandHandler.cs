using Api.BoundedContexts.KnowledgeBase.Application.Commands.PlaygroundTestScenario;
using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.Middleware.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Api.BoundedContexts.KnowledgeBase.Application.Commands.PlaygroundTestScenario;

/// <summary>
/// Handler for CreatePlaygroundTestScenarioCommand.
/// Issue #4396: PlaygroundTestScenario Entity + CRUD
/// </summary>
internal sealed class CreatePlaygroundTestScenarioCommandHandler
    : IRequestHandler<CreatePlaygroundTestScenarioCommand, PlaygroundTestScenarioDto>
{
    /// <summary>The 409 code of a name another scenario has (#5387).</summary>
    public const string NameTakenCode = "scenario_name_taken";

    private const string NameTakenMessage =
        "Another scenario already has this name, possibly a deleted one or one of another agent. Choose another name.";

    /// <summary>Postgres SQLSTATE 23505, unique_violation: the scenario table has one unique index, on the name.</summary>
    private const string UniqueViolationSqlState = "23505";

    private readonly IPlaygroundTestScenarioRepository _repository;
    private readonly ILogger<CreatePlaygroundTestScenarioCommandHandler> _logger;

    public CreatePlaygroundTestScenarioCommandHandler(
        IPlaygroundTestScenarioRepository repository,
        ILogger<CreatePlaygroundTestScenarioCommandHandler> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<PlaygroundTestScenarioDto> Handle(
        CreatePlaygroundTestScenarioCommand request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureNameIsFreeAsync(_repository, request.Name, exceptId: null, cancellationToken).ConfigureAwait(false);

        var scenario = Domain.Entities.PlaygroundTestScenario.Create(
            request.Name,
            request.Description,
            request.Category ?? throw new ArgumentException("Category is required", nameof(request)),
            request.Messages!,
            request.CreatedBy,
            request.ExpectedOutcome,
            request.AgentDefinitionId,
            request.Tags);

        await SaveWithTheNameCheckedAsync(() => _repository.AddAsync(scenario, cancellationToken)).ConfigureAwait(false);

        _logger.LogInformation(
            "Created PlaygroundTestScenario {ScenarioId} '{Name}' by {UserId}",
            scenario.Id, scenario.Name, request.CreatedBy);

        return MapToDto(scenario);
    }

    /// <summary>
    /// #5387: the name is unique across every scenario, deactivated ones and those of other agents included, and the
    /// database refused a taken one with a 500 the admin could not read. Now a 409 that says why.
    /// </summary>
    internal static async Task EnsureNameIsFreeAsync(
        IPlaygroundTestScenarioRepository repository, string name, Guid? exceptId, CancellationToken cancellationToken)
    {
        if (await repository.NameIsTakenAsync(name, exceptId, cancellationToken).ConfigureAwait(false))
        {
            throw new ConflictException(NameTakenCode, NameTakenMessage);
        }
    }

    /// <summary>
    /// #5387: the check before the save cannot see a scenario saved under the same name in between (two saves at the
    /// same moment). The unique index refuses the second one, and that refusal is the same 409, not a 500.
    /// </summary>
    internal static async Task SaveWithTheNameCheckedAsync(Func<Task> save)
    {
        try
        {
            await save().ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            throw new ConflictException(NameTakenCode, NameTakenMessage, ex);
        }
    }

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException pgEx
        && string.Equals(pgEx.SqlState, UniqueViolationSqlState, StringComparison.Ordinal);

    internal static PlaygroundTestScenarioDto MapToDto(Domain.Entities.PlaygroundTestScenario scenario)
    {
        return new PlaygroundTestScenarioDto
        {
            Id = scenario.Id,
            Name = scenario.Name,
            Description = scenario.Description,
            Category = scenario.Category.ToString(),
            Messages = scenario.Messages.Select(m => new ScenarioMessageDto(m.Role, m.Content, m.DelayMs)).ToList(),
            CreatedBy = scenario.CreatedBy,
            CreatedAt = scenario.CreatedAt,
            UpdatedAt = scenario.UpdatedAt,
            IsActive = scenario.IsActive,
            ExpectedOutcome = scenario.ExpectedOutcome,
            AgentDefinitionId = scenario.AgentDefinitionId,
            Tags = scenario.Tags.ToList()
        };
    }
}
