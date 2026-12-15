using Api.Infrastructure;
using Api.SharedKernel.Domain.Validation;
using Microsoft.EntityFrameworkCore;

namespace Api.SharedKernel.Infrastructure.Persistence;

/// <summary>
/// #5338: the accounts the seats of a page anyone reads are linked to, with what
/// <see cref="PlayerDisplayNames.ForPublicSeat(string?, Guid?, IReadOnlyDictionary{Guid, PlayerDisplayNames.LinkedAccount}, string)"/>
/// names them by: the profile name and the address.
/// </summary>
internal static class LinkedAccounts
{
    /// <summary>
    /// The accounts of <paramref name="userIds"/>, by id, in one query. A null id (a guest) is skipped, and so is an id
    /// without a users row: the seat has nothing to be named with.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, PlayerDisplayNames.LinkedAccount>> ReadAsync(
        MeepleAiDbContext db, IEnumerable<Guid?> userIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(userIds);

        var ids = userIds
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();
        if (ids.Count == 0)
            return new Dictionary<Guid, PlayerDisplayNames.LinkedAccount>();

        return await db.Users
            .AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.DisplayName, u.Email })
            .ToDictionaryAsync(
                u => u.Id, u => new PlayerDisplayNames.LinkedAccount(u.DisplayName, u.Email), cancellationToken)
            .ConfigureAwait(false);
    }
}
