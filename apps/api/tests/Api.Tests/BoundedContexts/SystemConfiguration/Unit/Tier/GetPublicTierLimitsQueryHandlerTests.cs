using Api.BoundedContexts.SystemConfiguration.Application.DTOs;
using Api.BoundedContexts.SystemConfiguration.Application.Queries.Tier;
using Api.BoundedContexts.SystemConfiguration.Domain.Entities;
using Api.BoundedContexts.SystemConfiguration.Domain.ValueObjects;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Api.Tests.BoundedContexts.SystemConfiguration.Unit.Tier;

/// <summary>
/// #4387: i limiti dei piani che /pricing mostra, letti senza sessione.
/// <para>
/// I valori non sono quelli seminati (<c>TierLimits.FreeTier</c>, <c>PremiumTier</c>), e dentro
/// uno stesso piano sono tutti diversi fra loro: con due limiti uguali, un campo proiettato al
/// posto dell'altro darebbe lo stesso numero e il test resterebbe verde.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SystemConfiguration")]
[Trait("Issue", "4387")]
public sealed class GetPublicTierLimitsQueryHandlerTests : IDisposable
{
    private readonly Api.Infrastructure.MeepleAiDbContext _db;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly GetPublicTierLimitsQueryHandler _handler;

    public GetPublicTierLimitsQueryHandlerTests()
    {
        _db = TestDbContextFactory.CreateInMemoryDbContext();
        _handler = new GetPublicTierLimitsQueryHandler(
            _db, _cache, NullLogger<GetPublicTierLimitsQueryHandler>.Instance);
    }

    public void Dispose()
    {
        _cache.Dispose();
        _db.Dispose();
    }

    [Fact]
    public async Task Handle_ProjectsTheNameAndTheThreeLimitsThePageShows()
    {
        await SeedAsync(
            Plan("free", "Gratis", queriesPerDay: 17, libraryGames: 7, privateGames: 2),
            Plan("premium", "Premium Plus", queriesPerDay: 170, libraryGames: 70, privateGames: 11));

        var result = await HandleAsync();

        result.Should().BeEquivalentTo(
            new[]
            {
                new PublicTierLimitsDto("free", "Gratis", 17, 7, 2),
                new PublicTierLimitsDto("premium", "Premium Plus", 170, 70, 11),
            },
            options => options.WithStrictOrdering());
    }

    /// <summary>
    /// D1-a: <c>TierDefinition</c> non ha un campo di visibilità. Un piano creato dall'admin, anche
    /// solo per prova, non deve finire sulla pagina pubblica; e <c>normal</c> non si sceglie né si
    /// compra (D2-a).
    /// </summary>
    [Fact]
    public async Task Handle_APlanOutsideTheFixedList_IsNotListed()
    {
        await SeedAsync(
            Plan("beta", "Beta per prova", queriesPerDay: 999, libraryGames: 99, privateGames: 9),
            Plan("free", "Free", queriesPerDay: 17, libraryGames: 7, privateGames: 2),
            Plan("normal", "Normal", queriesPerDay: 18, libraryGames: 20, privateGames: 3),
            Plan("premium", "Premium", queriesPerDay: 170, libraryGames: 70, privateGames: 11));

        var result = await HandleAsync();

        result.Select(t => t.Name).Should().Equal("free", "premium");
    }

    [Fact]
    public async Task Handle_AnUnlimitedLimit_IsNull()
    {
        await SeedAsync(
            Plan("free", "Free", queriesPerDay: 17, libraryGames: 7, privateGames: 2),
            Plan("premium", "Premium",
                queriesPerDay: int.MaxValue, libraryGames: int.MaxValue, privateGames: int.MaxValue));

        var result = await HandleAsync();

        var premium = result.Single(t => t.Name == "premium");
        premium.MaxAgentQueriesPerDay.Should().BeNull();
        premium.MaxLibraryGames.Should().BeNull();
        premium.MaxPrivateGames.Should().BeNull();

        // Solo il valore illimitato diventa null: un limite finito resta il suo numero.
        result.Single(t => t.Name == "free")
            .Should().Be(new PublicTierLimitsDto("free", "Free", 17, 7, 2));
    }

    /// <summary>
    /// L'ordine è quello dell'elenco fisso, non quello in cui le righe escono dalla tabella: la
    /// card gratuita viene prima di quella a pagamento.
    /// </summary>
    [Fact]
    public async Task Handle_ListsFreeThenPremium_WhateverTheOrderOfTheRows()
    {
        await SeedAsync(
            Plan("premium", "Premium", queriesPerDay: 170, libraryGames: 70, privateGames: 11),
            Plan("free", "Free", queriesPerDay: 17, libraryGames: 7, privateGames: 2));

        var result = await HandleAsync();

        result.Select(t => t.Name).Should().Equal("free", "premium");
    }

    /// <summary>
    /// Deciso in #4387: un piano dell'elenco che nel database non c'è non esce, e la risposta resta
    /// 200 con quello che c'è. La pagina non mostra numeri per la card che non li ha: niente valori
    /// inventati, nemmeno quelli di default del codice.
    /// </summary>
    [Fact]
    public async Task Handle_WhenAPublicPlanIsMissing_ListsOnlyTheOneThatExists()
    {
        await SeedAsync(
            Plan("free", "Free", queriesPerDay: 17, libraryGames: 7, privateGames: 2),
            Plan("beta", "Beta per prova", queriesPerDay: 999, libraryGames: 99, privateGames: 9));

        var result = await HandleAsync();

        result.Should().ContainSingle()
            .Which.Should().Be(new PublicTierLimitsDto("free", "Free", 17, 7, 2));
    }

    /// <summary>
    /// La risposta resta in cache finché non scade o non la toglie una modifica dell'admin
    /// (<c>UpdateTierDefinitionCommandHandler</c>): qui si toglie la chiave a mano, come fa lui.
    /// </summary>
    [Fact]
    public async Task Handle_ServesTheCachedList_UntilTheKeyIsRemoved()
    {
        var free = Plan("free", "Free", queriesPerDay: 17, libraryGames: 7, privateGames: 2);
        await SeedAsync(free);
        (await HandleAsync()).Single().MaxAgentQueriesPerDay.Should().Be(17);

        free.UpdateLimits(Limits(queriesPerDay: 23, libraryGames: 7, privateGames: 2));
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        (await HandleAsync()).Single().MaxAgentQueriesPerDay
            .Should().Be(17, "within its duration the cached answer is served");

        _cache.Remove(GetPublicTierLimitsQueryHandler.CacheKey);

        (await HandleAsync()).Single().MaxAgentQueriesPerDay.Should().Be(23);
    }

    private Task<IReadOnlyList<PublicTierLimitsDto>> HandleAsync() =>
        _handler.Handle(new GetPublicTierLimitsQuery(), TestContext.Current.CancellationToken);

    private async Task SeedAsync(params TierDefinition[] tiers)
    {
        _db.TierDefinitions.AddRange(tiers);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static TierDefinition Plan(
        string name, string displayName, int queriesPerDay, int libraryGames, int privateGames) =>
        TierDefinition.Create(name, displayName, Limits(queriesPerDay, libraryGames, privateGames), "free");

    private static TierLimits Limits(int queriesPerDay, int libraryGames, int privateGames) =>
        TierLimits.Create(
            maxPrivateGames: privateGames,
            maxPdfUploadsPerMonth: 4,
            maxPdfSizeBytes: 10L * 1024 * 1024,
            maxAgentQueriesPerDay: queriesPerDay,
            maxSessionQueries: 30,
            maxSessionPlayers: 6,
            maxPhotosPerSession: 5,
            sessionSaveEnabled: false,
            maxCatalogProposalsPerWeek: 1,
            maxLibraryGames: libraryGames);
}
