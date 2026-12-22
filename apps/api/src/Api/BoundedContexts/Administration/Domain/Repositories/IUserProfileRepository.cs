using Api.BoundedContexts.Administration.Domain.Entities;

namespace Api.BoundedContexts.Administration.Domain.Repositories;

internal interface IUserProfileRepository
{
    Task<UserProfile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<UserProfile>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Partial, case-insensitive match on the display name ONLY, among the active accounts. The email is
    /// deliberately not matched: a partial email search lets any signed-in user list the addresses of every
    /// account (#4727). A generated name (<c>Player-</c> and seven lowercase hex digits) is matched only whole (#5374).
    /// Wildcards in <paramref name="searchTerm"/> are literal characters, not patterns.
    /// <para>
    /// #5447: only among the accounts <paramref name="searcherId"/> can reach by name (<c>PlayerFindability</c>): who
    /// already played with them, or turned on «they can find me by name». Never the searcher.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<UserProfile>> SearchByDisplayNameAsync(Guid searcherId, string searchTerm, int? maxResults = null, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UserProfile>> GetByIdsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default);
}
