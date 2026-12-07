using System.Net;
using System.Text.Json;
using Api.BoundedContexts.SystemConfiguration.Application.DTOs;
using Api.BoundedContexts.SystemConfiguration.Application.Queries.Tier;
using Api.BoundedContexts.SystemConfiguration.Domain.Entities;
using Api.BoundedContexts.SystemConfiguration.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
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

        await PutAsAdminAsync(
            "/api/v1/admin/tiers/free",
            new { limits = TierLimitsDto.FromValueObject(Limits(queriesPerDay: 23, libraryGames: 7, privateGames: 2)) });

        (await GetTiersAsync())[0].GetProperty("maxAgentQueriesPerDay").GetInt32().Should().Be(23);
    }

    /// <summary>
    /// D3-a: la card a pagamento prende il nome dal <c>DisplayName</c> del piano, perché se l'admin
    /// rinomina il piano il nome cambia anche sulla pagina. Il gestore della PUT validava il nome e
    /// non lo applicava: la risposta era un 200 col nome vecchio, e /pricing restava ferma.
    /// </summary>
    [Fact]
    public async Task GetTiers_AfterTheAdminRenamesAPlan_ShowsTheNewName()
    {
        await SeedPlansAsync();
        (await GetTiersAsync())[1].GetProperty("displayName").GetString().Should().Be("Premium");

        var updated = await PutAsAdminAsync("/api/v1/admin/tiers/premium", new { displayName = "Pro" });
        updated.GetProperty("displayName").GetString().Should().Be("Pro");

        var premium = (await GetTiersAsync())[1];
        premium.GetProperty("name").GetString().Should().Be("premium");
        premium.GetProperty("displayName").GetString().Should().Be("Pro");
    }

    /// <summary>
    /// La rotta è anonima, ma il browser di chi ha una sessione manda il cookie lo stesso, e la
    /// risposta non deve dipenderne. <c>EmailVerificationMiddleware</c> guarda un elenco di percorsi
    /// esenti, non <c>AllowAnonymous</c>: senza l'esenzione, la sessione di un utente che non ha
    /// verificato l'email a grazia scaduta riceveva 403 al posto dei piani, e /pricing restava
    /// nello stato d'errore. La stessa sessione su una rotta non esente resta bloccata: è la prova
    /// che il test usa davvero una sessione che il middleware ferma.
    /// </summary>
    [Fact]
    public async Task GetTiers_WithTheSessionOfAnUnverifiedUserPastTheGracePeriod_Is200()
    {
        await SeedPlansAsync();
        var token = await CreateUnverifiedUserPastGraceSessionAsync();
        var ct = TestContext.Current.CancellationToken;

        using var client = _hostFixture.Factory.CreateClient(
            new WebApplicationFactoryClientOptions { HandleCookies = false });

        using (var usage = TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, "/api/v1/users/me/usage", token))
        using (var blocked = await client.SendAsync(usage, ct))
        {
            var blockedBody = await blocked.Content.ReadAsStringAsync(ct);
            blocked.StatusCode.Should().Be(HttpStatusCode.Forbidden, blockedBody);
            blockedBody.Should().Contain("Email verification required");
        }

        using var request = TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, Route, token);
        using var response = await client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        JsonDocument.Parse(body).RootElement.EnumerateArray()
            .Select(t => t.GetProperty("name").GetString())
            .Should().Equal("free", "premium");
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

    /// <summary>Una PUT con la sessione di un admin; restituisce il corpo di un 200.</summary>
    private async Task<JsonElement> PutAsAdminAsync(string path, object body)
    {
        var ct = TestContext.Current.CancellationToken;
        string adminToken;
        using (var scope = _hostFixture.CreateScopeOnCurrentDatabase())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (_, adminToken) = await TestSessionHelper.CreateAdminSessionAsync(db, cancellationToken: ct);
        }

        using var admin = _hostFixture.Factory.CreateClient(
            new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var update = TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Put, path, adminToken, body);
        using var response = await admin.SendAsync(update, ct);
        var responseBody = await response.Content.ReadAsStringAsync(ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, responseBody);
        return JsonDocument.Parse(responseBody).RootElement.Clone();
    }

    /// <summary>
    /// La sessione di un utente che non ha verificato l'email e ha la grazia scaduta: quella che
    /// <c>EmailVerificationMiddleware</c> ferma con 403 sulle rotte non esenti.
    /// </summary>
    private async Task<string> CreateUnverifiedUserPastGraceSessionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var scope = _hostFixture.CreateScopeOnCurrentDatabase();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var (userId, token) = await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: ct);
        var user = await db.Set<UserEntity>().AsTracking().SingleAsync(u => u.Id == userId, ct);
        user.EmailVerified = false;
        user.VerificationGracePeriodEndsAt = DateTime.UtcNow.AddDays(-1);
        await db.SaveChangesAsync(ct);
        return token;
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
