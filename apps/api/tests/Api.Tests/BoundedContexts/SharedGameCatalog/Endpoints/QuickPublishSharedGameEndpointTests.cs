using System.Net;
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

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Endpoints;

/// <summary>
/// Host e database una volta per classe (#4050). Condividerli è sicuro: ogni test semina un gioco con un id
/// suo e guarda solo quello, e utenti e sessioni si creano con id statici (find-or-create).
/// </summary>
public sealed class QuickPublishSharedGameHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "shared_game_quick_pub");

/// <summary>
/// #3954 — «Pubblica» in <c>/admin/shared-games</c> chiamava <c>POST …/publish</c>, che il backend non ha mai
/// registrato: ogni pubblicazione rispondeva 404. Il client ora chiama
/// <c>POST /api/v1/admin/shared-games/{id}/quick-publish</c>, e questi test fissano ciò su cui conta.
/// </summary>
/// <remarks>
/// La risposta è un 204 senza corpo, e il client non ne legge nessuno: non c'è un record C# da cui derivare una
/// fixture né uno schema Zod da farle passare. Il contratto è lo stato HTTP e la transizione nel database:
/// la griglia offre «Pubblica» solo sulle bozze perché il dominio rifiuta ogni altro stato con un 400.
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "3954")]
public sealed class QuickPublishSharedGameEndpointTests
    : IClassFixture<QuickPublishSharedGameHostFixture>, IAsyncLifetime
{
    private static readonly Guid AdminId = Guid.Parse("00000000-0000-0000-0000-000000395401");
    private static readonly Guid EditorId = Guid.Parse("00000000-0000-0000-0000-000000395402");
    private static readonly Guid UserId = Guid.Parse("00000000-0000-0000-0000-000000395403");

    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;
    private string _adminToken = null!;
    private string _editorToken = null!;
    private string _userToken = null!;

    public QuickPublishSharedGameEndpointTests(QuickPublishSharedGameHostFixture host)
    {
        _factory = host.Factory;
        _client = host.Client;
    }

    public async ValueTask InitializeAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (_, _adminToken) = await TestSessionHelper.CreateAdminSessionAsync(db, AdminId);
        (_, _editorToken) = await TestSessionHelper.CreateEditorSessionAsync(db, EditorId);
        (_, _userToken) = await TestSessionHelper.CreateUserSessionAsync(db, UserId);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Route(Guid gameId) => $"/api/v1/admin/shared-games/{gameId}/quick-publish";

    [Fact]
    public async Task AsAdmin_OnADraft_Returns204WithoutABody_AndTheGameIsPublished()
    {
        var gameId = await SeedGameAsync(GameStatus.Draft);

        var response = await PostAsync(gameId, _adminToken);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadAsStringAsync(Ct)).Should().BeEmpty();
        (await StatusOfAsync(gameId)).Should().Be(GameStatus.Published);
    }

    [Theory]
    [InlineData(GameStatus.PendingApproval)]
    [InlineData(GameStatus.Published)]
    [InlineData(GameStatus.Archived)]
    public async Task AsAdmin_OnAGameThatIsNotADraft_Returns400_AndTheStatusStays(GameStatus status)
    {
        var gameId = await SeedGameAsync(status);

        var response = await PostAsync(gameId, _adminToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("Only Draft games can be quick-published");
        (await StatusOfAsync(gameId)).Should().Be(status);
    }

    /// <summary>
    /// L'editor conta: la documentazione del client diceva «ADMIN/EDITOR», ma la rotta è per i soli admin.
    /// </summary>
    [Theory]
    [InlineData("user")]
    [InlineData("editor")]
    public async Task AsANonAdmin_Returns403_AndTheDraftStaysADraft(string role)
    {
        var gameId = await SeedGameAsync(GameStatus.Draft);

        var response = await PostAsync(gameId, role == "editor" ? _editorToken : _userToken);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await StatusOfAsync(gameId)).Should().Be(GameStatus.Draft);
    }

    [Fact]
    public async Task Anonymously_Returns401_AndTheDraftStaysADraft()
    {
        var gameId = await SeedGameAsync(GameStatus.Draft);

        var response = await _client.PostAsync(Route(gameId), content: null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await StatusOfAsync(gameId)).Should().Be(GameStatus.Draft);
    }

    private async Task<HttpResponseMessage> PostAsync(Guid gameId, string token) =>
        await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Post, Route(gameId), token), Ct);

    private async Task<Guid> SeedGameAsync(GameStatus status)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var gameId = Guid.NewGuid();
        db.SharedGames.Add(new SharedGameEntity
        {
            Id = gameId,
            Title = $"Gioco 3954 {gameId:N}",
            Description = "Integration test game",
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            YearPublished = 2024,
            MinPlayers = 2,
            MaxPlayers = 4,
            PlayingTimeMinutes = 45,
            MinAge = 8,
            Status = (int)status,
            CreatedBy = AdminId,
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(Ct);
        return gameId;
    }

    private async Task<GameStatus> StatusOfAsync(Guid gameId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var status = await db.SharedGames.AsNoTracking()
            .Where(g => g.Id == gameId)
            .Select(g => g.Status)
            .SingleAsync(Ct);
        return (GameStatus)status;
    }
}
