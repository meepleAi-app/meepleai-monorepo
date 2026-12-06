using Api.BoundedContexts.SystemConfiguration.Domain.Entities;

namespace Api.BoundedContexts.SystemConfiguration.Application.DTOs;

/// <summary>
/// #4387: i limiti di un piano come li legge chiunque, senza sessione: quelli che /pricing mostra.
/// </summary>
/// <remarks>
/// <para>
/// Porta solo i limiti che la pagina nomina. <c>LlmModelTier</c>, i limiti PDF, <c>IsDefault</c>, l'id
/// e le date restano della rotta admin (<see cref="TierDefinitionDto"/>): questa risponde a chiunque.
/// </para>
/// <para>
/// Un limite illimitato (<see cref="int.MaxValue"/>, come in <c>TierLimits.Unlimited</c>) è
/// <c>null</c>: la pagina lo dice a parole, e «2147483647 domande al giorno» non significa niente
/// per chi legge.
/// </para>
/// </remarks>
public record PublicTierLimitsDto(
    string Name,
    string DisplayName,
    int? MaxAgentQueriesPerDay,
    int? MaxLibraryGames,
    int? MaxPrivateGames)
{
    public static PublicTierLimitsDto FromEntity(TierDefinition entity) => new(
        entity.Name,
        entity.DisplayName,
        Bounded(entity.Limits.MaxAgentQueriesPerDay),
        Bounded(entity.Limits.MaxLibraryGames),
        Bounded(entity.Limits.MaxPrivateGames));

    private static int? Bounded(int limit) => limit == int.MaxValue ? null : limit;
}
