using System.Net;
using System.Text.Json;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.KnowledgeBase;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.KnowledgeBase;

/// <summary>Host e database per classe: ogni test crea i suoi utenti, i suoi giochi e i suoi PDF.</summary>
public sealed class KbReindexAuthorizationHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "kb_reindex_authz");

/// <summary>
/// #5332: <c>POST /api/v1/games/{gameId}/kb/reindex</c> rifà chunking ed embedding di tutti i PDF di un gioco. Lo
/// guardava il cancello di LETTURA del RAG (B6, #3309), che ammette chiunque su un gioco con RAG pubblico e chiunque si
/// dichiari proprietario del gioco, cosa che ognuno fa da sé. Ora: sul catalogo un editor o sopra, su un gioco privato il
/// suo proprietario; il lavoro tocca la KB del catalogo (i PDF pubblici del gioco) o i PDF del gioco privato, mai gli
/// upload privati degli altri; un reindex alla volta per gioco.
/// </summary>
/// <remarks>
/// Il test host spegne i servizi in background: il job accodato resta <c>queued</c>, e il secondo POST lo trova.
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5332")]
public sealed class KbReindexAuthorizationEndpointTests : IClassFixture<KbReindexAuthorizationHostFixture>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public KbReindexAuthorizationEndpointTests(KbReindexAuthorizationHostFixture host)
    {
        _factory = host.Factory;
        _client = host.Client;
    }

    [Fact]
    public async Task ARegularUser_CannotReindexACatalogGame_EvenWithPublicRag()
    {
        var game = await CatalogGameAsync();
        var (_, token) = await SessionAsync("user");

        var response = await ReindexAsync(game.Id, token);

        await ShouldBeRefusedAsync(response, game.Id);
    }

    [Fact]
    public async Task AUserWhoDeclaredOwnership_CannotReindexACatalogGame()
    {
        // Dichiararsi proprietari è self-service (libreria, poi declare-ownership): era il varco per ogni gioco.
        var game = await CatalogGameAsync();
        var (userId, token) = await SessionAsync("user");
        await WithDbAsync(db => TestSessionHelper.SeedOwnedLibraryGameAsync(db, userId, game.Id));

        var response = await ReindexAsync(game.Id, token);

        await ShouldBeRefusedAsync(response, game.Id);
    }

    [Fact]
    public async Task ACreator_CannotReindexACatalogGame()
    {
        var game = await CatalogGameAsync();
        var (_, token) = await SessionAsync("creator");

        var response = await ReindexAsync(game.Id, token);

        await ShouldBeRefusedAsync(response, game.Id);
    }

    [Theory]
    [InlineData("editor")]
    [InlineData("admin")]
    [InlineData("superadmin")]
    public async Task Staff_ReindexesTheCatalogKb_AndOnlyIt(string role)
    {
        var game = await CatalogGameAsync();
        var (_, token) = await SessionAsync(role);

        var response = await ReindexAsync(game.Id, token);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        body.RootElement.GetProperty("status").GetString().Should().Be("queued");
        body.RootElement.GetProperty("pdfCount").GetInt32().Should().Be(game.CatalogPdfs,
            "the catalog's KB: the public PDFs of the game, not another user's private upload nor a private game's PDF");
        (await JobsOfAsync(game.Id)).Should().ContainSingle().Which.TotalPdfs.Should().Be(game.CatalogPdfs);
    }

    [Fact]
    public async Task APrivateGameOwner_ReindexesTheirGame()
    {
        var (ownerId, token) = await SessionAsync("user");
        var privateGameId = await PrivateGameAsync(ownerId);

        var response = await ReindexAsync(privateGameId, token);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        body.RootElement.GetProperty("pdfCount").GetInt32().Should().Be(1);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("editor")]
    [InlineData("admin")]
    [InlineData("superadmin")]
    public async Task NobodyButItsOwner_ReindexesAPrivateGame(string role)
    {
        var (ownerId, _) = await SessionAsync("user");
        var privateGameId = await PrivateGameAsync(ownerId);
        var (_, token) = await SessionAsync(role);

        var response = await ReindexAsync(privateGameId, token);

        await ShouldBeRefusedAsync(response, privateGameId);
    }

    [Fact]
    public async Task AGameThatDoesNotExist_IsRefused()
    {
        var (_, token) = await SessionAsync("editor");
        var unknown = Guid.NewGuid();

        var response = await ReindexAsync(unknown, token);

        await ShouldBeRefusedAsync(response, unknown);
    }

    [Fact]
    public async Task ASecondReindexOfTheSameGame_IsAConflict_WhoeverAsks()
    {
        var game = await CatalogGameAsync();
        var (_, first) = await SessionAsync("editor");
        var (_, second) = await SessionAsync("admin");

        (await ReindexAsync(game.Id, first)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var again = await ReindexAsync(game.Id, second);

        again.StatusCode.Should().Be(HttpStatusCode.Conflict, "one reindex of a game at a time, whoever queued it");
        (await JobsOfAsync(game.Id)).Should().ContainSingle();
    }

    [Fact]
    public async Task AReindexOfTheGameAlreadyRunning_IsAConflict()
    {
        // The worker picks a queued job up at once: a second click usually meets a running one.
        var game = await CatalogGameAsync();
        // #5515: kb_reindex_jobs.UserId ha la chiave verso users: il primo clic è di un altro editor.
        var (firstClick, _) = await SessionAsync("editor");
        await WithDbAsync(async db =>
        {
            db.KbReindexJobs.Add(new KbReindexJobEntity
            {
                Id = Guid.NewGuid(), GameId = game.Id, UserId = firstClick, Status = "running", TotalPdfs = 2,
                CreatedAt = DateTime.UtcNow.AddMinutes(-1), StartedAt = DateTime.UtcNow.AddMinutes(-1),
            });
            await db.SaveChangesAsync(Ct);
        });
        var (_, token) = await SessionAsync("editor");

        var response = await ReindexAsync(game.Id, token);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await JobsOfAsync(game.Id)).Should().ContainSingle();
    }

    [Fact]
    public async Task AnAdminImpersonatingAUser_ActsWithTheAdminsRole_AsTheHubSays()
    {
        // Who acts (EffectiveActor) decides the staff rule, on the route and in the KB status alike.
        var game = await CatalogGameAsync();
        var (subjectId, _) = await SessionAsync("user");
        var (adminId, _) = await SessionAsync("admin");
        string token = string.Empty;
        await WithDbAsync(async db => token = await TestSessionHelper.CreateImpersonationSessionAsync(db, subjectId, adminId, Ct));

        (await CanReindexAsync(game.Id, token)).Should().BeTrue();
        (await ReindexAsync(game.Id, token)).StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    [Theory]
    [InlineData("user", false)]
    [InlineData("creator", false)]
    [InlineData("editor", true)]
    [InlineData("admin", true)]
    public async Task TheKbStatus_SaysWhetherTheCallerMayReindexACatalogGame(string role, bool expected)
    {
        var game = await CatalogGameAsync();
        var (_, token) = await SessionAsync(role);

        (await CanReindexAsync(game.Id, token)).Should().Be(expected, "the hub shows «Re-index all» to who may use it");
    }

    [Fact]
    public async Task TheKbStatus_LetsAPrivateGameOwnerReindex_AndNobodyElse()
    {
        var (ownerId, ownerToken) = await SessionAsync("user");
        var privateGameId = await PrivateGameAsync(ownerId);
        var (_, adminToken) = await SessionAsync("admin");

        var (_, superAdminToken) = await SessionAsync("superadmin");

        (await CanReindexAsync(privateGameId, ownerToken)).Should().BeTrue();
        (await CanReindexAsync(privateGameId, adminToken)).Should().BeFalse();
        (await CanReindexAsync(privateGameId, superAdminToken)).Should().BeFalse();
    }

    // --- Helpers -------------------------------------------------------------------------------------------------------

    private sealed record CatalogGame(Guid Id, int CatalogPdfs);

    /// <summary>
    /// A catalog game with public RAG (rule 2 of the read gate: everyone may ask about it) and its PDFs: two public ones
    /// with text, the catalog's KB; a public one with no text yet; another user's private upload; and a legacy PDF of a
    /// private game that also carries the catalog id.
    /// </summary>
    private async Task<CatalogGame> CatalogGameAsync()
    {
        var gameId = Guid.NewGuid();
        await WithDbAsync(async db =>
        {
            db.SharedGames.Add(new SharedGameEntity
            {
                Id = gameId, Title = $"Reindex {gameId:N}", Description = string.Empty, ImageUrl = string.Empty,
                ThumbnailUrl = string.Empty, YearPublished = 2024, MinPlayers = 2, MaxPlayers = 4,
                PlayingTimeMinutes = 45, MinAge = 8, Status = 1, IsRagPublic = true, CreatedBy = Guid.NewGuid(),
                CreatedAt = DateTime.UtcNow,
            });
            var staff = AddUser(db, "editor");
            var player = AddUser(db, "user");
            var privateGame = new PrivateGameEntity { Id = Guid.NewGuid(), OwnerId = player, Title = "Prototype", MinPlayers = 1, MaxPlayers = 4 };
            db.PrivateGames.Add(privateGame);
            AddPdf(db, staff, sharedGameId: gameId, privateGameId: null, isPublic: true, text: "Setup.");
            AddPdf(db, staff, sharedGameId: gameId, privateGameId: null, isPublic: true, text: "Scoring.");
            AddPdf(db, staff, sharedGameId: gameId, privateGameId: null, isPublic: true, text: null);
            AddPdf(db, player, sharedGameId: gameId, privateGameId: null, isPublic: false, text: "My house rules.");
            AddPdf(db, player, sharedGameId: gameId, privateGameId: privateGame.Id, isPublic: true, text: "Legacy.");
            await db.SaveChangesAsync(Ct);
        });
        return new CatalogGame(gameId, CatalogPdfs: 2);
    }

    /// <summary>A private game of <paramref name="ownerId"/> with one PDF that has text.</summary>
    private async Task<Guid> PrivateGameAsync(Guid ownerId)
    {
        var id = Guid.NewGuid();
        await WithDbAsync(async db =>
        {
            db.PrivateGames.Add(new PrivateGameEntity { Id = id, OwnerId = ownerId, Title = "My game", MinPlayers = 1, MaxPlayers = 4 });
            AddPdf(db, ownerId, sharedGameId: null, privateGameId: id, isPublic: false, text: "Our rules.");
            await db.SaveChangesAsync(Ct);
        });
        return id;
    }

    private static Guid AddUser(MeepleAiDbContext db, string role)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = id, Email = $"reindex-{role}-{id:N}@test.local", DisplayName = role, Role = role, Tier = "free",
            EmailVerified = true, CreatedAt = DateTime.UtcNow,
        });
        return id;
    }

    private static void AddPdf(MeepleAiDbContext db, Guid uploader, Guid? sharedGameId, Guid? privateGameId, bool isPublic, string? text)
    {
        var id = Guid.NewGuid();
        db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = id, FileName = "rules.pdf", FilePath = $"pdfs/{id:N}/rules.pdf", FileSizeBytes = 2048,
            UploadedByUserId = uploader, UploadedAt = DateTime.UtcNow, ProcessingState = "Ready",
            SharedGameId = sharedGameId, PrivateGameId = privateGameId, IsPublic = isPublic, ExtractedText = text,
            Language = "en",
        });
    }

    /// <summary>A user with <paramref name="role"/> and a session, written here: the helper cannot make a creator.</summary>
    private async Task<(Guid UserId, string Token)> SessionAsync(string role)
    {
        var token = SessionToken.Generate();
        Guid userId = Guid.Empty;
        await WithDbAsync(async db =>
        {
            userId = AddUser(db, role);
            db.Set<UserSessionEntity>().Add(new UserSessionEntity
            {
                Id = Guid.NewGuid(), UserId = userId, TokenHash = token.ComputeHash(), CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddHours(1), LastSeenAt = DateTime.UtcNow, User = null!,
            });
            await db.SaveChangesAsync(Ct);
        });
        return (userId, token.Value);
    }

    private Task<HttpResponseMessage> ReindexAsync(Guid gameId, string token) =>
        _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Post, $"/api/v1/games/{gameId}/kb/reindex", token), Ct);

    private async Task<bool> CanReindexAsync(Guid gameId, string token)
    {
        var response = await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, $"/api/v1/games/{gameId}/knowledge-base", token), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("canReindex").GetBoolean();
    }

    private async Task ShouldBeRefusedAsync(HttpResponseMessage response, Guid gameId)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
        body.Should().NotContain("RAG_OWNERSHIP_REQUIRED",
            "that code invites the caller to declare ownership, which is how anyone got in (#5332)");
        using (var json = JsonDocument.Parse(body))
        {
            json.RootElement.GetProperty("error").GetString().Should().Be("forbidden", "the reindex rule refused, no other gate");
        }
        (await JobsOfAsync(gameId)).Should().BeEmpty("a refused reindex queues nothing");
    }

    private async Task<List<KbReindexJobEntity>> JobsOfAsync(Guid gameId)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>().KbReindexJobs
            .AsNoTracking().Where(j => j.GameId == gameId).ToListAsync(Ct);
    }

    private async Task WithDbAsync(Func<MeepleAiDbContext, Task> work)
    {
        using var scope = _factory.Services.CreateScope();
        await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>());
    }
}
