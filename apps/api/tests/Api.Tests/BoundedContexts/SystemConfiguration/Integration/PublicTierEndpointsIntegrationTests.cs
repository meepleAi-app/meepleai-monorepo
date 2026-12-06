using System.Net;
using System.Text.Json;
using Api.BoundedContexts.SystemConfiguration.Application.DTOs;
using Api.BoundedContexts.SystemConfiguration.Application.Queries.Tier;
using Api.BoundedContexts.SystemConfiguration.Domain.Entities;
using Api.BoundedContexts.SystemConfiguration.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.SystemConfiguration.Integration;

/// <summary>
/// La fixture di <see cref="PublicTierEndpointsIntegrationTests"/>: host per classe, database per
/// test (#4050).
/// </summary>
/// <remarks>
/// Il rate limiting è ACCESO, al contrario del default dei test. Spento, il nome della policy sulla
/// rotta non lo legge nessuno, e un nome sbagliato passerebbe: acceso, una policy che non esiste fa
/// fallire la richiesta. Le richieste di questa classe sono poche decine, sotto le 300 al minuto
/// della policy.
/// </remarks>
public sealed class PublicTierEndpointsTestsHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "public_tiers")
{
    protected override bool EnableRateLimiting => true;
}

/// <summary>
/// #4387: <c>GET /api/v1/tiers</c>, la lettura pubblica dei limiti dei piani che /pricing mostra.
/// Senza sessione risponde 200, con i soli <c>free</c> e <c>premium</c> (D1-a) e senza i campi che
/// restano dell'admin.
/// </summary>
/// <remarks>
/// L'host è condiviso, e con lui la cache in memoria della risposta: ogni test la svuota dopo aver
/// preso il suo database, altrimenti leggerebbe i piani del test precedente.
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "SystemConfiguration")]
[Trait("Issue", "4387")]
public sealed class PublicTierEndpointsIntegrationTests
    : IClassFixture<PublicTierEndpointsTestsHostFixture>, IAsyncLifetime
{
    private const string Route = "/api/v1/tiers";

    private readonly PublicTierEndpointsTestsHostFixture _hostFixture;
    private HttpClient _anonymous = null!;

    public PublicTierEndpointsIntegrationTests(PublicTierEndpointsTestsHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    public async ValueTask InitializeAsync()
    {
        // #4050: DEVE precedere ogni uso dell'host, altrimenti i piani finiscono nel database di avvio.
        await _hostFixture.BeginTestAsync();
        _hostFixture.Factory.Services.GetRequiredService<IMemoryCache>()
            .Remove(GetPublicTierLimitsQueryHandler.CacheKey);

        // Senza cookie: un Set-Cookie di una richiesta autenticata non deve rendere autenticate
        // quelle che seguono.
        _anonymous = _hostFixture.Factory.CreateClient(
            new WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    public ValueTask DisposeAsync()
    {
        _anonymous?.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task GetTiers_WithoutASession_Is200WithOnlyFreeAndPremium()
    {
        await SeedPlansAsync();

        var tiers = await GetTiersAsync();

        tiers.Select(t => t.GetProperty("name").GetString()).Should().Equal("free", "premium");

        var free = tiers[0];
        free.GetProperty("displayName").GetString().Should().Be("Free");
        free.GetProperty("maxAgentQueriesPerDay").GetInt32().Should().Be(17);
        free.GetProperty("maxLibraryGames").GetInt32().Should().Be(7);
        free.GetProperty("maxPrivateGames").GetInt32().Should().Be(2);

        var premium = tiers[1];
        premium.GetProperty("displayName").GetString().Should().Be("Premium");
        premium.GetProperty("maxAgentQueriesPerDay").GetInt32().Should().Be(170);
        premium.GetProperty("maxLibraryGames").ValueKind
            .Should().Be(JsonValueKind.Null, "an unlimited limit (int.MaxValue) is written as null");
        premium.GetProperty("maxPrivateGames").GetInt32().Should().Be(11);
    }

    [Fact]
    public async Task GetTiers_WithoutASession_CarriesNoAdminField()
    {
        await SeedPlansAsync();

        var tiers = await GetTiersAsync();

        // L'insieme esatto: un campo admin aggiunto per errore (llmModelTier, i limiti PDF,
        // isDefault, le date, l'id) lo allargherebbe.
        tiers.Should().HaveCount(2);
        foreach (var tier in tiers)
        {
            tier.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
                "name", "displayName", "maxAgentQueriesPerDay", "maxLibraryGames", "maxPrivateGames");
        }
    }

    /// <summary>
    /// Il contratto dichiarato sull'endpoint. Il permesso anonimo oggi non cambia la risposta, perché
    /// l'API non ha una FallbackPolicy: lo dichiara, e regge il giorno in cui una FallbackPolicy
    /// arriva. La policy di rate limiting è quella per IP delle letture pubbliche del catalogo.
    /// </summary>
    [Fact]
    public void GetTiers_IsDeclaredAnonymousAndRateLimitedPerIp()
    {
        var endpoints = _hostFixture.Factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(e => string.Equals(e.RoutePattern.RawText, Route, StringComparison.Ordinal)
                && e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("GET") == true)
            .ToList();

        endpoints.Should().ContainSingle($"GET {Route} must exist: a renamed route would skip this check");
        endpoints[0].Metadata.GetMetadata<IAllowAnonymous>().Should().NotBeNull();
        endpoints[0].Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName
            .Should().Be("SharedGamesPublic");
    }

    /// <summary>
    /// La risposta è in cache, e una modifica dell'admin la toglie: /pricing mostra il numero nuovo
    /// alla richiesta successiva, non un minuto dopo.
    /// </summary>
    [Fact]
    public async Task GetTiers_AfterTheAdminChangesAPlan_ShowsTheNewNumber()
    {
        await SeedPlansAsync();
        (await GetTiersAsync())[0].GetProperty("maxAgentQueriesPerDay").GetInt32().Should().Be(17);

        string adminToken;
        using (var scope = _hostFixture.CreateScopeOnCurrentDatabase())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (_, adminToken) = await TestSessionHelper.CreateAdminSessionAsync(
                db, cancellationToken: TestContext.Current.CancellationToken);
        }

        using (var admin = _hostFixture.Factory.CreateClient(
            new WebApplicationFactoryClientOptions { HandleCookies = false }))
        using (var update = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Put, "/api/v1/admin/tiers/free", adminToken,
            new { limits = TierLimitsDto.FromValueObject(Limits(queriesPerDay: 23, libraryGames: 7, privateGames: 2)) }))
        using (var response = await admin.SendAsync(update, TestContext.Current.CancellationToken))
        {
            response.StatusCode.Should().Be(
                HttpStatusCode.OK, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        (await GetTiersAsync())[0].GetProperty("maxAgentQueriesPerDay").GetInt32().Should().Be(23);
    }

    private async Task<IReadOnlyList<JsonElement>> GetTiersAsync()
    {
        using var response = await _anonymous.GetAsync(Route, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var root = JsonDocument.Parse(body).RootElement;
        root.ValueKind.Should().Be(JsonValueKind.Array, body);
        return root.EnumerateArray().Select(e => e.Clone()).ToList();
    }

    /// <summary>
    /// Free e premium con valori che non sono quelli seminati, più un piano creato dall'admin e
    /// <c>normal</c>, che la rotta non deve elencare. Il database del test arriva dal template, che è
    /// migrato e non seminato; le righe eventuali si tolgono comunque, perché il test non dipenda da
    /// questo.
    /// </summary>
    private async Task SeedPlansAsync()
    {
        using var scope = _hostFixture.CreateScopeOnCurrentDatabase();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        db.TierDefinitions.RemoveRange(await db.TierDefinitions.AsTracking()
            .ToListAsync(TestContext.Current.CancellationToken));
        db.TierDefinitions.AddRange(
            Plan("beta", "Beta per prova", queriesPerDay: 999, libraryGames: 99, privateGames: 9),
            Plan("premium", "Premium", queriesPerDay: 170, libraryGames: int.MaxValue, privateGames: 11),
            Plan("normal", "Normal", queriesPerDay: 18, libraryGames: 20, privateGames: 3),
            Plan("free", "Free", queriesPerDay: 17, libraryGames: 7, privateGames: 2));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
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
