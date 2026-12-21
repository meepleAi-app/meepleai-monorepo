using Api.Infrastructure;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// Handles <see cref="CanProposeSeatsQuery"/>. #5368: ogni account proposto deve esistere. Gli utenti si cancellano
/// davvero (<c>DeleteOwnAccountCommandHandler</c>), quindi basta la riga di <c>users</c>.
/// </summary>
internal sealed class CanProposeSeatsQueryHandler : IQueryHandler<CanProposeSeatsQuery, bool>
{
    private readonly MeepleAiDbContext _db;

    public CanProposeSeatsQueryHandler(MeepleAiDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<bool> Handle(CanProposeSeatsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var ids = query.UserIds.Distinct().ToList();
        if (ids.Count == 0)
            return true;

        // #5447: la regola di chi si può proporre a ProposerId va qui, prima del conteggio.
        var existing = await _db.Users
            .AsNoTracking()
            .CountAsync(u => ids.Contains(u.Id), cancellationToken)
            .ConfigureAwait(false);

        return existing == ids.Count;
    }
}
