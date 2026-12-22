using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Enhancements;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.KnowledgeBase;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Infrastructure.Seeders;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Api.Tests.Integration.KnowledgeBase;

/// <summary>
/// Host e database per classe, e un <see cref="IRaptorIndexer"/> finto che registra i PDF che riceve al posto
/// dell'LLM. 🔴 Vive quanto la classe: accumula i PDF di tutti i test, che quindi guardano solo i propri id.
/// </summary>
public sealed class RaptorRebuildAuthorizationHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "raptor_rebuild_authz")
{
    internal RecordingRaptorIndexer Indexer { get; } = new();

    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IRaptorIndexer>();
            services.AddSingleton<IRaptorIndexer>(Indexer);
        }));
}

/// <summary>Un <see cref="IRaptorIndexer"/> che non chiama nessun modello: registra il PDF e restituisce un riassunto.</summary>
internal sealed class RecordingRaptorIndexer : IRaptorIndexer
{
    private readonly ConcurrentQueue<Guid> _pdfs = new();

    /// <summary>I PDF ricevuti da quando la classe è partita.</summary>
    public IReadOnlyCollection<Guid> Pdfs => _pdfs.ToArray();

    public Task<RaptorTreeResult> BuildTreeAsync(
        Guid pdfDocumentId, Guid gameId, IReadOnlyList<string> chunks, int maxLevels, CancellationToken ct)
    {
        _pdfs.Enqueue(pdfDocumentId);
        return Task.FromResult(new RaptorTreeResult(
            TotalNodes: 1, Levels: 1, Summaries: [new RaptorSummaryNode(1, 0, RaptorRebuildAuthorizationEndpointTests.FreshSummary, chunks.Count)]));
    }
}

/// <summary>
/// #5341: <c>POST /api/v1/games/{gameId}/kb/raptor/rebuild</c> riscrive i riassunti RAPTOR di un gioco, con chiamate
/// LLM dentro la richiesta. Lo guardava il cancello di LETTURA del RAG (B6), che ammette chiunque su un gioco con RAG
/// pubblico e chiunque si dichiari proprietario, e poi il piano, che fa passare ogni utente premium; e i PDF erano tutti
/// quelli con chunk sull'id del gioco, compresi gli upload privati degli altri. Ora la regola del reindex (#5332): sul
/// catalogo un editor o sopra, su un gioco privato il suo proprietario e nessun altro; poi il piano; i PDF sono quelli
/// della KB (<c>KbReindexScope.Pdfs</c>).
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5341")]
public sealed class RaptorRebuildAuthorizationEndpointTests : IClassFixture<RaptorRebuildAuthorizationHostFixture>
{
    internal const string FreshSummary = "Fresh summary.";
    private const string OldSummary = "Old summary.";

    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;
    private readonly RecordingRaptorIndexer _indexer;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public RaptorRebuildAuthorizationEndpointTests(RaptorRebuildAuthorizationHostFixture host)
    {
        _factory = host.Factory;
        _client = host.Client;
        _indexer = host.Indexer;
    }

    [Fact]
    public async Task ThePrivateGameOwner_IsAdmitted()
    {
        var (ownerId, token) = await SessionAsync("user", "premium");
        var game = await PrivateGameAsync(ownerId);

        var response = await RebuildAsync(game.Id, token);

        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, body);
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("status").GetString().Should().Be("completed");
        // A summary row hangs off a catalog game (FK on shared_games): a private game's cannot be stored, so its text
        // is not sent to the model either. Before #5341 the rebuild found no PDF of a private game.
        json.RootElement.GetProperty("pdfCount").GetInt32().Should().Be(0);
        _indexer.Pdfs.Should().NotIntersectWith(game.Pdfs);
    }

    [Fact]
    public async Task APremiumUser_CannotRebuildSomeoneElsesPrivateGame()
    {
        var (ownerId, _) = await SessionAsync("user", "premium");
        var game = await PrivateGameAsync(ownerId);
        var (_, token) = await SessionAsync("user", "premium");

        var response = await RebuildAsync(game.Id, token);

        await ShouldBeRefusedAsync(response, game);
    }

    [Fact]
    public async Task AnAdmin_CannotRebuildSomeoneElsesPrivateGame()
    {
        var (ownerId, _) = await SessionAsync("user", "premium");
        var game = await PrivateGameAsync(ownerId);
        var (_, token) = await SessionAsync("admin", "free");

        var response = await RebuildAsync(game.Id, token);

        await ShouldBeRefusedAsync(response, game);
    }

    [Fact]
    public async Task APremiumUserWhoIsNotStaff_CannotRebuildACatalogGame_EvenWithPublicRag()
    {
        var game = await CatalogGameAsync();
        var (_, token) = await SessionAsync("user", "premium");

        var response = await RebuildAsync(game.Id, token);

        await ShouldBeRefusedAsync(response, game);
    }

    [Fact]
    public async Task APremiumUserWhoDeclaredOwnership_CannotRebuildACatalogGame()
    {
        // Dichiararsi proprietari è self-service (libreria, poi declare-ownership): il cancello di lettura lo ammetteva.
        var game = await CatalogGameAsync();
        var (userId, token) = await SessionAsync("user", "premium");
        await WithDbAsync(db => TestSessionHelper.SeedOwnedLibraryGameAsync(db, userId, game.Id));

        var response = await RebuildAsync(game.Id, token);

        await ShouldBeRefusedAsync(response, game);
    }

    [Fact]
    public async Task AnEditorOnTheFreePlan_RebuildsACatalogGame()
    {
        // The plan gate stays after the rule, and does not stop the staff: an editor resolves to the unlimited plan.
        var game = await CatalogGameAsync();
        var (_, token) = await SessionAsync("editor", "free");

        var response = await RebuildAsync(game.Id, token);

        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, body);
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("status").GetString().Should().Be("completed");
        json.RootElement.GetProperty("pdfCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task TheRebuildOfACatalogGame_TouchesItsPublicPdfOnly()
    {
        var game = await CatalogGameAsync();
        var (_, token) = await SessionAsync("editor", "free");

        var response = await RebuildAsync(game.Id, token);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        _indexer.Pdfs.Should().Contain(game.PublicPdf);
        _indexer.Pdfs.Should().NotContain(game.PrivateUpload,
            "another user's private upload on the game answers only them: its text is not the staff's to send to the model");
        _indexer.Pdfs.Should().NotContain(game.LegacyPdf, "a private game's PDF that also carries the catalog id is not the catalog's");

        var summaries = await SummariesOfAsync(game.Id);
        summaries[game.PublicPdf].Should().Equal(new[] { FreshSummary }, "the rebuilt PDF loses its old summary for the new one");
        summaries[game.PrivateUpload].Should().Equal(new[] { OldSummary }, "only the PDFs rebuilt lose their summaries");
        summaries[game.LegacyPdf].Should().Equal(new[] { OldSummary });
    }

    [Fact]
    public async Task TheOwnerOfAPrivateGameOnTheFreePlan_IsStoppedByThePlan()
    {
        // The plan gate stays, after the rule: who passes the rule still needs a plan with the rebuild.
        var (ownerId, token) = await SessionAsync("user", "free");
        var game = await PrivateGameAsync(ownerId);

        var response = await RebuildAsync(game.Id, token);

        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("error").GetString().Should().Be("TIER_FEATURE_LOCKED");
    }

    // --- Helpers -------------------------------------------------------------------------------------------------------

    private abstract record SeededGame(Guid Id)
    {
        public abstract IReadOnlyCollection<Guid> Pdfs { get; }
    }

    private sealed record CatalogGame(Guid Id, Guid PublicPdf, Guid PrivateUpload, Guid LegacyPdf) : SeededGame(Id)
    {
        public override IReadOnlyCollection<Guid> Pdfs => [PublicPdf, PrivateUpload, LegacyPdf];
    }

    private sealed record PrivateGame(Guid Id, Guid Pdf) : SeededGame(Id)
    {
        public override IReadOnlyCollection<Guid> Pdfs => [Pdf];
    }

    /// <summary>
    /// A catalog game with public RAG (everyone may ask about it), and three PDFs with chunks and an old summary: a public
    /// one, the catalog's KB; another user's private upload on the game; and a PDF of a private game that also carries the
    /// catalog id.
    /// </summary>
    private async Task<CatalogGame> CatalogGameAsync()
    {
        var gameId = Guid.NewGuid();
        CatalogGame? game = null;
        await WithDbAsync(async db =>
        {
            db.SharedGames.Add(new SharedGameEntity
            {
                Id = gameId,
                Title = $"Raptor {gameId:N}",
                Description = string.Empty,
                ImageUrl = string.Empty,
                ThumbnailUrl = string.Empty,
                YearPublished = 2024,
                MinPlayers = 2,
                MaxPlayers = 4,
                PlayingTimeMinutes = 45,
                MinAge = 8,
                Status = 1,
                IsRagPublic = true,
                CreatedBy = Guid.NewGuid(),
                CreatedAt = DateTime.UtcNow,
            });
            var staff = AddUser(db, "editor", "free");
            var player = AddUser(db, "user", "premium");
            var privateGame = new PrivateGameEntity { Id = Guid.NewGuid(), OwnerId = player, Title = "Prototype", MinPlayers = 1, MaxPlayers = 4 };
            db.PrivateGames.Add(privateGame);
            var publicPdf = AddPdf(db, staff, sharedGameId: gameId, privateGameId: null, isPublic: true);
            var privateUpload = AddPdf(db, player, sharedGameId: gameId, privateGameId: null, isPublic: false);
            var legacyPdf = AddPdf(db, player, sharedGameId: gameId, privateGameId: privateGame.Id, isPublic: true);
            foreach (var pdf in new[] { publicPdf, privateUpload, legacyPdf })
            {
                db.RaptorSummaries.Add(new RaptorSummaryEntity
                {
                    Id = Guid.NewGuid(),
                    PdfDocumentId = pdf,
                    GameId = gameId,
                    TreeLevel = 1,
                    ClusterIndex = 0,
                    SummaryText = OldSummary,
                    SourceChunkCount = 4,
                    CreatedAt = DateTime.UtcNow.AddDays(-1),
                });
            }
            await db.SaveChangesAsync(Ct);
            game = new CatalogGame(gameId, publicPdf, privateUpload, legacyPdf);
        });
        return game!;
    }

    /// <summary>A private game of <paramref name="ownerId"/> with one PDF that has text and chunks.</summary>
    private async Task<PrivateGame> PrivateGameAsync(Guid ownerId)
    {
        var id = Guid.NewGuid();
        PrivateGame? game = null;
        await WithDbAsync(async db =>
        {
            db.PrivateGames.Add(new PrivateGameEntity { Id = id, OwnerId = ownerId, Title = "My game", MinPlayers = 1, MaxPlayers = 4 });
            var pdf = AddPdf(db, ownerId, sharedGameId: null, privateGameId: id, isPublic: false);
            await db.SaveChangesAsync(Ct);
            game = new PrivateGame(id, pdf);
        });
        return game!;
    }

    private static Guid AddUser(MeepleAiDbContext db, string role, string tier)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = id,
            Email = $"raptor-{role}-{id:N}@test.local",
            DisplayName = role,
            Role = role,
            Tier = tier,
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow,
        });
        return id;
    }

    /// <summary>A PDF with text and four chunks, the chunks written as the indexing writes them (#4244): RAPTOR skips fewer.</summary>
    private static Guid AddPdf(MeepleAiDbContext db, Guid uploader, Guid? sharedGameId, Guid? privateGameId, bool isPublic)
    {
        var id = Guid.NewGuid();
        db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = id,
            FileName = "rules.pdf",
            FilePath = $"pdfs/{id:N}/rules.pdf",
            FileSizeBytes = 2048,
            UploadedByUserId = uploader,
            UploadedAt = DateTime.UtcNow,
            ProcessingState = "Ready",
            SharedGameId = sharedGameId,
            PrivateGameId = privateGameId,
            IsPublic = isPublic,
            ExtractedText = "Rules.",
            Language = "en",
        });
        for (var i = 0; i < 4; i++)
        {
            db.TextChunks.Add(new TextChunkEntity
            {
                Id = Guid.NewGuid(),
                PdfDocumentId = id,
                GameId = sharedGameId,
                SharedGameId = sharedGameId,
                PrivateGameId = privateGameId,
                Content = $"Chunk {i} of the rules.",
                ChunkIndex = i,
                PageNumber = 1,
                CharacterCount = 22,
                CreatedAt = DateTime.UtcNow,
            });
        }
        return id;
    }

    /// <summary>
    /// A user with <paramref name="role"/> on the plan <paramref name="tier"/>, and a session. The plans are seeded once
    /// per database: the test host does not run the seeders.
    /// </summary>
    private async Task<(Guid UserId, string Token)> SessionAsync(string role, string tier)
    {
        var token = SessionToken.Generate();
        Guid userId = Guid.Empty;
        await WithDbAsync(async db =>
        {
            await TierDefinitionSeeder.SeedTierDefinitionsAsync(db, NullLogger.Instance, Ct);
            userId = AddUser(db, role, tier);
            db.Set<UserSessionEntity>().Add(new UserSessionEntity
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                TokenHash = token.ComputeHash(),
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddHours(1),
                LastSeenAt = DateTime.UtcNow,
                User = null!,
            });
            await db.SaveChangesAsync(Ct);
        });
        return (userId, token.Value);
    }

    private Task<HttpResponseMessage> RebuildAsync(Guid gameId, string token) =>
        _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Post, $"/api/v1/games/{gameId}/kb/raptor/rebuild", token), Ct);

    private async Task ShouldBeRefusedAsync(HttpResponseMessage response, SeededGame game)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
        body.Should().NotContain("RAG_OWNERSHIP_REQUIRED",
            "that code invites the caller to declare ownership, which is how anyone got in (#5341)");
        using (var json = JsonDocument.Parse(body))
        {
            json.RootElement.GetProperty("error").GetString().Should().Be("forbidden", "the rule of the rebuild refused, not the plan");
        }

        _indexer.Pdfs.Should().NotIntersectWith(game.Pdfs, "a refused rebuild sends nothing to the model");
        var summaries = await SummariesOfAsync(game.Id);
        if (game is CatalogGame)
        {
            summaries.Keys.Should().BeEquivalentTo(game.Pdfs, "a refused rebuild deletes no summary");
        }
        summaries.Values.SelectMany(texts => texts).Where(text => text != OldSummary).Should().BeEmpty(
            "a refused rebuild rewrites no summary");
    }

    private async Task<Dictionary<Guid, List<string>>> SummariesOfAsync(Guid gameId)
    {
        using var scope = _factory.Services.CreateScope();
        var rows = await scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>().RaptorSummaries
            .AsNoTracking().Where(r => r.GameId == gameId).ToListAsync(Ct);
        return rows.GroupBy(r => r.PdfDocumentId).ToDictionary(g => g.Key, g => g.Select(r => r.SummaryText).ToList());
    }

    private async Task WithDbAsync(Func<MeepleAiDbContext, Task> work)
    {
        using var scope = _factory.Services.CreateScope();
        await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>());
    }
}
