using System.Text.RegularExpressions;
using Api.BoundedContexts.Administration.Domain.Entities;
using Api.BoundedContexts.Administration.Domain.Repositories;
using Api.BoundedContexts.Authentication.Domain.Constants;
using Api.Infrastructure;
using Api.SharedKernel.Domain.Enums;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.Administration.Infrastructure.Persistence;

internal sealed class UserProfileRepository : IUserProfileRepository
{
    private readonly MeepleAiDbContext _dbContext;

    public UserProfileRepository(MeepleAiDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<UserProfile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _dbContext.Set<UserProfile>()
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == id, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<UserProfile>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _dbContext.Set<UserProfile>()
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>The escape character given to ILIKE, so <see cref="EscapeLikePattern"/> and the query agree.</summary>
    private const string LikeEscape = "\\";

    /// <summary>The value of <see cref="UserProfile.Status"/> for an account that can sign in and play.</summary>
    private const string ActiveStatus = nameof(UserAccountStatus.Active);

    public async Task<IReadOnlyList<UserProfile>> SearchByDisplayNameAsync(Guid searcherId, string searchTerm, int? maxResults = null, CancellationToken cancellationToken = default)
    {
        var exact = EscapeLikePattern(searchTerm);
        var pattern = $"%{exact}%";

        // #5447: the accounts the searcher can reach by name, as a subquery of the same statement: filtered before the
        // order and the limit, so a match the searcher cannot reach never takes a place of the limit.
        var findable = PlayerFindability.FindableBy(_dbContext, searcherId);

        // #5374: «Pl» matched every generated name, the whole population that never chose one, fifty a call. A
        // generated name is found only written whole (ILIKE without % is a case-insensitive equality); `~` is
        // PostgreSQL's case-sensitive match, as GeneratedDisplayName.IsGenerated is. The accounts that are not
        // active (suspended, banned, an invitation not yet accepted) are not players to add.
#pragma warning disable MA0009 // Translated to SQL by Npgsql: the pattern never runs in .NET, so it has no timeout to take
        var query = _dbContext.Set<UserProfile>()
            .AsNoTracking()
            .Where(u => u.DisplayName != null
                && u.Status == ActiveStatus
                && findable.Contains(u.Id)
                && EF.Functions.ILike(u.DisplayName, pattern, LikeEscape)
                && (!Regex.IsMatch(u.DisplayName, GeneratedDisplayName.SqlPattern)
                    || EF.Functions.ILike(u.DisplayName, exact, LikeEscape)))
            .OrderBy(u => u.DisplayName);
#pragma warning restore MA0009

        var limited = maxResults.HasValue ? query.Take(maxResults.Value) : query;

        return await limited.ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Makes <c>%</c>, <c>_</c> and the escape character itself literal in an ILIKE pattern. Without it a
    /// two-character search of <c>__</c> matches every name, which defeats the two-character minimum.
    /// </summary>
    internal static string EscapeLikePattern(string term)
    {
        ArgumentNullException.ThrowIfNull(term);
        return term
            .Replace(LikeEscape, LikeEscape + LikeEscape, StringComparison.Ordinal)
            .Replace("%", LikeEscape + "%", StringComparison.Ordinal)
            .Replace("_", LikeEscape + "_", StringComparison.Ordinal);
    }

    public async Task<IReadOnlyList<UserProfile>> GetByIdsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
    {
        var idList = ids.ToList();
        return await _dbContext.Set<UserProfile>()
            .AsNoTracking()
            .Where(u => idList.Contains(u.Id))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
