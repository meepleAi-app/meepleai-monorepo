using Api.BoundedContexts.SystemConfiguration.Application.DTOs;
using Api.BoundedContexts.SystemConfiguration.Application.Queries.Tier;
using MediatR;

namespace Api.Routing;

/// <summary>
/// #4387: la lettura pubblica dei limiti dei piani, per la pagina /pricing.
///   GET /api/v1/tiers   (anonima, in sola lettura)
/// La gestione dei piani resta in <see cref="AdminTierEndpoints"/>.
/// </summary>
internal static class PublicTierEndpoints
{
    public static RouteGroupBuilder MapPublicTierEndpoints(this RouteGroupBuilder group)
    {
        // GET /api/v1/tiers
        // Anonima: la legge /pricing aperta da chi non ha un account. Il rate limiting è quello per
        // IP delle letture pubbliche del catalogo (SharedGamesPublic, 300 al minuto).
        group.MapGet("/tiers", HandleGetPublicTiers)
            .AllowAnonymous()
            .RequireRateLimiting("SharedGamesPublic")
            .WithName("GetPublicTierLimits")
            .WithTags("Tiers")
            .WithSummary("Get the public limits of the free and premium plans")
            .WithDescription(
                "Returns, for the free and premium plans only, the limits the pricing page shows: " +
                "questions per day, library games and private games. An unlimited limit is null.")
            .Produces<IReadOnlyList<PublicTierLimitsDto>>();

        return group;
    }

    private static async Task<IResult> HandleGetPublicTiers(
        IMediator mediator,
        CancellationToken ct)
    {
        var result = await mediator.Send(new GetPublicTierLimitsQuery(), ct).ConfigureAwait(false);
        return Results.Ok(result);
    }
}
