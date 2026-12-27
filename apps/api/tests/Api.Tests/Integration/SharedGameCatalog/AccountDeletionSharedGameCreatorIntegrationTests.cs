using System.Net;
using System.Text.Json;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.SharedGameCatalog;

/// <summary>
/// La fixture di <see cref="AccountDeletionSharedGameCreatorIntegrationTests"/>: host per classe, database per test.
/// </summary>
public sealed class AccountDeletionSharedGameCreatorHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "acct_del_sg_creator");

/// <summary>
/// #5515, gruppo H: i giochi del catalogo restano quando chi li ha creati o proposti cancella l'account, da tutte e due
/// le strade (<c>DELETE /users/me</c> e <c>DELETE /admin/users/{id}</c>). L'editor che se ne va ha un gioco in attesa
/// di approvazione e uno già pubblicato. L'autore diventa <c>NULL</c>; il gioco in attesa resta nella coda di
/// approvazione e un admin lo approva o lo rifiuta; quello pubblicato si legge ancora dalla rotta pubblica e da quelle
/// admin, e l'admin lo modifica.
/// </summary>
/// <remarks>
/// Nessuna azione sul gioco è riservata a chi l'ha creato: le rotte che lo cambiano sono per admin o editor, quindi un
/// autore assente non toglie e non dà permessi a nessuno. Due letture confrontano l'autore: il filtro per autore della
/// coda (<c>submitter</c>) e quello della lista admin (<c>submittedBy</c>). Un autore NULL non è nessuno, e prima della
/// cancellazione gli stessi filtri trovano il gioco, altrimenti il «niente» dopo passerebbe per un filtro che non trova
/// mai nulla.
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionSharedGameCreatorIntegrationTests
    : IClassFixture<AccountDeletionSharedGameCreatorHostFixture>, IAsyncLifetime
{
    private readonly AccountDeletionSharedGameCreatorHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;

    public AccountDeletionSharedGameCreatorIntegrationTests(AccountDeletionSharedGameCreatorHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // 🔴 BeginTestAsync DEVE precedere l'uso di _factory (#4050).
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public enum DeletionPath
    {
        Self,
        FromTheAdminPanel,
    }

    public enum Decision
    {
        Approve,
        Reject,
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task DeletingTheProposer_LeavesBothGamesInTheCatalog_WithoutAnAuthor(DeletionPath path)
    {
        var w = await SeedWorldAsync();

        await DeleteTheDepartingAccountAsync(w, path);

        var games = await WithDbAsync(db => db.SharedGames.AsNoTracking()
            .Where(g => g.Id == w.PendingGameId || g.Id == w.PublishedGameId)
            .Select(g => new { g.Id, g.Status, g.CreatedBy })
            .ToListAsync(Ct));
        games.Should().BeEquivalentTo(new[]
        {
            new { Id = w.PendingGameId, Status = (int)GameStatus.PendingApproval, CreatedBy = (Guid?)null },
            new { Id = w.PublishedGameId, Status = (int)GameStatus.Published, CreatedBy = (Guid?)null },
        });
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task ThePendingGame_StaysInTheApprovalQueue_WithoutAnAuthor(DeletionPath path)
    {
        var w = await SeedWorldAsync();

        // Prima: la coda mostra chi l'ha proposto, e il filtro per autore lo trova.
        var before = QueueItem(await ReadJsonAsync(w.AdminToken, "/api/v1/admin/shared-games/approval-queue"), w.PendingGameId);
        before.GetProperty("submittedBy").GetGuid().Should().Be(w.DepartingId);
        before.GetProperty("submittedByName").GetString().Should().Be(w.DepartingDisplayName);
        before.GetProperty("submittedByEmail").GetString().Should().Be(w.DepartingEmail);
        (await ReadJsonAsync(w.AdminToken, $"/api/v1/admin/shared-games/approval-queue?submitter={w.DepartingId}"))
            .EnumerateArray().Select(i => i.GetProperty("gameId").GetGuid())
            .Should().Equal(w.PendingGameId);

        await DeleteTheDepartingAccountAsync(w, path);

        // Dopo: il gioco resta in coda, senza autore. Un inner join con users lo toglieva.
        var after = QueueItem(await ReadJsonAsync(w.AdminToken, "/api/v1/admin/shared-games/approval-queue"), w.PendingGameId);
        after.GetProperty("title").GetString().Should().Be(w.PendingTitle);
        after.GetProperty("submittedBy").ValueKind.Should().Be(JsonValueKind.Null);
        after.GetProperty("submittedByName").ValueKind.Should().Be(JsonValueKind.Null, "a name is null, not an empty string");
        after.GetProperty("submittedByEmail").ValueKind.Should().Be(JsonValueKind.Null);
        (await ReadJsonAsync(w.AdminToken, $"/api/v1/admin/shared-games/approval-queue?submitter={w.DepartingId}"))
            .EnumerateArray().Should().BeEmpty("an author who is gone is nobody");
    }

    [Theory]
    [InlineData(Decision.Approve)]
    [InlineData(Decision.Reject)]
    public async Task ThePendingGameWithoutItsProposer_IsStillApprovedOrRejectedByAnAdmin(Decision decision)
    {
        var w = await SeedWorldAsync();
        await DeleteTheDepartingAccountAsync(w, DeletionPath.Self);

        var response = decision == Decision.Approve
            ? await SendAsync(w.AdminToken, HttpMethod.Post, $"/api/v1/admin/shared-games/{w.PendingGameId}/approve-publication")
            : await SendAsync(w.AdminToken, HttpMethod.Post, $"/api/v1/admin/shared-games/{w.PendingGameId}/reject-publication",
                new { reason = "Mancano le regole" });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        var saved = await WithDbAsync(db => db.SharedGames.AsNoTracking().Where(g => g.Id == w.PendingGameId)
            .Select(g => new { g.Status, g.CreatedBy, g.ModifiedBy }).SingleAsync(Ct));
        saved.Status.Should().Be((int)(decision == Decision.Approve ? GameStatus.Published : GameStatus.Draft));
        saved.CreatedBy.Should().BeNull("the editor who proposed it is still gone");
        saved.ModifiedBy.Should().Be(w.AdminId);
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task ThePublishedGame_IsStillReadFromThePublicAndAdminRoutes_WithoutAnAuthor(DeletionPath path)
    {
        var w = await SeedWorldAsync();

        // Prima: il filtro per autore della lista admin trova il gioco.
        ListedIds(await ReadJsonAsync(w.AdminToken, $"/api/v1/admin/shared-games?submittedBy={w.DepartingId}&pageSize=50"))
            .Should().Contain(w.PublishedGameId);

        await DeleteTheDepartingAccountAsync(w, path);

        // La pagina pubblica del gioco, senza sessione.
        var anonymous = await ReadJsonAsync(token: null, $"/api/v1/shared-games/{w.PublishedGameId}");
        anonymous.GetProperty("id").GetGuid().Should().Be(w.PublishedGameId);
        anonymous.GetProperty("createdBy").ValueKind.Should().Be(JsonValueKind.Null);

        // La pagina admin del gioco legge la stessa rotta con la sessione dell'admin, che vede anche quello in attesa.
        (await ReadJsonAsync(w.AdminToken, $"/api/v1/shared-games/{w.PendingGameId}"))
            .GetProperty("createdBy").ValueKind.Should().Be(JsonValueKind.Null);

        // La lista admin lo mostra ancora; il filtro per autore non trova più nessuno.
        ListedIds(await ReadJsonAsync(w.AdminToken, "/api/v1/admin/shared-games?pageSize=50"))
            .Should().Contain(new[] { w.PublishedGameId, w.PendingGameId });
        ListedIds(await ReadJsonAsync(w.AdminToken, $"/api/v1/admin/shared-games?submittedBy={w.DepartingId}&pageSize=50"))
            .Should().BeEmpty("an author who is gone is nobody");
    }

    [Fact]
    public async Task ThePublishedGameWithoutItsAuthor_IsStillUpdatedByAnAdmin()
    {
        var w = await SeedWorldAsync();
        await DeleteTheDepartingAccountAsync(w, DeletionPath.Self);

        var response = await SendAsync(w.AdminToken, HttpMethod.Put, $"/api/v1/admin/shared-games/{w.PublishedGameId}",
            new
            {
                title = w.PublishedTitle + " (seconda edizione)",
                yearPublished = 2015,
                description = "Si commercia e si costruisce, di nuovo",
                minPlayers = 3,
                maxPlayers = 4,
                playingTimeMinutes = 90,
                minAge = 10,
                complexityRating = 2.3m,
                averageRating = 7.1m,
                imageUrl = "https://example.com/catan.jpg",
                thumbnailUrl = "https://example.com/catan-thumb.jpg",
                rules = (object?)null,
            });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        var saved = await WithDbAsync(db => db.SharedGames.AsNoTracking().Where(g => g.Id == w.PublishedGameId)
            .Select(g => new { g.Title, g.CreatedBy, g.ModifiedBy }).SingleAsync(Ct));
        saved.Should().BeEquivalentTo(new
        {
            Title = w.PublishedTitle + " (seconda edizione)",
            CreatedBy = (Guid?)null,
            ModifiedBy = (Guid?)w.AdminId,
        });
    }

    // ---- seeding ----

    private sealed record World(
        Guid DepartingId,
        string DepartingToken,
        string DepartingDisplayName,
        string DepartingEmail,
        Guid AdminId,
        string AdminToken,
        Guid PendingGameId,
        string PendingTitle,
        Guid PublishedGameId,
        string PublishedTitle);

    /// <summary>
    /// Un editor che se ne andrà, con un gioco in attesa di approvazione e uno già pubblicato da un admin, e l'admin
    /// che resta.
    /// </summary>
    private async Task<World> SeedWorldAsync()
    {
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateEditorSessionAsync(db));
        var (admin, adminToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var who = await WithDbAsync(db => db.Users.AsNoTracking().Where(u => u.Id == departing)
            .Select(u => new { u.DisplayName, u.Email }).SingleAsync(Ct));

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var pending = (Id: Guid.NewGuid(), Title: $"Catan {suffix}");
        var published = (Id: Guid.NewGuid(), Title: $"Carcassonne {suffix}");
        await WithDbAsync(async db =>
        {
            db.SharedGames.Add(Game(pending.Id, pending.Title, GameStatus.PendingApproval, departing, modifiedBy: departing));
            db.SharedGames.Add(Game(published.Id, published.Title, GameStatus.Published, departing, modifiedBy: admin));
            await db.SaveChangesAsync(Ct);
            return 0;
        });

        return new World(departing, departingToken, who.DisplayName ?? who.Email, who.Email, admin, adminToken,
            pending.Id, pending.Title, published.Id, published.Title);
    }

    private static SharedGameEntity Game(Guid id, string title, GameStatus status, Guid createdBy, Guid modifiedBy) => new()
    {
        Id = id,
        Title = title,
        YearPublished = 1995,
        Description = "Si commercia e si costruisce",
        MinPlayers = 3,
        MaxPlayers = 4,
        PlayingTimeMinutes = 90,
        MinAge = 10,
        Status = (int)status,
        CreatedBy = createdBy,
        ModifiedBy = modifiedBy,
        CreatedAt = DateTime.UtcNow.AddDays(-3),
    };

    private async Task DeleteTheDepartingAccountAsync(World w, DeletionPath path)
    {
        var response = path == DeletionPath.Self
            ? await SendAsync(w.DepartingToken, HttpMethod.Delete, "/api/v1/users/me")
            : await SendAsync(w.AdminToken, HttpMethod.Delete, $"/api/v1/admin/users/{w.DepartingId}");

        response.IsSuccessStatusCode.Should().BeTrue(
            $"the account must be deletable: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        (await WithDbAsync(db => db.Users.AnyAsync(u => u.Id == w.DepartingId, Ct))).Should().BeFalse("the account is gone");
    }

    // ---- plumbing ----

    private static JsonElement QueueItem(JsonElement queue, Guid gameId) =>
        queue.EnumerateArray().Single(i => i.GetProperty("gameId").GetGuid() == gameId);

    private static IEnumerable<Guid> ListedIds(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();

    private async Task<JsonElement> ReadJsonAsync(string? token, string uri)
    {
        var response = await SendAsync(token, HttpMethod.Get, uri);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{uri} must stay readable: {body}");
        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }

    private async Task<T> WithDbAsync<T>(Func<MeepleAiDbContext, Task<T>> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>());
    }

    private async Task<HttpResponseMessage> SendAsync(string? token, HttpMethod method, string uri, object? body = null)
    {
        var client = _factory.CreateClient();
        if (token is null)
        {
            return await client.SendAsync(new HttpRequestMessage(method, uri), Ct);
        }

        var request = body is null
            ? TestSessionHelper.CreateAuthenticatedRequest(method, uri, token)
            : TestSessionHelper.CreateAuthenticatedRequest(method, uri, token, body);
        return await client.SendAsync(request, Ct);
    }
}
