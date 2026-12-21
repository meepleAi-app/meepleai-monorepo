using System.Net;
using Api.Infrastructure;
using Api.Models;
using Api.Services;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Moq;
using StackExchange.Redis;
using Xunit;
using Api.Tests.Infrastructure;

namespace Api.Tests.Routing;

/// <summary>
/// Endpoint contract test: verifies frontend API URLs resolve to backend routes.
///
/// Strategy:
/// - KnownRoutes: routes the frontend calls that MUST exist on the backend.
///   They should return 401 (unauthenticated) or any non-404/405, proving the route is registered.
/// - PendingBackendRoutes: routes the frontend calls but the backend has NOT yet implemented.
///   They must return 404/405; when they stop doing so, move them to KnownRoutes.
///
/// Uses a minimal in-process test server (no real DB, no containers) so this test
/// runs fast as part of the unit / CI pipeline without external dependencies.
///
/// See: endpoint-audit-2026-04-15, agentsClient.ts BACKEND MISSING annotations.
/// </summary>
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "Routing")]
public sealed class EndpointContractTests : IClassFixture<RouteContractTestFactory>
{
    private readonly HttpClient _client;

    public EndpointContractTests(RouteContractTestFactory factory)
    {
        _client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
    }

    // -----------------------------------------------------------------------
    // Known routes — frontend calls these, backend must have them registered.
    // Expected status: anything except 404 / 405 (typically 401 Unauthorized).
    // -----------------------------------------------------------------------
    public static IEnumerable<object[]> KnownRoutes()
    {
        // Auth
        yield return ["POST", "/api/v1/auth/login"];
        yield return ["POST", "/api/v1/auth/register"];
        yield return ["GET", "/api/v1/auth/me"];
        yield return ["GET", "/api/v1/auth/session/status"];

        // Library
        yield return ["GET", "/api/v1/library"];

        // PDF / ingest
        yield return ["GET", "/api/v1/pdfs/00000000-0000-0000-0000-000000000001/progress"];
        yield return ["POST", "/api/v1/ingest/pdf"];

        // Knowledge Base
        yield return ["GET", "/api/v1/knowledge-base/00000000-0000-0000-0000-000000000001/status"];
        yield return ["POST", "/api/v1/knowledge-base/search"];

        // Sessions
        yield return ["GET", "/api/v1/sessions/active"];
        yield return ["GET", "/api/v1/sessions/history"];

        // Chat
        yield return ["GET", "/api/v1/chat-threads"];
        yield return ["GET", "/api/v1/chat-threads/conversations"];             // #5367 «Le tue conversazioni»

        // Models
        yield return ["GET", "/api/v1/models"];

        // Games
        yield return ["GET", "/api/v1/games"];

        // Notifications
        yield return ["GET", "/api/v1/notifications"];

        // Wishlist
        yield return ["GET", "/api/v1/wishlist"];

        // Playlists
        yield return ["GET", "/api/v1/playlists"];

        // Play Records
        yield return ["GET", "/api/v1/play-records/history"];

        // Game Nights
        yield return ["GET", "/api/v1/game-nights"];

        // Agent Slots (Issue #417)

        // Agents (Issues #641/#647/#648/#650/#654/#655/#657/#658/#659 — handlers all implemented)
        yield return ["GET", "/api/v1/agents"];                                                                 // #641 Wave B.2
        yield return ["GET", "/api/v1/agents/00000000-0000-0000-0000-000000000001"];                            // #647 Phase γ.1
        yield return ["GET", "/api/v1/agents/00000000-0000-0000-0000-000000000001/status"];                     // #648 Phase γ.2
        yield return ["GET", "/api/v1/agents/00000000-0000-0000-0000-000000000001/configuration"];              // #657 Phase γ.4
        yield return ["GET", "/api/v1/agents/recent?limit=10"];                                                 // #650 Phase γ.3
        yield return ["GET", "/api/v1/agent-typologies"];                                                       // typology listing

        // Contact (public, no auth)
        yield return ["POST", "/api/v1/contact"];

        // Plan limits for /pricing (public, no auth — #4387)
        yield return ["GET", "/api/v1/tiers"];

        // Testing metrics for the admin dashboard (#3954: moved from /testing, where the client never called them)
        yield return ["GET", "/api/v1/admin/testing/accessibility"];
        yield return ["GET", "/api/v1/admin/testing/performance"];
        yield return ["GET", "/api/v1/admin/testing/e2e"];
    }

    // -----------------------------------------------------------------------
    // Pending routes — frontend calls these but NO backend implementation exists.
    // Expected status: 404 or 405 (route not registered).
    // When a route starts returning something else, move it to KnownRoutes!
    // -----------------------------------------------------------------------
    public static IEnumerable<object[]> PendingBackendRoutes()
    {
        // Agent CRUD — agentsClient.ts marks these as BACKEND MISSING (audit 2026-04-15).
        // Most agents routes have been promoted to KnownRoutes (Waves B.2/γ/δ/β.3). The
        // only remaining gap is the legacy `/configure` (PUT) endpoint — replaced by
        // PATCH /configuration in Issue #658 — left here to detect if a regression ever
        // re-introduces it under the old path.
        yield return ["PUT", "/api/v1/agents/00000000-0000-0000-0000-000000000001/configure", "configure agent (legacy path)"];
    }

    // -----------------------------------------------------------------------
    // Retired routes — REMOVED BY DECISION, not "not yet built".
    // Expected status: 404 or 405.
    //
    // Deliberately a third category rather than rows in PendingBackendRoutes:
    // "pending" reads as an invitation to implement, and these must not come
    // back. Issue #4138 — one system agent, configured by the admin and used by
    // everyone, so there is no user-facing agent creation to serve.
    // -----------------------------------------------------------------------
    public static IEnumerable<object[]> RetiredRoutes()
    {
        yield return ["GET", "/api/v1/admin/kb/games/00000000-0000-0000-0000-000000000001/feedback", "#4469 — per-game feedback list behind a hand-typed game UUID; GET /admin/kb/feedback filters by version and game"];
        yield return ["POST", "/api/v1/agents/user", "#4138 — user agent creation"];
        yield return ["PATCH", "/api/v1/game-sessions/00000000-0000-0000-0000-000000000001/agent/config", "#4618 — answered 204 and saved nothing (AgentSession.Config had no column); the configuration lives in the agent profile (ADR-095)"];
        yield return ["POST", "/api/v1/agents/create-with-setup", "#4138 — creation + library add + thread"];
        yield return ["POST", "/api/v1/agents/quick-create", "#4138 — 1-click Tutor creation"];
        yield return ["PUT", "/api/v1/agents/00000000-0000-0000-0000-000000000001/user", "#4138 — user-owned agent update"];
        yield return ["POST", "/api/v1/library/games/00000000-0000-0000-0000-000000000001/agent", "#4138 — per-game agent configuration (nothing on the answer path read it)"];
        yield return ["GET", "/api/v1/library/games/00000000-0000-0000-0000-000000000001/agent-config", "#4138 — per-game agent config read"];
        yield return ["PUT", "/api/v1/library/games/00000000-0000-0000-0000-000000000001/agent-config", "#4138 — per-game agent config write"];
        yield return ["POST", "/api/v1/library/games/00000000-0000-0000-0000-000000000001/agent-config", "#4138 — per-game agent config from the setup modal"];
        yield return ["GET", "/api/v1/user/agent-slots", "#4138 — per-user agent slot quota"];
        yield return ["PATCH", "/api/v1/agents/00000000-0000-0000-0000-000000000001/configuration", "#4138 — any user rewrote the shared agent's model; admins use PUT /admin/agent-definitions/{id}"];
        yield return ["DELETE", "/api/v1/agents/00000000-0000-0000-0000-000000000001", "#4138 — user-owned agent soft delete, with no ownership check"];
        yield return ["POST", "/api/v1/agents/00000000-0000-0000-0000-000000000001/restore", "#4138 — user-owned agent restore, with no ownership check"];
        yield return ["POST", "/api/v1/agents/00000000-0000-0000-0000-000000000001/start-testing", "#4138 — any user moved any agent's lifecycle; admin route kept"];
        yield return ["POST", "/api/v1/agents/00000000-0000-0000-0000-000000000001/publish", "#4138 — any user published any agent; admin route kept"];
        yield return ["POST", "/api/v1/agents/00000000-0000-0000-0000-000000000001/unpublish", "#4138 — any user could switch the system agent off; admin route kept"];
        yield return ["POST", "/api/v1/private-games/00000000-0000-0000-0000-000000000001/link-agent/00000000-0000-0000-0000-000000000001", "#4138 — per-game agent link on a private game"];
        yield return ["DELETE", "/api/v1/private-games/00000000-0000-0000-0000-000000000001/unlink-agent", "#4138 — per-game agent unlink on a private game"];
        yield return ["GET", "/api/v1/admin/kb/games/00000000-0000-0000-0000-000000000001/settings", "#4169 — per-game KB settings override: saved, never read by the answer path"];
        yield return ["PUT", "/api/v1/admin/kb/games/00000000-0000-0000-0000-000000000001/settings", "#4169 — per-game KB settings override: saved (with mismatched field names), never read"];
        yield return ["GET", "/api/v1/admin/budget", "#4169 — AppBudget: a second budget the LLM gateway never applied; the caps live in /admin/llm/config"];
        yield return ["PUT", "/api/v1/admin/budget", "#4169 — AppBudget: a second budget the LLM gateway never applied"];
        yield return ["GET", "/api/v1/admin/config/chat-history-limits", "#4212 — ChatHistory:*TierLimit keys: saved, never read by the runtime"];
        yield return ["PUT", "/api/v1/admin/config/chat-history-limits", "#4212 — ChatHistory:*TierLimit keys: saved, never read by the runtime"];
        yield return ["GET", "/api/v1/admin/config/game-library-limits", "#4212 — GameLibrary:*TierLimit keys: the quota read other keys; the limit is now the plan's MaxLibraryGames"];
        yield return ["PUT", "/api/v1/admin/config/game-library-limits", "#4212 — GameLibrary:*TierLimit keys: the quota read other keys; the limit is now the plan's MaxLibraryGames"];
        yield return ["GET", "/api/v1/users/00000000-0000-0000-0000-000000000001/chat-sessions/limit", "#4212 — chat session tier limit: it governed chat_sessions, which no page creates"];
        yield return ["GET", "/api/v1/admin/resources/tokens", "#4212 — token tiers and credits (Administration): a second per-user plan that never blocked a request; the plan is TierDefinition"];
        yield return ["GET", "/api/v1/admin/resources/tokens/consumption", "#4212 — token tiers and credits (Administration): a second per-user plan that never blocked a request; the plan is TierDefinition"];
        yield return ["GET", "/api/v1/admin/resources/tokens/tiers", "#4212 — token tiers and credits (Administration): a second per-user plan that never blocked a request; the plan is TierDefinition"];
        yield return ["GET", "/api/v1/admin/resources/tokens/top-consumers", "#4212 — token tiers and credits (Administration): a second per-user plan that never blocked a request; the plan is TierDefinition"];
        yield return ["PUT", "/api/v1/admin/resources/tokens/tiers/free", "#4212 — token tiers and credits (Administration): a second per-user plan that never blocked a request; the plan is TierDefinition"];
        yield return ["POST", "/api/v1/admin/resources/tokens/add-credits", "#4212 — token tiers and credits (Administration): a second per-user plan that never blocked a request; the plan is TierDefinition"];
        yield return ["GET", "/api/v1/budget/user/00000000-0000-0000-0000-000000000001", "#4212 — token tiers and credits (Administration): a second per-user plan that never blocked a request; the plan is TierDefinition"];        yield return ["POST", "/api/v1/live-sessions/00000000-0000-0000-0000-000000000001/scores/parse", "#4448 (A7) — dictated score parsing: replaced by the in-game assistant, no page mounted its only caller (ScoreAssistant)"];
        yield return ["POST", "/api/v1/live-sessions/00000000-0000-0000-0000-000000000001/scores/confirm", "#4448 (A7) — confirmation of a dictated score: same flow as scores/parse; host ratification of a guest proposal stays on scores/proposals/confirm"];
        yield return ["POST", "/api/v1/game-sessions/00000000-0000-0000-0000-000000000001/agent/chat", "#4448 (A7) — legacy in-game agent chat (ChatWithSessionAgent): replaced by the in-game assistant; no page mounted its consumers since #4156 D5"];
        yield return ["POST", "/api/v1/games/00000000-0000-0000-0000-000000000001/knowledge-base/link", "#4327 — cloned the VectorDocument of an indexed PDF for another game, which IX_vector_documents_PdfDocumentId rejects (23505) on every call; no page called it. A game's knowledge base is its own PDF (#4326, #4317)"];
        yield return ["POST", "/api/v1/agents/arbitro/validate", "#4403 (ADR-098) — move arbiter: no page called it, and it loaded any session by id without asking whose it was; the verdict lives in the live-session dispute"];
        yield return ["POST", "/api/v1/agents/arbitro/feedback", "#4403 (ADR-098) — move-arbiter beta feedback: wrote a row for any session id, with no ownership check"];
        yield return ["POST", "/api/v1/admin/agents/arbitro/generate-faq", "#4403 (ADR-098) — conflict FAQ generated from move-arbiter feedback"];
        yield return ["GET", "/api/v1/admin/agents/metrics/arbitro/beta", "#4403 (ADR-098) — move-arbiter beta metrics; GET /admin/agents/metrics stays"];
        yield return ["GET", "/api/v1/testing/accessibility", "#3954 — moved under /admin/testing, where the admin client calls it"];
        yield return ["GET", "/api/v1/testing/performance", "#3954 — moved under /admin/testing, where the admin client calls it"];
        yield return ["GET", "/api/v1/testing/e2e", "#3954 — moved under /admin/testing, where the admin client calls it"];
    }

    [Theory]
    [MemberData(nameof(RetiredRoutes))]
    public async Task RetiredRoute_ShouldStayUnmounted(string method, string url, string reason)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method is "POST" or "PUT" or "PATCH")
            request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");

        var response = await _client.SendAsync(request);

        Assert.True(
            response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
            $"Route {method} {url} answers {(int)response.StatusCode} {response.StatusCode}. " +
            $"It was retired ({reason}) and must not be re-mounted. If the decision changed, " +
            "amend the ADR for #4138 first, then move this row to KnownRoutes.");
    }

    [Theory]
    [MemberData(nameof(KnownRoutes))]
    public async Task KnownRoute_ShouldNotReturn404(string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method is "POST" or "PUT" or "PATCH")
            request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");

        var response = await _client.SendAsync(request);

        // Any status except 404/405 = route is registered (typically 401 unauthenticated)
        Assert.NotEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(PendingBackendRoutes))]
    public async Task PendingRoute_ShouldReturn404UntilImplemented(
        string method, string url, string description)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method is "POST" or "PUT" or "PATCH")
            request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");

        var response = await _client.SendAsync(request);

        // If this assertion starts FAILING, the route was implemented!
        // → Move the row from PendingBackendRoutes to KnownRoutes.
        Assert.True(
            response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
            $"Route {method} {url} ({description}) now returns {(int)response.StatusCode} {response.StatusCode}. " +
            "Backend implementation detected — move this entry from PendingBackendRoutes to KnownRoutes.");
    }
}

/// <summary>
/// Lightweight WebApplicationFactory for endpoint contract tests.
///
/// Uses SQLite InMemory instead of Postgres (no Testcontainers needed),
/// mocks all external services (Redis, embeddings, cache), and strips
/// hosted background services so startup is fast and dependency-free.
///
/// This factory is intentionally minimal: we only need the ASP.NET routing
/// pipeline to start so we can probe HTTP status codes.
/// </summary>
public sealed class RouteContractTestFactory : WebApplicationFactory<Program>
{
    static RouteContractTestFactory()
    {
        Environment.SetEnvironmentVariable("DISABLE_RATE_LIMITING", "true");
        Environment.SetEnvironmentVariable("RateLimiting__Enabled", "false");
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Testing");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // #3978 / REQ-AI-TEST-001 — guardia fail-closed sugli host AI a pagamento.
        // Questa factory era una delle sei (su otto che costruiscono un host) che NON la
        // installava: senza, una richiesta verso un provider a consumo USCIVA dalla macchina
        // e moriva con 401 lato provider, cioe il divieto valeva per fortuna, non per costruzione.
        builder.ConfigureServices(services => services.AddPaidAiHostGuard());

        builder.UseEnvironment("Testing");

        builder.ConfigureAppConfiguration((_, configBuilder) =>
        {
            configBuilder.Sources.Clear();
            configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                // Use SQLite InMemory — no external DB required
                ["ConnectionStrings:DefaultConnection"] = "DataSource=:memory:",
                ["ConnectionStrings:Postgres"] = "DataSource=:memory:",
                // JWT (required so auth middleware can start)
                ["Jwt:Secret"] = "contract-test-secret-key-minimum-32-characters-long",
                ["Jwt:Issuer"] = "MeepleAI-ContractTest",
                ["Jwt:Audience"] = "MeepleAI-ContractTest",
                // OpenRouter placeholder
                ["OpenRouter:ApiKey"] = "contract-test-key",
                ["OpenRouter:BaseUrl"] = "https://test.local",
                // Disable all external services
                ["BoardGameGeek:Enabled"] = "false",
                ["Embedding:Enabled"] = "false",
                ["Embedding:Url"] = "http://localhost:8000",
                ["Qdrant:Enabled"] = "false",
                ["Qdrant:Host"] = "localhost",
                ["Qdrant:Port"] = "6333",
                ["Redis:Enabled"] = "false",
                ["Redis:ConnectionString"] = "localhost:6379",
                // Session config
                ["Authentication:SessionManagement:SessionExpirationDays"] = "30",
                // Admin seed (skipped because hosted services are removed)
                ["Admin:Email"] = "admin@test.local",
                ["Admin:Password"] = "TestUnusualAdm123!",
                ["Admin:DisplayName"] = "Test Admin",
                ["INITIAL_ADMIN_EMAIL"] = "admin@test.local",
                ["INITIAL_ADMIN_PASSWORD"] = "TestUnusualAdm123!",
                ["INITIAL_ADMIN_DISPLAY_NAME"] = "Test Admin",
                // Observability off
                ["Observability:Enabled"] = "false",
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "",
                // Rate limiting off
                ["RateLimiting:Enabled"] = "false",
                // CORS
                ["Cors:Origins:0"] = "http://localhost:3000",
            });
        });

        builder.ConfigureServices(services =>
        {
            // Remove all background services — prevents startup failures for services
            // that need real DB / Redis / external endpoints.
            var hostedServiceDescriptors = services
                .Where(d => d.ServiceType == typeof(IHostedService))
                .ToList();
            foreach (var descriptor in hostedServiceDescriptors)
                services.Remove(descriptor);

            // Replace EF DbContext with SQLite InMemory (pgvector-free)
            services.RemoveAll<DbContextOptions<MeepleAiDbContext>>();
            services.RemoveAll<MeepleAiDbContext>();
            services.RemoveAll<IDomainEventCollector>();

            services.AddScoped<IDomainEventCollector, DomainEventCollector>();

            services.AddDbContext<MeepleAiDbContext>(options =>
            {
                options.UseSqlite("DataSource=:memory:");
                options.EnableSensitiveDataLogging();
            });
        });

        builder.ConfigureTestServices(services =>
        {
            // Mock Redis
            services.RemoveAll(typeof(IConnectionMultiplexer));
            var mockRedis = new Mock<IConnectionMultiplexer>();
            var mockDatabase = new Mock<IDatabase>();
            mockRedis.Setup(r => r.GetDatabase(It.IsAny<int>(), It.IsAny<object>()))
                     .Returns(mockDatabase.Object);
            services.AddSingleton(mockRedis.Object);

            // Mock embedding service
            services.RemoveAll(typeof(IEmbeddingService));
            services.AddScoped<IEmbeddingService>(_ => Mock.Of<IEmbeddingService>());

            // Pass-through hybrid cache (no Redis needed)
            services.RemoveAll(typeof(IHybridCacheService));
            services.AddScoped<IHybridCacheService, ContractTestHybridCacheService>();

            // Mock configuration service — returns sensible defaults
            services.RemoveAll(typeof(IConfigurationService));
            var mockConfigService = new Mock<IConfigurationService>();
            mockConfigService
                .Setup(c => c.GetValueAsync<bool?>(It.IsAny<string>(), It.IsAny<bool?>(), It.IsAny<string?>()))
                .ReturnsAsync((string _, bool? def, string? __) => def);
            mockConfigService
                .Setup(c => c.GetValueAsync<int?>(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string?>()))
                .ReturnsAsync((string _, int? def, string? __) => def);
            mockConfigService
                .Setup(c => c.GetValueAsync<string?>(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>()))
                .ReturnsAsync((string _, string? def, string? __) => def);
            mockConfigService
                .Setup(c => c.GetConfigurationByKeyAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((SystemConfigurationDto?)null);
            services.AddScoped<IConfigurationService>(_ => mockConfigService.Object);
        });
    }
}

/// <summary>
/// No-op IHybridCacheService: always executes the factory without caching.
/// </summary>
internal sealed class ContractTestHybridCacheService : IHybridCacheService
{
    public async Task<T> GetOrCreateAsync<T>(
        string cacheKey,
        Func<CancellationToken, Task<T>> factory,
        string[]? tags = null,
        TimeSpan? expiration = null,
        CancellationToken ct = default) where T : class
        => await factory(ct).ConfigureAwait(false);

    public Task RemoveAsync(string cacheKey, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task<int> RemoveByTagAsync(string tag, CancellationToken ct = default)
        => Task.FromResult(0);

    public Task<int> RemoveByTagsAsync(string[] tags, CancellationToken ct = default)
        => Task.FromResult(0);

    public Task<int> RemoveByTagAcrossReplicasAsync(string tag, CancellationToken ct = default)
        => Task.FromResult(0);

    public Task<HybridCacheStats> GetStatsAsync(CancellationToken ct = default)
        => Task.FromResult(new HybridCacheStats());
}
