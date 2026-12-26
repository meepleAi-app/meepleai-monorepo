using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.SharedKernel.Domain.ValueObjects;

namespace Api.BoundedContexts.GameManagement.Domain.Repositories;

public interface IGameBookRepository
{
    Task<GameBook?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<GameBook>> ListByGameRefAsync(GameRef gameRef, Guid? ownerUserId, CancellationToken ct);
    Task<GameBook?> FindCommunityByKbSourceAsync(Guid pdfDocId, CancellationToken ct);
    Task AddAsync(GameBook book, CancellationToken ct);
    Task UpdateAsync(GameBook book, CancellationToken ct);

    /// <summary>
    /// Issue #1388: batch lookup avoiding N+1 when callers need to resolve book
    /// display names for a known set of ids (e.g. campaign progress endpoint).
    /// Returns books in arbitrary order; callers must build a lookup dictionary.
    /// </summary>
    Task<IReadOnlyList<GameBook>> ListByIdsAsync(IEnumerable<Guid> ids, CancellationToken ct);

    /// <summary>
    /// #5515, gruppo I: whether a row of <c>game_books</c> has this id, deleted logically or not. The progress and the
    /// photos of a gamebook have a foreign key to the book: an id that does not exist would fail their save with 23503,
    /// so the commands that take the book id from the client ask this first and answer 404.
    /// </summary>
    /// <remarks>
    /// A book deleted logically still satisfies the key, and the writes on it succeeded before the key: this does not
    /// refuse it, so nothing changes for it.
    /// </remarks>
    Task<bool> ExistsAsync(Guid id, CancellationToken ct);
}
