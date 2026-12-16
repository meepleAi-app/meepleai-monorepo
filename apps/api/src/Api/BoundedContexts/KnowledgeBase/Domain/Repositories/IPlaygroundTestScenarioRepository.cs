using Api.BoundedContexts.KnowledgeBase.Domain.Entities;

namespace Api.BoundedContexts.KnowledgeBase.Domain.Repositories;

/// <summary>
/// Repository interface for PlaygroundTestScenario persistence.
/// Issue #4396: PlaygroundTestScenario Entity + CRUD
/// </summary>
public interface IPlaygroundTestScenarioRepository
{
    Task<PlaygroundTestScenario?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<PlaygroundTestScenario>> GetAllAsync(ScenarioCategory? category = null, Guid? agentDefinitionId = null, bool activeOnly = true, CancellationToken ct = default);
    Task AddAsync(PlaygroundTestScenario scenario, CancellationToken ct = default);
    Task UpdateAsync(PlaygroundTestScenario scenario, CancellationToken ct = default);

    /// <summary>
    /// #5387: whether another scenario already has <paramref name="name"/>. The name is unique across every scenario,
    /// deactivated ones and those of other agents included (the index on <c>name</c>), so the check reads them all.
    /// </summary>
    Task<bool> NameIsTakenAsync(string name, Guid? exceptId, CancellationToken ct = default);
}
