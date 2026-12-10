using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Covers;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Commands.SetGameTint;

/// <summary>
/// #5305 (tappa 1 di #5297): un admin o un editor sceglie la tinta di un gioco del catalogo, oppure torna
/// ad automatica con <c>null</c>. Una tinta scelta resta anche quando la copertina cambia.
/// </summary>
internal sealed record SetGameTintCommand(Guid SharedGameId, GameTint? Tint) : ICommand;
