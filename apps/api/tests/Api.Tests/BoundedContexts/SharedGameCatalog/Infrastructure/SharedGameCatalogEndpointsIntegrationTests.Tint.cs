using System.Net;
using System.Text.Json;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.SharedKernel.Domain.Covers;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Infrastructure;

/// <summary>
/// #5305 (tappa 1 di #5297): la tinta del gioco nel dettaglio del catalogo, e la sua modifica da parte di
/// un admin o di un editor (<c>PUT /api/v1/admin/shared-games/{id}/tint</c>). Il client riceve solo il nome.
/// </summary>
public sealed partial class SharedGameCatalogEndpointsIntegrationTests
{
    [Fact]
    public async Task Detail_carries_the_effective_tint_override_then_auto_then_house()
    {
        var chosen = await CreateGameWithTintAsync(tintAuto: GameTint.Bosco, tintOverride: GameTint.Viola);
        var computed = await CreateGameWithTintAsync(tintAuto: GameTint.Bosco, tintOverride: null);
        var never = await CreateGameWithTintAsync(tintAuto: null, tintOverride: null);

        (await ReadTintAsync(chosen)).Should().Be(("Viola", true));
        (await ReadTintAsync(computed)).Should().Be(("Bosco", false));
        (await ReadTintAsync(never)).Should().Be(("Terracotta", false));
    }

    [Fact]
    public async Task SetTint_by_an_admin_is_saved_and_shown_at_once()
    {
        var token = await CreateAdminTokenAsync();
        var game = await CreateGameWithTintAsync(tintAuto: GameTint.Bosco, tintOverride: null);
        (await ReadTintAsync(game)).Should().Be(("Bosco", false), "la prima lettura mette il dettaglio in cache");

        await PutTintAsync(game, token, new { tint = "Notte" }, HttpStatusCode.NoContent);

        (await TintColumnsAsync(game)).Should().Be((GameTint.Bosco, GameTint.Notte));
        (await ReadTintAsync(game)).Should().Be(("Notte", true), "il PUT svuota la cache del dettaglio");
    }

    [Fact]
    public async Task SetTint_null_goes_back_to_automatic()
    {
        var token = await CreateAdminTokenAsync();
        var game = await CreateGameWithTintAsync(tintAuto: GameTint.Petrolio, tintOverride: GameTint.Sabbia);

        await PutTintAsync(game, token, new { tint = (string?)null }, HttpStatusCode.NoContent);

        (await TintColumnsAsync(game)).Should().Be((GameTint.Petrolio, null));
        (await ReadTintAsync(game)).Should().Be(("Petrolio", false));
    }

    [Fact]
    public async Task SetTint_without_the_tint_property_is_refused_and_keeps_the_choice()
    {
        // Revisione di #5305: `{}` o un nome di proprietà sbagliato non distinguevano «assente» da
        // «null», e cancellavano la scelta dell'admin con un 204.
        var token = await CreateAdminTokenAsync();
        var game = await CreateGameWithTintAsync(tintAuto: GameTint.Petrolio, tintOverride: GameTint.Sabbia);

        await PutTintAsync(game, token, new { colour = "Bosco" }, HttpStatusCode.BadRequest);

        (await TintColumnsAsync(game)).Should().Be((GameTint.Petrolio, GameTint.Sabbia));
    }

    [Fact]
    public async Task SetTint_by_an_editor_is_allowed_like_the_covers()
    {
        var token = await CreateEditorTokenAsync();
        var game = await CreateGameWithTintAsync(tintAuto: null, tintOverride: null);

        await PutTintAsync(game, token, new { tint = "Grafite" }, HttpStatusCode.NoContent);

        (await TintColumnsAsync(game)).Should().Be(((GameTint?)null, GameTint.Grafite));
    }

    [Fact]
    public async Task SetTint_by_a_user_is_forbidden()
    {
        string token;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (_, token) = await TestSessionHelper.CreateUserSessionAsync(db);
        }

        var game = await CreateGameWithTintAsync(tintAuto: null, tintOverride: null);

        await PutTintAsync(game, token, new { tint = "Bosco" }, HttpStatusCode.Forbidden);
        (await TintColumnsAsync(game)).Should().Be(((GameTint?)null, (GameTint?)null));
    }

    [Fact]
    public async Task SetTint_on_a_missing_game_is_not_found()
    {
        var token = await CreateAdminTokenAsync();

        await PutTintAsync(Guid.NewGuid(), token, new { tint = "Bosco" }, HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("\"Arcobaleno\"")]
    [InlineData("42")]
    public async Task SetTint_with_a_tint_that_does_not_exist_is_refused(string rawTint)
    {
        var token = await CreateAdminTokenAsync();
        var game = await CreateGameWithTintAsync(tintAuto: null, tintOverride: GameTint.Bosco);

        using var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Put, $"/api/v1/admin/shared-games/{game}/tint", token);
        request.Content = new StringContent($"{{\"tint\":{rawTint}}}", System.Text.Encoding.UTF8, "application/json");
        using var response = await NewCookielessClient().SendAsync(request, TestContext.Current.CancellationToken);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        ((int)response.StatusCode).Should().BeOneOf([400, 422], body);
        (await TintColumnsAsync(game)).Should().Be(((GameTint?)null, GameTint.Bosco));
    }

    [Fact]
    public void The_tint_sweep_resolves_from_the_application_container()
    {
        using var scope = _factory.Services.CreateScope();

        scope.ServiceProvider.GetRequiredService<IGameTintSweep>().Should().NotBeNull();
    }

    private async Task<Guid> CreateGameWithTintAsync(GameTint? tintAuto, GameTint? tintOverride)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var game = new SharedGameEntity
        {
            Id = Guid.NewGuid(),
            Title = $"Tinta {Guid.NewGuid():N}",
            YearPublished = 2024,
            Description = "Test description",
            MinPlayers = 2,
            MaxPlayers = 4,
            PlayingTimeMinutes = 60,
            MinAge = 10,
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            Status = (int)GameStatus.Published,
            CreatedBy = TestUserId,
            CreatedAt = DateTime.UtcNow,
            TintAuto = tintAuto,
            TintSourceKey = tintAuto is null ? null : "covers/test/card.webp",
            TintOverride = tintOverride,
        };
        db.SharedGames.Add(game);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return game.Id;
    }

    private async Task<(string Tint, bool IsOverridden)> ReadTintAsync(Guid gameId)
    {
        using var response = await NewCookielessClient().GetAsync(
            $"/api/v1/shared-games/{gameId}", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        using var document = JsonDocument.Parse(body);
        return (
            document.RootElement.GetProperty("tint").GetString()!,
            document.RootElement.GetProperty("tintIsOverridden").GetBoolean());
    }

    private async Task PutTintAsync(Guid gameId, string token, object body, HttpStatusCode expected)
    {
        using var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Put, $"/api/v1/admin/shared-games/{gameId}/tint", token, body);
        using var response = await NewCookielessClient().SendAsync(request, TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(
            expected, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private async Task<(GameTint? Auto, GameTint? Override)> TintColumnsAsync(Guid gameId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var row = await db.SharedGames.AsNoTracking().SingleAsync(g => g.Id == gameId, TestContext.Current.CancellationToken);
        return (row.TintAuto, row.TintOverride);
    }
}
