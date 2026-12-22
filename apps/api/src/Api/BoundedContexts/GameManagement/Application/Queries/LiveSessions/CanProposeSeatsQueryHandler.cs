using Api.Infrastructure;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// Handles <see cref="CanProposeSeatsQuery"/>. #5368: ogni account proposto deve esistere. Gli utenti si cancellano
/// davvero (<c>DeleteOwnAccountCommandHandler</c>), quindi basta la riga di <c>users</c>.
/// <para>
/// #5447: e deve essere un account che il proponente può trovare per nome (<see cref="PlayerFindability"/>): chi ha già
/// giocato con lui, o ha acceso «possono trovarmi per nome». La stessa regola della ricerca: un id che la ricerca non
/// mostrerebbe, ottenuto per altra via, ha la risposta di un id che non esiste (422 <c>player_not_found</c>), così la
/// proposta non dice che l'account c'è.
/// </para>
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

        var reachable = await PlayerFindability.FindableBy(_db, query.ProposerId)
            .CountAsync(id => ids.Contains(id), cancellationToken)
            .ConfigureAwait(false);

        return reachable == ids.Count;
    }
}
