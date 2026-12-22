using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// #5368: se <see cref="ProposerId"/>, chi crea una partita live, può proporre un posto a ciascuno degli account
/// <see cref="UserIds"/>: ognuno deve essere un account che il proponente può trovare per nome (#5447: chi ha già giocato
/// con lui o ha scelto di farsi trovare, <c>PlayerFindability</c>, la regola della ricerca). Un rifiuto, per qualunque
/// motivo, è lo stesso 422 <c>player_not_found</c> di un id inesistente: la risposta non dice quali id esistono.
/// </summary>
internal record CanProposeSeatsQuery(Guid ProposerId, IReadOnlyCollection<Guid> UserIds) : IQuery<bool>;
