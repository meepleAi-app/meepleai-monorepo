using Api.BoundedContexts.SystemConfiguration.Application.DTOs;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.SystemConfiguration.Application.Queries.Tier;

/// <summary>
/// #4387: i limiti dei piani che la pagina pubblica /pricing mostra, letti senza sessione.
/// </summary>
internal sealed record GetPublicTierLimitsQuery : IQuery<IReadOnlyList<PublicTierLimitsDto>>;
