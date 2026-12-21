using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// #5368: se <see cref="ProposerId"/>, chi crea una partita live, può proporre un posto a ciascuno degli account
/// <see cref="UserIds"/>. È il punto unico della regola: oggi l'account deve esistere; #5447 aggiungerà qui chi si può
/// proporre (chi ha già giocato con il proponente o ha scelto di farsi trovare). Un rifiuto, per qualunque motivo, è lo
/// stesso 422 <c>player_not_found</c> di un id inesistente: la risposta non dice quali id esistono.
/// </summary>
internal record CanProposeSeatsQuery(Guid ProposerId, IReadOnlyCollection<Guid> UserIds) : IQuery<bool>;
