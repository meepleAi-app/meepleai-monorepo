using System.Net;
using System.Text.Json;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities.GameManagement;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.SharedKernel.Domain.Covers;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.UserLibrary;

/// <summary>
/// Fixture della classe: host e database costruiti una volta sola (schema e numeri in
/// <see cref="IntegrationHostFixture"/>).
///
/// <para>
/// 🔴 <b>Perché condividere il database è sicuro QUI.</b> La rotta filtra per chiamante, ogni test crea il proprio
/// utente (<c>TestSessionHelper.CreateUserSessionAsync</c> genera id ed email univoci) e semina solo giochi suoi: gli
/// id dei giochi sono nuovi a ogni test e nessuna asserzione conta righe o ordina fra test diversi.
/// </para>
/// </summary>
public sealed class LibraryHomeHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "library_home");

/// <summary>
/// #5464: <c>GET /api/v1/library/home</c>, la lettura della home della libreria. Il gestore legge i giochi dal
/// database e chiede «regole pronte» e «attività di gioco» ad altri due contesti passando dal mediator: qui girano
/// tutti e tre, con i loro gestori veri.
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "UserLibrary")]
[Trait("Issue", "5464")]
public sealed class LibraryHomeEndpointTests : IClassFixture<LibraryHomeHostFixture>
{
    private const string Url = "/api/v1/library/home";

    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public LibraryHomeEndpointTests(LibraryHomeHostFixture host)
    {
        _factory = host.Factory;
        _client = host.Client;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Home_answers_200_with_the_callers_games()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, token) = await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: Ct);
        var (otherUserId, _) = await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: Ct);

        var catalogGame = SharedGame("Carcassonne", userId);
        catalogGame.TintOverride = GameTint.Bosco;
        catalogGame.TintAuto = GameTint.Notte;
        var othersCatalogGame = SharedGame("Wingspan", userId);
        var privateGame = PrivateGame("Il prototipo", userId);
        privateGame.ImageUrl = "https://images.example.test/prototipo.png";
        var othersPrivateGame = PrivateGame("Il prototipo di un altro", otherUserId);
        db.SharedGames.AddRange(catalogGame, othersCatalogGame);
        db.PrivateGames.AddRange(privateGame, othersPrivateGame);
        db.UserLibraryEntries.AddRange(
            LibraryEntry(userId, catalogGame.Id),
            LibraryEntry(otherUserId, othersCatalogGame.Id));

        // Una partita finita sul gioco del catalogo, una in corso sul gioco privato: le due letture dell'attività.
        var completedAt = new DateTime(2026, 12, 14, 21, 30, 0, DateTimeKind.Utc);
        db.LiveGameSessions.AddRange(
            LiveSession(userId, LiveSessionStatus.Completed, completedAt.AddHours(-1), gameId: catalogGame.Id, completedAt: completedAt),
            LiveSession(userId, LiveSessionStatus.InProgress, DateTime.UtcNow.AddHours(-1), privateGameId: privateGame.Id));
        await db.SaveChangesAsync(Ct);

        using var response = await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, Url, token), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var games = body.RootElement.GetProperty("games").EnumerateArray().ToList();

        games.Select(g => g.GetProperty("title").GetString())
            .Should().BeEquivalentTo("Carcassonne", "Il prototipo");

        var catalog = games.Single(g => g.GetProperty("title").GetString() == "Carcassonne");
        catalog.GetProperty("gameId").GetGuid().Should().Be(catalogGame.Id);
        catalog.GetProperty("isPrivate").GetBoolean().Should().BeFalse();
        catalog.GetProperty("tint").GetString().Should().Be("Bosco");
        catalog.GetProperty("minPlayers").GetInt32().Should().Be(2);
        catalog.GetProperty("maxPlayers").GetInt32().Should().Be(4);
        catalog.GetProperty("rulesReady").GetBoolean().Should().BeFalse("nessun PDF indicizzato");
        catalog.GetProperty("lastCompletedAt").GetDateTime().ToUniversalTime().Should().Be(completedAt);
        catalog.GetProperty("inProgress").GetBoolean().Should().BeFalse();

        var prototype = games.Single(g => g.GetProperty("title").GetString() == "Il prototipo");
        prototype.GetProperty("gameId").GetGuid().Should().Be(privateGame.Id);
        prototype.GetProperty("isPrivate").GetBoolean().Should().BeTrue();
        prototype.GetProperty("tint").GetString().Should().Be("Terracotta");
        prototype.GetProperty("coverUrl").GetString().Should().Be("https://images.example.test/prototipo.png");
        prototype.GetProperty("lastCompletedAt").ValueKind.Should().Be(JsonValueKind.Null);
        prototype.GetProperty("inProgress").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Home_answers_401_without_a_session()
    {
        using var response = await _client.GetAsync(Url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ─── Seed ──────────────────────────────────────────────────────────────────

    private static SharedGameEntity SharedGame(string title, Guid createdBy) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        Description = "Integration test game",
        ImageUrl = string.Empty,
        ThumbnailUrl = string.Empty,
        YearPublished = 2024,
        MinPlayers = 2,
        MaxPlayers = 4,
        PlayingTimeMinutes = 45,
        MinAge = 8,
        Status = 1,
        CreatedBy = createdBy,
        CreatedAt = DateTime.UtcNow,
    };

    private static PrivateGameEntity PrivateGame(string title, Guid ownerId) => new()
    {
        Id = Guid.NewGuid(),
        OwnerId = ownerId,
        Title = title,
        MinPlayers = 1,
        MaxPlayers = 4,
        Source = PrivateGameSource.Manual,
    };

    private static UserLibraryEntryEntity LibraryEntry(Guid userId, Guid sharedGameId) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        SharedGameId = sharedGameId,
        AddedAt = DateTime.UtcNow,
    };

    /// <summary>Una partita live senza giocatori: all'attività di gioco bastano il creatore, il gioco e lo stato.</summary>
    private static LiveGameSessionEntity LiveSession(
        Guid createdBy,
        LiveSessionStatus status,
        DateTime createdAt,
        Guid? gameId = null,
        Guid? privateGameId = null,
        DateTime? completedAt = null)
    {
        return new LiveGameSessionEntity
        {
            Id = Guid.NewGuid(),
            SessionCode = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
            GameId = gameId,
            PrivateGameId = privateGameId,
            GameName = "Partita di prova",
            CreatedByUserId = createdBy,
            Status = (int)status,
            CreatedAt = createdAt,
            StartedAt = createdAt,
            CompletedAt = completedAt,
            UpdatedAt = completedAt ?? createdAt,
            ScoringConfigJson = """{"enabledDimensions":["points"],"dimensionUnits":{"points":"pts"}}""",
            TurnOrderJson = "[]",
        };
    }
}
