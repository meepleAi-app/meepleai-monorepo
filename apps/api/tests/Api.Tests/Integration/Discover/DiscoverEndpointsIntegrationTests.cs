using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.Discover;

/// <summary>
/// La fixture di <see cref="DiscoverEndpointsIntegrationTests"/>.
/// </summary>
/// <remarks>
/// <para>
/// Ogni test semina il proprio catalogo e poi conta cio' che l'endpoint Discover restituisce: i
/// conteggi di un test vedrebbero le righe di un altro, quindi serve un database per test.
/// </para>
/// <para>
/// #4050. Il verdetto di isolamento e' stato stabilito leggendo gli ENDPOINT, non i nomi dei
/// test, e confermato da una refutazione ostile che cercava il falso negativo.
/// </para>
/// </remarks>
public sealed class DiscoverEndpointsIntegrationTestsHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "discover");

/// <summary>
/// Integration tests for the Wave 3 Phase 1 /discover quick-win endpoints
/// (Issue #805 / PR #732 §4.3.2-4.3.5):
///
/// <list type="number">
///   <item><c>GET /api/v1/catalog/games/new</c> — SharedGameCatalog BC, 1h cache</item>
///   <item><c>GET /api/v1/agents/popular</c> — GameManagement (KnowledgeBase) BC, 15min cache</item>
///   <item><c>GET /api/v1/kb-docs/recent</c> — KnowledgeBase BC, 5min cache</item>
/// </list>
///
/// All three follow the per-PR-#732-§3.4 empty-state contract: 200 with
/// <c>{ items: [] }</c> rather than 404. <c>limit</c> is clamped to <c>[1, 50]</c>
/// at the endpoint layer; the validator on the query enforces the same range
/// for the CQRS handler.
///
/// What is intentionally NOT verified here:
///   - Cache TTL / hit-vs-miss behaviour (the integration factory swaps in a
///     pass-through <c>TestHybridCacheService</c> that always invokes the
///     factory). Cache-key correctness is exercised in handler-level unit tests.
///   - Rate limiting (the integration factory disables the <c>BggSearch</c>
///     -family rate limiters to keep the suite fast and deterministic).
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Wave", "3-Phase-1")]
public sealed class DiscoverEndpointsIntegrationTests
    : IClassFixture<DiscoverEndpointsIntegrationTestsHostFixture>, IAsyncLifetime
{
    private readonly DiscoverEndpointsIntegrationTestsHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public DiscoverEndpointsIntegrationTests(DiscoverEndpointsIntegrationTestsHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    // #4050. L'host viene dalla fixture (una volta per classe); qui resta solo un database
    // clonato dal template, ~0,11s.
    //
    // 🔴 BeginTestAsync DEVE girare prima che _factory venga usato. I test aprono uno scope
    // come prima istruzione, e invertendo l'ordine il seed finirebbe nel database di avvio
    // mentre la richiesta HTTP legge quello per test: conteggi a zero, cioe' un fallimento
    // che somiglia a un bug dell'endpoint invece che a un errore di cablaggio.
    public async ValueTask InitializeAsync()
    {
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
        _client = _hostFixture.Client;
    }

    // Host, client e database appartengono alla fixture: disporli qui li toglierebbe
    // ai test successivi.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ──────────────────────────────────────────────────────────────────────
    //  GET /api/v1/catalog/games/new (PR #732 §4.3.2)
    // ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NewGames_WithoutAuth_ReturnsUnauthorized()
    {
        var response = await _client.GetAsync("/api/v1/catalog/games/new?limit=10");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task NewGames_WithEmptyCatalog_Returns200WithEmptyItems()
    {
        // PR #732 §3.4 — empty state is 200 with { items: [] }, not 404.
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/catalog/games/new?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task NewGames_SortedByCreatedAtDescending()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        // Seed 3 games with explicit, distinct CreatedAt timestamps so the test is
        // independent of insertion order or backing database tiebreak rules.
        var oldest = DateTime.UtcNow.AddDays(-30);
        var middle = DateTime.UtcNow.AddDays(-7);
        var newest = DateTime.UtcNow.AddDays(-1);
        await SeedSharedGameAsync(dbContext, "Old Game", createdAt: oldest);
        await SeedSharedGameAsync(dbContext, "Middle Game", createdAt: middle);
        await SeedSharedGameAsync(dbContext, "New Game", createdAt: newest);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/catalog/games/new?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var items = body.GetProperty("items");
        items.GetArrayLength().Should().Be(3);
        items[0].GetProperty("name").GetString().Should().Be("New Game");
        items[1].GetProperty("name").GetString().Should().Be("Middle Game");
        items[2].GetProperty("name").GetString().Should().Be("Old Game");
    }

    [Fact]
    public async Task NewGames_ExcludesSoftDeletedRows()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        await SeedSharedGameAsync(dbContext, "Visible", createdAt: DateTime.UtcNow.AddDays(-1));
        await SeedSharedGameAsync(
            dbContext,
            "Deleted",
            createdAt: DateTime.UtcNow,
            isDeleted: true);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/catalog/games/new?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var items = body.GetProperty("items");
        items.GetArrayLength().Should().Be(1);
        items[0].GetProperty("name").GetString().Should().Be("Visible");
    }

    /// <summary>
    /// #4659. Un utente autenticato qualunque apre la rail, e la card porta a un dettaglio che risponde 404
    /// per ciò che non è pubblicato: bozze, giochi in approvazione e archiviati restano fuori. Prima la rail
    /// filtrava solo i cancellati.
    /// </summary>
    [Fact]
    public async Task NewGames_ExcludesGamesThatAreNotPublished()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        var now = DateTime.UtcNow;
        await SeedSharedGameAsync(dbContext, "Published", createdAt: now.AddDays(-4));
        await SeedSharedGameAsync(dbContext, "Draft", createdAt: now.AddDays(-1), status: GameStatus.Draft);
        await SeedSharedGameAsync(dbContext, "Pending", createdAt: now.AddDays(-2), status: GameStatus.PendingApproval);
        await SeedSharedGameAsync(dbContext, "Archived", createdAt: now.AddDays(-3), status: GameStatus.Archived);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/catalog/games/new?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var items = body.GetProperty("items");
        items.GetArrayLength().Should().Be(1);
        items[0].GetProperty("name").GetString().Should().Be("Published");
    }

    [Fact]
    public async Task NewGames_RespectsLimitParameter()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        for (var i = 0; i < 5; i++)
        {
            await SeedSharedGameAsync(
                dbContext,
                $"Game {i}",
                createdAt: DateTime.UtcNow.AddMinutes(-i));
        }

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/catalog/games/new?limit=2",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("items").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task NewGames_ClampsExcessiveLimitTo50()
    {
        // PR #732 §3.3 caps page size at 50; the endpoint silently clamps a
        // larger request rather than returning 400 (UI-friendly behaviour).
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);
        await SeedSharedGameAsync(dbContext, "Solo", createdAt: DateTime.UtcNow);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/catalog/games/new?limit=200",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        // Only 1 game exists, but the request wouldn't 400 with limit=200.
        body.GetProperty("items").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task NewGames_ProjectsExpectedFieldShape()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        // The game carries a value only in the #2123 tombstone column, and no stored cover.
        await SeedSharedGameAsync(
            dbContext,
            "Wingspan",
            createdAt: DateTime.UtcNow.AddDays(-2),
            yearPublished: 2019,
            imageUrl: "https://example.com/wingspan.jpg");

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/catalog/games/new?limit=1",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var item = body.GetProperty("items")[0];
        item.GetProperty("id").GetString().Should().NotBeNullOrEmpty();
        item.GetProperty("name").GetString().Should().Be("Wingspan");
        item.GetProperty("year").GetInt32().Should().Be(2019);
        // #4085: `imageUrl` is the cover resolved from storage, never the tombstone column.
        // This test asserted the opposite and went red when the projection was corrected;
        // the resolved-cover case is in GetNewGamesQueryHandlerTests, where storage is a double.
        item.TryGetProperty("imageUrl", out var imageUrl).Should().BeTrue();
        imageUrl.ValueKind.Should().Be(
            JsonValueKind.Null,
            "a game with no stored cover has no image: the tombstone URL must not reach the response");
        item.GetProperty("createdAt").GetDateTime().Should().BeCloseTo(
            DateTime.UtcNow.AddDays(-2),
            TimeSpan.FromMinutes(1));
        // Publisher is nullable in the contract — no publishers seeded here.
        item.TryGetProperty("publisher", out var publisher).Should().BeTrue();
        publisher.ValueKind.Should().Be(JsonValueKind.Null);
    }

    // ──────────────────────────────────────────────────────────────────────
    //  GET /api/v1/agents/popular (PR #732 §4.3.3)
    // ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task PopularAgents_WithoutAuth_ReturnsUnauthorized()
    {
        var response = await _client.GetAsync("/api/v1/agents/popular?limit=10");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task PopularAgents_WithEmptyCatalog_Returns200WithEmptyItems()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/agents/popular?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task PopularAgents_OnlyReturnsActiveAgents()
    {
        // The handler reads from GetAllActiveAsync — inactive agents must not surface.
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);
        await TestSessionHelper.SeedAgentDefinitionsAsync(dbContext, activeCount: 2, inactiveCount: 3);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/agents/popular?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("items").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task PopularAgents_DtoExposesInstallCountZeroV1()
    {
        // Schema reality v1 carryover (Gate B): there is no AgentInstallation
        // entity, so installCount must always be 0 in the wire response.
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);
        await TestSessionHelper.SeedAgentDefinitionsAsync(dbContext, activeCount: 1, inactiveCount: 0);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/agents/popular?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var item = body.GetProperty("items")[0];
        item.GetProperty("installCount").GetInt32().Should().Be(0);
        item.GetProperty("invocationCount").GetInt32().Should().Be(0);
        item.GetProperty("name").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task PopularAgents_PopulatesGameNameWhenLinkedToGame()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        var gameId = await TestSessionHelper.SeedSharedGameAsync(dbContext, "Catan");
        await TestSessionHelper.SeedAgentDefinitionsAsync(
            dbContext,
            activeCount: 1,
            inactiveCount: 0,
            gameId: gameId);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/agents/popular?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var item = body.GetProperty("items")[0];
        item.GetProperty("gameId").GetGuid().Should().Be(gameId);
        item.GetProperty("gameName").GetString().Should().Be("Catan");
    }

    [Fact]
    public async Task PopularAgents_RespectsLimitParameter()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);
        await TestSessionHelper.SeedAgentDefinitionsAsync(dbContext, activeCount: 5, inactiveCount: 0);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/agents/popular?limit=2",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("items").GetArrayLength().Should().Be(2);
    }

    // ──────────────────────────────────────────────────────────────────────
    //  GET /api/v1/kb-docs/recent (PR #732 §4.3.5)
    // ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RecentKbDocs_WithoutAuth_ReturnsUnauthorized()
    {
        var response = await _client.GetAsync("/api/v1/kb-docs/recent?limit=10");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RecentKbDocs_WithEmptyCatalog_Returns200WithEmptyItems()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/kb-docs/recent?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task RecentKbDocs_OnlyReturnsReadyDocs()
    {
        // PR #732 §4.3.5 spec — exclude in-flight ingests and failed ones. #5288: by their index — a PDF still
        // extracting, or failed, has no searchable index.
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        await SeedPdfDocumentAsync(
            dbContext,
            userId,
            fileName: "ready.pdf",
            processingState: "Ready",
            processedAt: DateTime.UtcNow.AddHours(-1));
        await SeedPdfDocumentAsync(
            dbContext,
            userId,
            fileName: "extracting.pdf",
            processingState: "Extracting",
            processedAt: null);
        // A first ingest that failed while indexing leaves its vector_document, failed (#5288).
        await SeedPdfDocumentAsync(
            dbContext,
            userId,
            fileName: "failed.pdf",
            processingState: "Failed",
            processedAt: null,
            hasIndex: true,
            indexStatus: "failed");

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/kb-docs/recent?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var items = body.GetProperty("items");
        items.GetArrayLength().Should().Be(1);
        items[0].GetProperty("title").GetString().Should().Be("ready");
    }

    [Fact]
    [Trait("Issue", "5288")]
    public async Task RecentKbDocs_ListsTheSearchableIndexes_NotTheReadyState()
    {
        // #5288: «recently indexed» is a searchable index (KbIndex), whatever the PDF's state. A Ready PDF with no index
        // (a seed, a share-request copy waiting for its job), an empty index or a PDF taken out of the search is nothing
        // the answers read; a PDF back in the queue for a reindex keeps its index, and the search still reads it.
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        await SeedPdfDocumentAsync(dbContext, userId, fileName: "indexed.pdf",
            processingState: "Ready", processedAt: DateTime.UtcNow.AddHours(-1));
        await SeedPdfDocumentAsync(dbContext, userId, fileName: "reindexing.pdf",
            processingState: "Pending", processedAt: DateTime.UtcNow.AddHours(-2), hasIndex: true);
        await SeedPdfDocumentAsync(dbContext, userId, fileName: "no-index.pdf",
            processingState: "Ready", processedAt: DateTime.UtcNow.AddHours(-3), hasIndex: false);
        await SeedPdfDocumentAsync(dbContext, userId, fileName: "empty-index.pdf",
            processingState: "Ready", processedAt: DateTime.UtcNow.AddHours(-4), indexChunks: 0);
        await SeedPdfDocumentAsync(dbContext, userId, fileName: "taken-out.pdf",
            processingState: "Ready", processedAt: DateTime.UtcNow.AddHours(-5), isActiveForRag: false);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/kb-docs/recent?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString())
            .Should().Equal("indexed", "reindexing");
    }

    [Fact]
    [Trait("Issue", "5324")]
    public async Task RecentKbDocs_DatesADocumentByItsFirstIndex_NotByAReindexAReembeddingOrAnImport()
    {
        // #5324: the feed dates an index by its first completion, as the catalog's «new this week» does. #5288 dated a
        // Ready PDF by its ProcessedAt, which a completed reindex writes again and a RAG import leaves empty (the
        // upload date stood in, the import's own). A reindex that failed stamps the PDF with the failure and keeps the
        // old index; a re-embedding (VectorReembeddingService) rewrites the index's IndexedAt.
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);
        var oldIndex = DateTime.UtcNow.AddDays(-30);
        var reindexedFirst = DateTime.UtcNow.AddDays(-20);

        await SeedPdfDocumentAsync(dbContext, userId, fileName: "failed-reindex.pdf",
            processingState: "Failed", processedAt: DateTime.UtcNow.AddMinutes(-5), hasIndex: true, indexedAt: oldIndex);
        await SeedPdfDocumentAsync(dbContext, userId, fileName: "indexed-yesterday.pdf",
            processingState: "Ready", processedAt: DateTime.UtcNow.AddDays(-1));
        await SeedPdfDocumentAsync(dbContext, userId, fileName: "re-embedded.pdf",
            processingState: "Ready", processedAt: DateTime.UtcNow.AddDays(-10), indexedAt: DateTime.UtcNow.AddMinutes(-1),
            firstIndexedAt: DateTime.UtcNow.AddDays(-10));
        await SeedPdfDocumentAsync(dbContext, userId, fileName: "reindexed-today.pdf",
            processingState: "Ready", processedAt: DateTime.UtcNow.AddMinutes(-2), firstIndexedAt: reindexedFirst);
        await SeedPdfDocumentAsync(dbContext, userId, fileName: "imported.pdf",
            processingState: "Ready", processedAt: null, hasIndex: true, indexedAt: DateTime.UtcNow.AddMinutes(-1),
            firstIndexedAt: DateTime.UtcNow.AddDays(-15));

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/kb-docs/recent?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("title").GetString())
            .Should().Equal("indexed-yesterday", "re-embedded", "imported", "reindexed-today", "failed-reindex");
        items[3].GetProperty("lastIngestedAt").GetDateTime().ToUniversalTime()
            .Should().BeCloseTo(reindexedFirst, TimeSpan.FromSeconds(1));
        items[4].GetProperty("lastIngestedAt").GetDateTime().ToUniversalTime()
            .Should().BeCloseTo(oldIndex, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task RecentKbDocs_OmitsAUsersNonPublicUpload()
    {
        // #5281: the feed is one cached list for everyone; a user's own upload answers only them, so it is not listed.
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        await SeedPdfDocumentAsync(
            dbContext,
            userId,
            fileName: "public.pdf",
            processingState: "Ready",
            processedAt: DateTime.UtcNow.AddHours(-1));
        await SeedPdfDocumentAsync(
            dbContext,
            userId,
            fileName: "own-upload.pdf",
            processingState: "Ready",
            processedAt: DateTime.UtcNow.AddMinutes(-30),
            isPublic: false);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/kb-docs/recent?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var items = body.GetProperty("items");
        items.GetArrayLength().Should().Be(1);
        items[0].GetProperty("title").GetString().Should().Be("public");
    }

    [Fact]
    public async Task RecentKbDocs_SortedByLastIngestedAtDescending()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        await SeedPdfDocumentAsync(
            dbContext,
            userId,
            fileName: "oldest.pdf",
            processingState: "Ready",
            processedAt: DateTime.UtcNow.AddDays(-7));
        await SeedPdfDocumentAsync(
            dbContext,
            userId,
            fileName: "newest.pdf",
            processingState: "Ready",
            processedAt: DateTime.UtcNow.AddHours(-1));
        await SeedPdfDocumentAsync(
            dbContext,
            userId,
            fileName: "middle.pdf",
            processingState: "Ready",
            processedAt: DateTime.UtcNow.AddDays(-2));

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/kb-docs/recent?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var items = body.GetProperty("items");
        items.GetArrayLength().Should().Be(3);
        items[0].GetProperty("title").GetString().Should().Be("newest");
        items[1].GetProperty("title").GetString().Should().Be("middle");
        items[2].GetProperty("title").GetString().Should().Be("oldest");
    }

    [Fact]
    public async Task RecentKbDocs_MapsDocumentCategoryToWireDocType()
    {
        // Rulebook → "rulebook", Errata → "errata", anything else → "guide"
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        await SeedPdfDocumentAsync(
            dbContext,
            userId,
            fileName: "rules.pdf",
            processingState: "Ready",
            processedAt: DateTime.UtcNow.AddMinutes(-10),
            documentCategory: "Rulebook");
        await SeedPdfDocumentAsync(
            dbContext,
            userId,
            fileName: "errata.pdf",
            processingState: "Ready",
            processedAt: DateTime.UtcNow.AddMinutes(-5),
            documentCategory: "Errata");
        await SeedPdfDocumentAsync(
            dbContext,
            userId,
            fileName: "expansion.pdf",
            processingState: "Ready",
            processedAt: DateTime.UtcNow.AddMinutes(-1),
            documentCategory: "Expansion");

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/kb-docs/recent?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var items = body.GetProperty("items");
        // Newest first: expansion → errata → rules.
        items[0].GetProperty("docType").GetString().Should().Be("guide");
        items[1].GetProperty("docType").GetString().Should().Be("errata");
        items[2].GetProperty("docType").GetString().Should().Be("rulebook");
    }

    [Fact]
    public async Task RecentKbDocs_StripsTrailingPdfFromTitle()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        await SeedPdfDocumentAsync(
            dbContext,
            userId,
            fileName: "Catan Rulebook.pdf",
            processingState: "Ready",
            processedAt: DateTime.UtcNow.AddMinutes(-1));

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/kb-docs/recent?limit=1",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("items")[0].GetProperty("title").GetString().Should().Be("Catan Rulebook");
    }

    [Fact]
    public async Task RecentKbDocs_RespectsLimitParameter()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        for (var i = 0; i < 5; i++)
        {
            await SeedPdfDocumentAsync(
                dbContext,
                userId,
                fileName: $"doc-{i}.pdf",
                processingState: "Ready",
                processedAt: DateTime.UtcNow.AddMinutes(-i));
        }

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/kb-docs/recent?limit=2",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("items").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task RecentKbDocs_PopulatesGameNameAndChunkCount()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);

        var gameId = await TestSessionHelper.SeedSharedGameAsync(dbContext, "Wingspan");
        // VectorDocumentEntity drives the chunkCount projection.
        await SeedPdfDocumentAsync(
            dbContext,
            userId,
            fileName: "wingspan-rules.pdf",
            processingState: "Ready",
            processedAt: DateTime.UtcNow.AddMinutes(-10),
            sharedGameId: gameId,
            indexChunks: 47);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get,
            "/api/v1/kb-docs/recent?limit=10",
            sessionToken);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var item = body.GetProperty("items")[0];
        item.GetProperty("gameId").GetGuid().Should().Be(gameId);
        item.GetProperty("gameName").GetString().Should().Be("Wingspan");
        item.GetProperty("chunkCount").GetInt32().Should().Be(47);
    }

    // ──────────────────────────────────────────────────────────────────────
    //  Test helpers
    // ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Test-scope SharedGame seeder that lets the caller specify <c>CreatedAt</c>
    /// (the canonical <see cref="TestSessionHelper.SeedSharedGameAsync"/> hardcodes
    /// <c>DateTime.UtcNow</c>, which is unsuitable for sort-order assertions).
    /// </summary>
    private static async Task<Guid> SeedSharedGameAsync(
        MeepleAiDbContext dbContext,
        string title,
        DateTime createdAt,
        int yearPublished = 0,
        string? imageUrl = null,
        bool isDeleted = false,
        GameStatus status = GameStatus.Published)
    {
        var id = Guid.NewGuid();
        dbContext.SharedGames.Add(new SharedGameEntity
        {
            Id = id,
            Title = title,
            Description = "Integration test game",
            ImageUrl = imageUrl ?? string.Empty,
            ThumbnailUrl = string.Empty,
            YearPublished = yearPublished,
            MinPlayers = 2,
            MaxPlayers = 4,
            PlayingTimeMinutes = 45,
            MinAge = 8,
            Status = (int)status,
            CreatedBy = Guid.NewGuid(),
            CreatedAt = createdAt,
            IsDeleted = isDeleted
        });
        await dbContext.SaveChangesAsync();
        dbContext.ChangeTracker.Clear();
        return id;
    }

    private static async Task<Guid> SeedPdfDocumentAsync(
        MeepleAiDbContext dbContext,
        Guid uploadedByUserId,
        string fileName,
        string processingState,
        DateTime? processedAt,
        string documentCategory = "Rulebook",
        Guid? sharedGameId = null,
        bool isPublic = true,
        bool? hasIndex = null,
        int indexChunks = 3,
        string indexStatus = KbIndex.CompletedStatus,
        DateTime? indexedAt = null,
        bool isActiveForRag = true,
        DateTime? firstIndexedAt = null)
    {
        var id = Guid.NewGuid();
        dbContext.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = id,
            SharedGameId = sharedGameId, // honor caller-supplied FK (parameter was declared but unused)
            // #5281: the feed is one list for everyone, so it shows only public PDFs: the catalog's KB, as staff uploads
            // are born. A user's own upload stays out of it.
            IsPublic = isPublic,
            FileName = fileName,
            FilePath = $"/uploads/{id}.pdf",
            FileSizeBytes = 1024,
            UploadedByUserId = uploadedByUserId,
            UploadedAt = (processedAt ?? DateTime.UtcNow).AddMinutes(-1),
            ProcessingState = processingState,
            ProcessedAt = processedAt,
            DocumentCategory = documentCategory,
            Language = "en",
            IsActiveForRag = isActiveForRag
        });
        // #5288: the feed lists the PDFs with a searchable index (KbIndex), not the Ready state. A Ready PDF gets one by
        // default, as the pipeline gives it; hasIndex says otherwise either way (a reindex in the queue keeps its index,
        // a first ingest that failed while indexing leaves a failed one).
        if (hasIndex ?? processingState == "Ready")
        {
            dbContext.VectorDocuments.Add(new VectorDocumentEntity
            {
                Id = Guid.NewGuid(),
                PdfDocumentId = id,
                SharedGameId = sharedGameId,
                ChunkCount = indexChunks,
                IndexingStatus = indexStatus,
                IndexedAt = indexedAt ?? processedAt ?? DateTime.UtcNow,
                // #5324: unless a case says otherwise, the index was written once, so its first date is its last.
                FirstIndexedAt = firstIndexedAt ?? indexedAt ?? processedAt ?? DateTime.UtcNow,
            });
        }
        await dbContext.SaveChangesAsync();
        dbContext.ChangeTracker.Clear();
        return id;
    }
}
