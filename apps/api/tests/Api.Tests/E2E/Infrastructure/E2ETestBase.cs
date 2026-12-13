using Api.Infrastructure;
using Api.SharedKernel.Application.Services;
using Api.Tests.Infrastructure;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Moq;
using Pgvector.EntityFrameworkCore; // Issue #3547: Enable pgvector type mapping
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Xunit;

#pragma warning disable S1144 // Unused private types or members should be removed (DTOs for deserialization)

namespace Api.Tests.E2E.Infrastructure;

/// <summary>
/// Base class for E2E (End-to-End) tests using WebApplicationFactory with Testcontainers.
/// Provides full API integration testing with real database and services.
///
/// Issue #3023: Backend E2E Test Suite
///
/// Architecture:
/// - Static WebApplicationFactory shared across ALL E2E tests (avoids TestServer disposal issues)
/// - Static containers and database shared for all tests
/// - Each test gets its own HttpClient and DbContext instance
/// - Tests designed to be independent (unique emails, GUIDs per test)
/// - Migrations run once at first test initialization
///
/// Features:
/// - Full API pipeline testing (HTTP → Endpoints → Handlers → Database)
/// - Real PostgreSQL and Redis via Testcontainers
/// - Cookie-based and API key authentication helpers
/// - Automatic test data with unique identifiers
///
/// Usage:
/// [Collection("E2ETests")]
/// public class AuthenticationE2ETests : E2ETestBase
/// {
///     public AuthenticationE2ETests(E2ETestFixture fixture) : base(fixture) { }
///
///     [Fact]
///     public async Task RegisterAndLogin_ValidCredentials_Succeeds()
///     {
///         var email = $"test_{Guid.NewGuid():N}@example.com"; // Unique per test
///         var response = await Client.PostAsJsonAsync("/api/v1/auth/register", new { email, ... });
///         response.EnsureSuccessStatusCode();
///     }
/// }
/// </summary>
public abstract class E2ETestBase : IAsyncLifetime
{
#pragma warning disable S4487 // Field is stored for potential future fixture access patterns
    private readonly E2ETestFixture _fixture;
#pragma warning restore S4487
    private HttpClient? _client;
    private MeepleAiDbContext? _dbContext;

    protected HttpClient Client => _client ?? throw new InvalidOperationException("Client not initialized");
    protected WebApplicationFactory<Program> Factory => E2ESharedInfrastructure.Factory;

    /// <summary>
    /// Per-test DbContext for test assertions and data seeding.
    /// Uses the same database as the API for consistency.
    /// Each test gets its own instance to avoid change tracker issues.
    /// </summary>
    protected MeepleAiDbContext DbContext => _dbContext ?? throw new InvalidOperationException("DbContext not initialized");

    /// <summary>
    /// Unique test identifier for debugging and logging.
    /// </summary>
    protected virtual string TestClassName => GetType().Name.ToLowerInvariant();

    protected E2ETestBase(E2ETestFixture fixture)
    {
        _fixture = fixture;
    }

    public virtual async ValueTask InitializeAsync()
    {
        // Ensure static infrastructure is initialized
        await E2ESharedInfrastructure.EnsureInitializedAsync();

        // Create HttpClient from shared factory
        _client = E2ESharedInfrastructure.Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        // Create per-test DbContext (connected to shared database)
        _dbContext = E2ESharedInfrastructure.CreateDbContext();

        // Seed test data if needed by derived classes
        await SeedTestDataAsync();
    }

    public virtual async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _client = null;

        if (_dbContext != null)
        {
            await _dbContext.DisposeAsync();
            _dbContext = null;
        }
    }

    /// <summary>
    /// Override to seed test data before tests run.
    /// Called after initialization in InitializeAsync.
    /// Data persists in shared database between tests.
    /// </summary>
    protected virtual Task SeedTestDataAsync()
    {
        return Task.CompletedTask;
    }

    /// <summary>
    /// Registers a test user and returns the session token.
    /// Handles both cookie-based and response-based session extraction.
    /// </summary>
    protected async Task<(string SessionToken, Guid UserId)> RegisterUserAsync(
        string email,
        string password,
        string? displayName = null)
    {
        var payload = new
        {
            email,
            password,
            displayName = displayName ?? email.Split('@')[0],
            termsAccepted = true
        };

        var response = await Client.PostAsJsonAsync("/api/v1/auth/register", payload);
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<RegisterResponse>();

        // Extract session token from cookie
        var sessionToken = ExtractSessionCookie(response);

        return (sessionToken ?? throw new InvalidOperationException("Session token not found"), result!.User!.Id);
    }

    /// <summary>
    /// Gives <paramref name="userId"/> the <paramref name="role"/> on its <c>users</c> row. The role is read
    /// from the database on every request, so the session already opened needs no new login.
    /// </summary>
    /// <remarks>
    /// #5322: the helpers this replaces read the user with <c>FindAsync</c>, changed the role and saved. The
    /// context is NoTracking since #3881, so the entity was Detached and <c>SaveChangesAsync</c> wrote zero
    /// rows: the user stayed <c>user</c> and every admin route answered 403, which looked route-specific
    /// because the green tests accepted 403. The update goes straight to the row, and a count other than one
    /// fails here, not as a 403 further down.
    /// </remarks>
    protected async Task PromoteUserAsync(Guid userId, string role)
    {
        var updated = await DbContext.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.Role, role));

        if (updated != 1)
        {
            throw new InvalidOperationException(
                $"Promoting user {userId} to '{role}' updated {updated} rows instead of one.");
        }
    }

    /// <summary>
    /// Logs in a test user and returns the session token.
    /// </summary>
    protected async Task<(string SessionToken, Guid UserId)> LoginUserAsync(string email, string password)
    {
        var payload = new { email, password };

        var response = await Client.PostAsJsonAsync("/api/v1/auth/login", payload);
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<LoginResponse>();

        // Check if 2FA is required
        if (result?.RequiresTwoFactor is true)
        {
            throw new InvalidOperationException("2FA required - use LoginUserWith2FAAsync instead");
        }

        var sessionToken = ExtractSessionCookie(response);

        return (sessionToken ?? throw new InvalidOperationException("Session token not found"), result!.User!.Id);
    }

    /// <summary>
    /// Sets the session cookie for authenticated requests.
    /// </summary>
    protected void SetSessionCookie(string sessionToken)
    {
        Client.DefaultRequestHeaders.Remove("Cookie");
        Client.DefaultRequestHeaders.Add("Cookie", $"meepleai_session={sessionToken}");
    }

    /// <summary>
    /// Clears authentication cookies from the client.
    /// </summary>
    protected void ClearAuthentication()
    {
        Client.DefaultRequestHeaders.Remove("Cookie");
        Client.DefaultRequestHeaders.Remove("Authorization");
    }

    /// <summary>
    /// Sets API key authentication header.
    /// </summary>
    protected void SetApiKeyAuthentication(string apiKey)
    {
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", apiKey);
    }

    /// <summary>
    /// Asserts the response is successful (2xx). If the endpoint returned 500
    /// due to unconfigured external services (embedding, LLM, pgvector), the test
    /// is skipped with a descriptive message instead of silently passing.
    /// Uses xUnit v3's Assert.Skip() for dynamic test skipping.
    /// </summary>
    /// <summary>
    /// Restituisce status + corpo della risposta in una riga, per infilarla nel messaggio di
    /// un'asserzione fallita. Issue #3662.
    ///
    /// <para>
    /// 🔴 Perche' serve: quattro test E2E fallivano in CI con <c>403 Forbidden</c> su
    /// <c>POST /api/v1/ingest/pdf</c> — e in locale passavano, anche eseguendo l'intera selezione
    /// in blocco. La diagnosi si e' fermata li' perche' l'asserzione riportava <b>solo lo status
    /// code</b>: nessuna traccia del motivo. Un 403 senza corpo non dice se a rifiutare e' una
    /// policy, un middleware, un limite di configurazione o un feature flag.
    /// </para>
    /// <para>
    /// Il corpo e' troncato a 500 caratteri: basta per un ProblemDetails, non abbastanza per
    /// seppellire il log.
    /// </para>
    /// </summary>
    protected static async Task<string> DescribeResponseAsync(HttpResponseMessage response)
    {
        string body;
        try
        {
            body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            body = $"<corpo non leggibile: {ex.GetType().Name}>";
        }

        if (body.Length > 500)
        {
            body = body[..500] + "…";
        }

        return $"la risposta e' {(int)response.StatusCode} {response.StatusCode} con corpo: {body}";
    }

    /// <summary>
    /// Asserisce che la risposta sia un 2xx. Un errore è un <b>fallimento</b>, qualunque sia lo
    /// status.
    /// </summary>
    /// <remarks>
    /// <para>
    /// #4023 / spec R1.6 — questo metodo si chiamava
    /// <c>AssertSuccessOrSkipIfServiceUnavailable</c> e su un <c>500</c> faceva
    /// <c>Assert.Skip("… returned 500 (external service likely unavailable)")</c>.
    /// </para>
    /// <para>
    /// 🔴 Perché era sbagliato: un <c>500</c> è anche — e soprattutto — ciò che produce un <b>bug del
    /// prodotto</b>. Quel ramo nascondeva quindi esattamente i difetti che un test E2E esiste per
    /// trovare: una regressione che fa esplodere l'endpoint rendeva la suite <b>gialla invece che
    /// rossa</b>. L'assenza di un servizio non si deduce da una risposta ricevuta: si accerta prima,
    /// con <see cref="E2EServiceProbe.SkipUnlessHealthyAsync"/>, che interroga <c>/health</c> dell'app
    /// sotto test con lo stesso client.
    /// </para>
    /// <para>
    /// Il messaggio usa <see cref="DescribeResponseAsync"/>, che esiste dal #3662 proprio perché «un
    /// 403 senza corpo non dice se a rifiutare è una policy, un middleware, un limite di
    /// configurazione o un feature flag»: la stessa ragione vale per un 500.
    /// </para>
    /// </remarks>
    protected static async Task AssertSuccessAsync(
        HttpResponseMessage response,
        string context = "")
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var described = await DescribeResponseAsync(response).ConfigureAwait(false);
        Assert.Fail(
            $"{(string.IsNullOrEmpty(context) ? "la chiamata" : context)} non è riuscita: {described}" +
            $"{Environment.NewLine}Se il motivo è che un servizio non è disponibile in questo " +
            "ambiente, la via corretta NON è saltare qui: sonda il prerequisito in testa al test con " +
            "E2EServiceProbe.SkipUnlessHealthyAsync(Client, <check>, \"<come abilitarlo>\"). " +
            "Un errore del codice sotto test deve restare un fallimento.");
    }

    /// <summary>
    /// Extracts session cookie value from HTTP response.
    /// </summary>
    private static string? ExtractSessionCookie(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            foreach (var cookie in cookies)
            {
                if (cookie.StartsWith("meepleai_session=", StringComparison.OrdinalIgnoreCase))
                {
                    var value = cookie.Split(';')[0];
                    return value.Substring("meepleai_session=".Length);
                }
            }
        }

        return null;
    }

    // Response DTOs for deserialization
    private sealed record RegisterResponse(UserDto? User, DateTime? ExpiresAt);
    private sealed record LoginResponse(UserDto? User, DateTime? ExpiresAt, bool? RequiresTwoFactor, string? SessionToken);
    private sealed record UserDto(Guid Id, string Email, string DisplayName, string Role);
}

/// <summary>
/// Static shared infrastructure for E2E tests.
/// This ensures the WebApplicationFactory and containers persist for the entire test run,
/// avoiding ObjectDisposedException issues with xUnit's collection fixture lifecycle.
///
/// The infrastructure is lazily initialized on first access and never explicitly disposed
/// (relies on process termination for cleanup, which is fine for test runs).
/// </summary>
internal static class E2ESharedInfrastructure
{
    private const string E2EDatabaseName = "e2e_shared_test_db";

    private static readonly SemaphoreSlim InitLock = new(1, 1);
    private static SharedTestcontainersFixture? _testcontainers;
    private static E2EWebApplicationFactory? _factory;
    private static string? _databaseConnectionString;
    private static string? _redisConnectionString;
    private static bool _initialized;

    /// <summary>
    /// Shared WebApplicationFactory for all E2E tests.
    /// </summary>
    public static WebApplicationFactory<Program> Factory =>
        _factory ?? throw new InvalidOperationException("E2E infrastructure not initialized. Call EnsureInitializedAsync first.");

    /// <summary>
    /// Connection string for the shared E2E database.
    /// </summary>
    public static string DatabaseConnectionString =>
        _databaseConnectionString ?? throw new InvalidOperationException("E2E infrastructure not initialized. Call EnsureInitializedAsync first.");

    /// <summary>
    /// Ensures the E2E infrastructure is initialized.
    /// Thread-safe and idempotent - can be called multiple times safely.
    /// </summary>
    public static async Task EnsureInitializedAsync()
    {
        if (_initialized)
        {
            return;
        }

        await InitLock.WaitAsync();
        try
        {
            if (_initialized)
            {
                return;
            }

            // Disable rate limiting for E2E tests.
            // #3887: the authoritative switch is ["RateLimiting:Enabled"] = "false" in the in-memory
            // configuration below — WebApplicationExtensions reads it after Build() and skips
            // UseRateLimiter(). These process variables are kept only as defence in depth; they are
            // set once and never restored, so they open no window for a parallel collection.
            Environment.SetEnvironmentVariable("DISABLE_RATE_LIMITING", "true");
            Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "CI");

            // Disable ASP.NET Core built-in rate limiting via environment variable
            // This must be set BEFORE the WebApplicationFactory is created since AddRateLimitingServices
            // reads this config during service registration in Program.cs
            // Environment variables use __ as hierarchy separator
            Environment.SetEnvironmentVariable("RateLimiting__Enabled", "false");

            // Initialize shared Testcontainers fixture (PostgreSQL and Redis)
            _testcontainers = new SharedTestcontainersFixture();
            await _testcontainers.InitializeAsync();

            // Create a dedicated database for E2E tests
            _databaseConnectionString = await _testcontainers.CreateIsolatedDatabaseAsync(E2EDatabaseName);
            _redisConnectionString = _testcontainers.RedisConnectionString;

            // Create shared WebApplicationFactory once for all tests using a custom class (not fluent builder)
            // This avoids the derived factory lifecycle issues that can cause ObjectDisposedException
            _factory = new E2EWebApplicationFactory(_databaseConnectionString, _redisConnectionString);

            // Force server creation during initialization to catch any startup errors early
            // This also ensures the server is created before any tests run
            try
            {
                var server = _factory.Server;
                Console.WriteLine($"[E2E] TestServer created successfully. BaseAddress: {server.BaseAddress}");

                // Verify the service provider is accessible
                using var scope = server.Services.CreateScope();
                Console.WriteLine("[E2E] Service provider is accessible");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[E2E] ERROR: Failed to create TestServer: {ex}");
                throw;
            }

            // Run migrations once using a temporary DbContext
            using var dbContext = CreateDbContext();
            await dbContext.Database.MigrateAsync();

            // Seed SystemConfiguration rows required dagli endpoint sotto test. ConfigurationService
            // legge dal DB via CQRS, quindi impostare IConfiguration non basta: la riga deve esistere.
            //
            // Registration:PublicEnabled — RequirePublicRegistrationFilter fallisce chiuso (403) se
            // manca, e questo romperebbe ogni test che chiama RegisterUserAsync.
            //
            // Features.PdfUpload (#3662) — FeatureFlagService.IsEnabledAsync fa fail-safe a FALSE
            // quando la chiave non esiste, e HandleStandardUpload controlla il flag PRIMA
            // dell'autenticazione. In CI il database e' nuovo, quindi la riga non c'era e quattro
            // test ricevevano 403 con corpo `{"error":"feature_disabled"}` — sia da admin sia da
            // anonimo, il che spiega anche perche' il test del 401 ne riceveva 403. In locale
            // passavano perche' il DB di sviluppo la riga ce l'ha. Saltare quei test avrebbe
            // significato non verificare mai l'upload PDF in CI: e' il difetto che #3662 combatte,
            // non la sua cura.
            await SeedBoolConfigAsync(dbContext, "Registration:PublicEnabled", "Registration",
                "E2E test seed: enable public registration so RegisterUserAsync succeeds.");
            await SeedBoolConfigAsync(dbContext, "Features.PdfUpload", "Features",
                "E2E test seed (#3662): enable PDF upload so the ingest endpoint is reachable.");

            _initialized = true;
        }
        finally
        {
            InitLock.Release();
        }
    }

    /// <summary>
    /// Semina in modo idempotente una riga booleana di <c>SystemConfiguration</c>. Generalizzato in
    /// #3662: serviva la stessa cosa per un secondo flag, e due copie della stessa procedura — con
    /// la nota sul FK Restrict su <c>CreatedByUserId</c> — sarebbero invecchiate separatamente.
    /// </summary>
    private static async Task SeedBoolConfigAsync(
        MeepleAiDbContext dbContext,
        string key,
        string category,
        string description)
    {
        var exists = await dbContext
            .Set<Api.Infrastructure.Entities.SystemConfigurationEntity>()
            .AnyAsync(c => c.Key == key);

        if (exists)
        {
            return;
        }

        // F7 (auth security review): SystemConfiguration.CreatedByUserId is a
        // Restrict FK on users.Id. Seeding with Guid.Empty fails the FK as
        // soon as the column has a real users row to validate against
        // (post-Phase-A foundation migration). Seed a deterministic system
        // user FIRST and reuse its Id for the SystemConfiguration row, in
        // the SAME SaveChanges so both commit atomically.
        var systemUserId = await EnsureSystemSeederUserAsync(dbContext);

        dbContext.Set<Api.Infrastructure.Entities.SystemConfigurationEntity>().Add(
            new Api.Infrastructure.Entities.SystemConfigurationEntity
            {
                Id = Guid.NewGuid(),
                Key = key,
                Value = "true",
                ValueType = "bool",
                Description = description,
                Category = category,
                IsActive = true,
                RequiresRestart = false,
                Environment = "All",
                Version = 1,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                CreatedByUserId = systemUserId,
            });

        await dbContext.SaveChangesAsync();
    }

    /// <summary>
    /// F7 — idempotent seed of a deterministic system user that owns
    /// E2E-fixture-created SystemConfiguration rows. Uses a fixed GUID so
    /// repeated test runs reuse the same row instead of accumulating
    /// orphans. Returns the user's id.
    /// </summary>
    private static async Task<Guid> EnsureSystemSeederUserAsync(MeepleAiDbContext dbContext)
    {
        // Stable GUID generated once for this seeding path; do NOT reuse for
        // anything else. Email is namespaced under .invalid (RFC 6761) so it
        // can never collide with a real user.
        var systemUserId = new Guid("e2e1ed00-5eed-4e2e-aaaa-000000000001");
        const string systemUserEmail = "e2e-system-seeder@e2e.invalid";

        var exists = await dbContext.Users.AnyAsync(u => u.Id == systemUserId);
        if (exists)
        {
            return systemUserId;
        }

        var systemUser = new Api.Infrastructure.Entities.UserEntity
        {
            Id = systemUserId,
            Email = systemUserEmail,
            DisplayName = "E2E System Seeder",
            // Random base64 placeholder — this user can never log in
            // (they're not exposed via any auth surface; the column is
            // non-nullable post-Phase-A so a real string is needed).
            PasswordHash = "v1.0.placeholder.E2ESystemSeederNeverLogsIn",
            Role = "User",
            Tier = "free",
            CreatedAt = DateTime.UtcNow,
        };

        dbContext.Users.Add(systemUser);
        return systemUserId;
    }

    /// <summary>
    /// Creates a new DbContext connected to the shared E2E database.
    /// Each test should call this to get its own DbContext instance.
    /// </summary>
    public static MeepleAiDbContext CreateDbContext()
    {
        if (_databaseConnectionString == null)
        {
            throw new InvalidOperationException("E2E infrastructure not initialized. Call EnsureInitializedAsync first.");
        }

        var optionsBuilder = new DbContextOptionsBuilder<MeepleAiDbContext>();
        optionsBuilder.UseNpgsql(_databaseConnectionString, o => o.UseVector()); // Issue #3547: Enable pgvector type mapping
        optionsBuilder.ConfigureWarnings(warnings =>
            warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));

        var mockMediator = new Mock<IMediator>();
        var mockEventCollector = new Mock<IDomainEventCollector>();
        mockEventCollector
            .Setup(e => e.GetAndClearEvents())
            .Returns(new List<Api.SharedKernel.Domain.Interfaces.IDomainEvent>().AsReadOnly());

        return new MeepleAiDbContext(optionsBuilder.Options, mockMediator.Object, mockEventCollector.Object);
    }
}

/// <summary>
/// Custom WebApplicationFactory for E2E tests.
/// Using a concrete class instead of the fluent builder pattern avoids
/// derived factory lifecycle issues that can cause ObjectDisposedException.
///
/// IMPORTANT: This factory overrides Dispose to prevent premature disposal.
/// The TestServer should persist for the entire test run.
/// </summary>
internal sealed class E2EWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string _redisConnectionString;

    public E2EWebApplicationFactory(string connectionString, string redisConnectionString)
    {
        _connectionString = connectionString;
        _redisConnectionString = redisConnectionString;
    }

    /// <summary>
    /// Override Dispose to prevent the TestServer from being disposed.
    /// The factory is static and should persist for the entire test run.
    /// </summary>
    protected override void Dispose(bool disposing)
    {
        // Intentionally do NOT call base.Dispose() to prevent TestServer disposal.
        // The TestServer will be cleaned up when the process terminates.
        // This is the fix for ObjectDisposedException in E2E tests.
        // Disposal state not tracked - intentional for static factory pattern
    }

    /// <summary>
    /// Override DisposeAsync to prevent the TestServer from being disposed.
    /// The factory is static and should persist for the entire test run.
    /// </summary>
    public override ValueTask DisposeAsync()
    {
        // Intentionally do NOT call base.DisposeAsync() to prevent TestServer disposal.
        // The TestServer will be cleaned up when the process terminates.
        // Disposal state not tracked - intentional for static factory pattern
        return ValueTask.CompletedTask;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Use CI environment to bypass rate limiting middleware
        // The middleware checks for both env.EnvironmentName == "CI" and ASPNETCORE_ENVIRONMENT == "CI"
        builder.UseEnvironment("CI");

        builder.ConfigureAppConfiguration((context, config) =>
        {
            // Clear all configuration sources to ensure test config takes precedence
            config.Sources.Clear();

            var testConfig = new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _connectionString,
                ["ConnectionStrings:Redis"] = _redisConnectionString,
                ["Jwt:Secret"] = "test-secret-key-for-e2e-tests-minimum-32-characters-long",
                ["Jwt:Issuer"] = "MeepleAI-Test",
                ["Jwt:Audience"] = "MeepleAI-Test",
                // OpenRouter:BaseUrl is IGNORED by OpenRouterLlmClient (hardcoded openrouter.ai,
                // OpenRouterLlmClient.cs:67), so it does NOT prevent a real paid call. Real safeguards
                // are PaidAiHostGuard + TestFailingLlmService, registered below. REQ-AI-TEST-001.
                ["OpenRouter:ApiKey"] = "test-key",
                ["OpenRouter:BaseUrl"] = "https://test.local",
                ["BoardGameGeek:Enabled"] = "false",
                ["Embedding:Enabled"] = "false",
                ["Embedding:Url"] = "http://localhost:8000",
                ["Redis:Enabled"] = "true",
                ["Redis:ConnectionString"] = _redisConnectionString,
                ["Authentication:SessionManagement:SessionExpirationDays"] = "30",
                ["Admin:Email"] = "admin@test.local",
                ["Admin:Password"] = "TestUnusualAdm123!",
                ["Admin:DisplayName"] = "Test Admin",
                // CI environment admin seeding configuration
                ["INITIAL_ADMIN_EMAIL"] = "admin@test.local",
                ["INITIAL_ADMIN_PASSWORD"] = "TestUnusualAdm123!",
                ["INITIAL_ADMIN_DISPLAY_NAME"] = "Test Admin",
                ["Observability:Enabled"] = "false",
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "",
                // Disable rate limiting for E2E tests to prevent 429 errors
                ["RateLimiting:Enabled"] = "false"
            };

            config.AddInMemoryCollection(testConfig);
        });

        builder.ConfigureServices(services =>
        {
            // Remove all hosted services to prevent startup failures in test environment
            // Hosted services like CacheWarmingService, QualityReportService, etc. might fail
            // during startup and cause the host to dispose
            var hostedServiceDescriptors = services
                .Where(d => d.ServiceType == typeof(IHostedService))
                .ToList();
            foreach (var descriptor in hostedServiceDescriptors)
            {
                services.Remove(descriptor);
            }

            // #3887: rate limiting is disabled by ["RateLimiting:Enabled"] = "false" in this
            // factory's in-memory configuration, which WebApplicationExtensions reads after Build()
            // to decide whether to add UseRateLimiter() at all.

            // Remove any existing DbContext registrations first
            services.RemoveAll<DbContextOptions<MeepleAiDbContext>>();
            services.RemoveAll<MeepleAiDbContext>();
            services.RemoveAll<IDomainEventCollector>();

            // Register domain event collector (skipped in Testing environment by InfrastructureServiceExtensions)
            // Use AddScoped (not TryAddScoped) to ensure registration even if something partial existed
            services.AddScoped<IDomainEventCollector, DomainEventCollector>();

            services.AddDbContext<MeepleAiDbContext>((serviceProvider, options) =>
            {
                var configuration = serviceProvider.GetRequiredService<IConfiguration>();
                var connStr = configuration.GetConnectionString("DefaultConnection")
                    ?? throw new InvalidOperationException("DefaultConnection not configured");

                options.UseNpgsql(connStr, o => o.UseVector()); // Issue #3547: Enable pgvector type mapping
                options.ConfigureWarnings(warnings =>
                    warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
                // #5093: the work that waits for the commit, as in production. Without it, a deletion inside a
                // transaction fails loudly instead of deleting the file before the commit.
                options.AddInterceptors(serviceProvider.GetRequiredService<Api.Infrastructure.Persistence.AfterCommitWork>());
            });

            services.AddScoped<IDbContextMigrator, TestDbContextMigrator>();

            // REQ-AI-TEST-001: automated tests must not consume AI tokens. Fail-closed at two layers:
            // (1) PaidAiHostGuard blocks paid AI hosts at the HTTP layer; (2) TestFailingLlmService
            // replaces the real LLM service with a network-free deterministic fake.
            Api.Tests.Infrastructure.PaidAiHostGuardExtensions.AddFailClosedAiTestDoubles(services);
        });
    }
}

/// <summary>
/// xUnit fixture for E2E tests.
/// This is a minimal fixture that defers to the static E2ESharedInfrastructure.
/// The fixture itself doesn't manage the lifecycle - it just provides the interface
/// for xUnit collection fixtures while the actual infrastructure is static.
/// </summary>
public sealed class E2ETestFixture : IAsyncLifetime
{
    public async ValueTask InitializeAsync()
    {
        // Initialize the static shared infrastructure
        await E2ESharedInfrastructure.EnsureInitializedAsync();
    }

    public ValueTask DisposeAsync()
    {
        // Do NOT dispose the static infrastructure here.
        // It will be cleaned up when the process terminates.
        // This is intentional to avoid ObjectDisposedException issues.
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Interface for database migration abstraction in tests.
/// </summary>
internal interface IDbContextMigrator
{
    Task MigrateAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Test implementation of database migrator.
/// </summary>
internal sealed class TestDbContextMigrator : IDbContextMigrator
{
    private readonly MeepleAiDbContext _context;

    public TestDbContextMigrator(MeepleAiDbContext context)
    {
        _context = context;
    }

    public Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        return _context.Database.MigrateAsync(cancellationToken);
    }
}

/// <summary>
/// Collection definition for E2E tests.
/// All E2E test classes should use this collection to share the test fixture.
/// DisableParallelization ensures test classes run sequentially to avoid
/// database conflicts and race conditions.
/// </summary>
[CollectionDefinition("E2ETests", DisableParallelization = true)]
public class E2ETestCollection : ICollectionFixture<E2ETestFixture>
{
    // This class has no code, and is never created. Its purpose is simply
    // to be the place to apply [CollectionFixture<>] and all the
    // ICollectionFixture<> interfaces.
}
