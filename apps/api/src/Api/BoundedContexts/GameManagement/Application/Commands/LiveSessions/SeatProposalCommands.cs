using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;

/// <summary>
/// #5368: <see cref="UserId"/> accetta il posto che gli è stato proposto nella partita <see cref="SessionId"/>. Il posto si
/// collega al suo account e prende il nome del suo profilo, scritto dal server. <see cref="UserId"/> è sempre il chiamante
/// autenticato, mai un id della richiesta. Restituisce l'id del posto.
/// </summary>
internal record AcceptLiveSeatProposalCommand(Guid SessionId, Guid UserId) : ICommand<Guid>;

/// <summary>
/// #5368: <see cref="UserId"/> rifiuta il posto che gli è stato proposto nella partita <see cref="SessionId"/>, che resta un
/// ospite. <see cref="UserId"/> è sempre il chiamante autenticato. Restituisce l'id del posto.
/// </summary>
internal record DeclineLiveSeatProposalCommand(Guid SessionId, Guid UserId) : ICommand<Guid>;
