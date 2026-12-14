using Api.BoundedContexts.KnowledgeBase.Domain.Entities;

namespace Api.BoundedContexts.KnowledgeBase.Domain.Repositories;

/// <summary>
/// Repository for <see cref="KbReindexJob"/> aggregates. Issue #941 / ADR-057.
/// Follows the UoW pattern per ADR-056: mutating methods stage changes; callers
/// invoke <see cref="Api.SharedKernel.Infrastructure.Persistence.IUnitOfWork.SaveChangesAsync"/>.
/// </summary>
public interface IKbReindexJobRepository
{
    /// <summary>Returns the job by ID, or null if not found.</summary>
    Task<KbReindexJob?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the active job (status = queued|running) of the game, whoever queued it, or null. #5332: one reindex of a
    /// game at a time — it was one per (GameId, UserId), and N users queued N rebuilds of the same game.
    /// </summary>
    Task<KbReindexJob?> GetActiveByGameAsync(Guid gameId, CancellationToken cancellationToken = default);

    /// <summary>
    /// #5332: stages as failed, with <paramref name="reason"/>, every job still queued or running that was created before
    /// <paramref name="createdBefore"/>, and returns how many. The work queue is in memory, so after a restart such a job
    /// has no one left to run it; kept active, it would refuse every reindex of its game for good.
    /// </summary>
    Task<int> FailInterruptedAsync(DateTime createdBefore, string reason, CancellationToken cancellationToken = default);

    /// <summary>Stages an Add operation on the change-tracker.</summary>
    Task AddAsync(KbReindexJob job, CancellationToken cancellationToken = default);

    /// <summary>Stages an Update on the change-tracker (state machine transition already applied to the aggregate).</summary>
    Task UpdateAsync(KbReindexJob job, CancellationToken cancellationToken = default);
}
