using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// La fixture di <see cref="CreateLiveSessionAtomicStartTests"/>: host e database per classe. Ogni test semina
/// il proprio utente e i propri giochi, con id nuovi, e conta solo le righe di quell'utente.
/// </summary>
public sealed class CreateLiveSessionAtomicStartHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "live_atomic_start");

/// <summary>
/// #5315 — <c>POST /api/v1/live-sessions</c> per il foglio «Chi gioca?»: la partita su un gioco privato e
/// l'avvio atomico (creazione, giocatori e avvio in una richiesta sola).
/// </summary>
/// <remarks>
/// <para>
/// Integrazione e non unit: l'atomicità si vede solo con una transazione vera. Il test della quota è quello
/// che la dimostra: l'avvio rifiutato arriva DOPO il primo <c>SaveChanges</c> della creazione (lo start rilegge
/// la partita dal database), quindi senza la transazione del gestore resterebbero la partita <c>Created</c> e il
/// suo companion, e il client non avrebbe modo di cancellarli.
/// </para>
/// <para>
/// Il <c>GameSession</c> correlato di una partita su un gioco privato (quota e storico) non si asserisce qui:
/// è il task A3 del piano, sul gestore dell'avvio.
/// </para>
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5315")]
public sealed class CreateLiveSessionAtomicStartTests : IClassFixture<CreateLiveSessionAtomicStartHostFixture>
{
    private const string CreateRoute = "/api/v1/live-sessions";

    private readonly WebApplicationFactory<Program> _factory;

    public CreateLiveSessionAtomicStartTests(CreateLiveSessionAtomicStartHostFixture host)
    {
        _factory = host.Factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(DisplayName = "Gioco privato del chiamante, due giocatori, avvio subito: 201 e partita avviata (#5315)")]
    public async Task Create_PrivateGameOfTheCaller_StartImmediately_StartsTheGameWithTheRoster()
    {
        var (userId, token) = await CreateCallerAsync();
        var privateGameId = await SeedPrivateGameAsync(userId, "Il gioco di casa");

        var response = await PostAsync(token, new
        {
            gameName = "Il nome che manda il client",
            privateGameId,
            initialPlayers = new object[]
            {
                new { displayName = "Aaron", userId },
                new { displayName = "Marta" },
            },
            startImmediately = true,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var liveId = await response.Content.ReadFromJsonAsync<Guid>(Ct);

        var live = await LoadLiveSessionAsync(liveId);
        live.Status.Should().Be(LiveSessionStatus.InProgress, "il foglio avvia la partita nella stessa richiesta");
        live.PrivateGameId.Should().Be(privateGameId);
        live.GameId.Should().BeNull("un id di gioco privato non va mai in game_id, che punta a shared_games");
        live.GameName.Should().Be("Il gioco di casa", "il titolo di un gioco privato si legge sul server");
        live.CreatedByUserId.Should().Be(userId);
        live.TrackingSessionId.Should().BeNull("il companion di tracciamento vuole un gioco del catalogo");

        var seated = live.Players.Where(p => p.IsActive).ToList();
        seated.Should().HaveCount(2);
        seated.Should().ContainSingle(p => p.UserId == userId && p.DisplayName == "Aaron" && p.Role == PlayerRole.Host,
            "il chiamante, primo del roster, è l'host");
        seated.Should().ContainSingle(p => p.UserId == null && p.DisplayName == "Marta" && p.Role == PlayerRole.Player,
            "l'ospite senza account siede per nome");
    }

    [Fact(DisplayName = "Gioco privato di un altro utente: 404 e nessuna partita scritta (#5315)")]
    public async Task Create_PrivateGameOfAnotherUser_Returns404_AndWritesNothing()
    {
        var (userId, token) = await CreateCallerAsync();
        var ownerId = await SeedUserAsync();
        var someoneElsesGameId = await SeedPrivateGameAsync(ownerId, "Il gioco di un altro");

        var response = await PostAsync(token, new
        {
            gameName = "Il gioco di un altro",
            privateGameId = someoneElsesGameId,
            initialPlayers = new object[] { new { displayName = "Aaron", userId } },
            startImmediately = true,
        });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "un gioco privato altrui risponde come uno che non esiste: niente 403 che ne riveli l'esistenza");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        body.GetProperty("error").GetString().Should().Be("not_found");

        (await CountLiveSessionsAsync(userId)).Should().Be(0, "il rifiuto arriva prima di qualunque scrittura");
    }

    [Fact(DisplayName = "Quota esaurita con avvio subito: errore di quota e nessuna partita in più (#5315)")]
    public async Task Create_StartImmediately_OverQuota_ReturnsTheQuotaError_AndLeavesNoLiveSession()
    {
        var (userId, token) = await CreateCallerAsync();
        var gameId = await SeedSharedGameAsync();
        // Tre GameSession attivi: il piano Free ne ammette tre (SessionQuotaService, nessuna configurazione a
        // database in questa classe).
        await SeedActiveGameSessionsAsync(userId, gameId, count: 3);

        var response = await PostAsync(token, new
        {
            gameName = "Catan",
            gameId,
            initialPlayers = new object[] { new { displayName = "Aaron", userId } },
            startImmediately = true,
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "QuotaExceededException è un DomainException");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        body.GetProperty("error").GetString().Should().Be("quota_exceeded",
            "il foglio riconosce la quota da questo codice, non dal testo del messaggio");
        body.GetProperty("message").GetString().Should().StartWith("Session limit reached",
            "il messaggio del server resta quello della quota");

        (await CountLiveSessionsAsync(userId)).Should().Be(0,
            "l'avvio rifiutato si porta via anche la creazione: nessuna DELETE delle partite live esiste per rimediare");
        (await CountCompanionSessionsAsync(userId)).Should().Be(0,
            "il companion era nella stessa transazione della partita");
        (await CountActiveGameSessionsAsync(userId)).Should().Be(3, "il rifiuto non consuma uno slot");
    }

    [Fact(DisplayName = "Gioco del catalogo con roster e avvio subito: partita avviata, companion come oggi (#5315)")]
    public async Task Create_CatalogGame_WithRoster_StartImmediately_StartsTheGame_AndCreatesTheCompanion()
    {
        var (userId, token) = await CreateCallerAsync();
        // #5447: a seat is proposed only to an account the caller can find by name.
        var companionId = await SeedUserAsync(findableByName: true);
        var gameId = await SeedSharedGameAsync();

        var response = await PostAsync(token, new
        {
            gameName = "Catan",
            gameId,
            initialPlayers = new object[]
            {
                new { displayName = "Aaron", userId },
                new { displayName = "Giulia", userId = companionId },
                new { displayName = "Marta" },
            },
            startImmediately = true,
            scoringDimensions = new[] { "Punti" },
            dimensionUnits = new Dictionary<string, string> { ["Punti"] = "pt" },
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var liveId = await response.Content.ReadFromJsonAsync<Guid>(Ct);

        var live = await LoadLiveSessionAsync(liveId);
        live.Status.Should().Be(LiveSessionStatus.InProgress);
        live.GameId.Should().Be(gameId);
        live.PrivateGameId.Should().BeNull();
        live.ScoringConfig.EnabledDimensions.Should().Equal("Punti");
        // #5368: Giulia's account is proposed the seat, and until she accepts the seat is a guest with that name.
        live.Players.Where(p => p.IsActive).Select(p => (p.UserId, p.ProposedUserId, p.DisplayName, p.Role)).Should().BeEquivalentTo(new[]
        {
            ((Guid?)userId, (Guid?)null, "Aaron", PlayerRole.Host),
            ((Guid?)null, (Guid?)companionId, "Giulia", PlayerRole.Player),
            ((Guid?)null, (Guid?)null, "Marta", PlayerRole.Player),
        });

        live.TrackingSessionId.Should().NotBeNull("un gioco del catalogo ha il companion di tracciamento (ADR-083)");
        (await CompanionExistsAsync(live.TrackingSessionId!.Value)).Should().BeTrue();
        live.CorrelatedGameSessionId.Should().NotBeNull("l'avvio crea il GameSession che tiene lo slot della quota");
        (await CountActiveGameSessionsAsync(userId)).Should().Be(1);
    }

    [Fact(DisplayName = "gameId e privateGameId insieme: richiesta rifiutata e nessuna partita (#5315)")]
    public async Task Create_WithGameIdAndPrivateGameId_IsRefused_AndWritesNothing()
    {
        var (userId, token) = await CreateCallerAsync();
        var gameId = await SeedSharedGameAsync();
        var privateGameId = await SeedPrivateGameAsync(userId, "Il gioco di casa");

        var response = await PostAsync(token, new
        {
            gameName = "Catan",
            gameId,
            privateGameId,
            initialPlayers = new object[] { new { displayName = "Aaron", userId } },
            startImmediately = true,
        });

        // 422, non 400: in questo codice un rifiuto del validatore (FluentValidation) risponde 422
        // (ApiExceptionHandlerMiddleware, #1449).
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        body.GetProperty("errors").TryGetProperty("PrivateGameId", out _).Should().BeTrue(body.ToString());

        (await CountLiveSessionsAsync(userId)).Should().Be(0);
    }

    [Fact(DisplayName = "Un posto per un account che non c'è più: 422 player_not_found e nessuna partita (#5315)")]
    public async Task Create_WithASeatForAnAccountThatIsGone_Returns422_AndWritesNothing()
    {
        var (userId, token) = await CreateCallerAsync();
        var gameId = await SeedSharedGameAsync();

        // Un compagno che ha cancellato il suo account mentre il foglio teneva ancora la lista in cache.
        var response = await PostAsync(token, new
        {
            gameName = "Catan",
            gameId,
            initialPlayers = new object[]
            {
                new { displayName = "Aaron", userId },
                new { displayName = "Giulia", userId = Guid.NewGuid() },
            },
            startImmediately = true,
        });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        body.GetProperty("error").GetString().Should().Be("player_not_found",
            "il foglio riconosce il caso da questo codice e rilegge i compagni");

        (await CountLiveSessionsAsync(userId)).Should().Be(0);
        (await CountCompanionSessionsAsync(userId)).Should().Be(0, "il companion era nello stesso salvataggio");
    }

    // ── Helpers ────────────────────────────────────────────────────────────

    private async Task<HttpResponseMessage> PostAsync(string token, object body)
    {
        var client = _factory.CreateClient();
        var request = TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Post, CreateRoute, token, body);
        return await client.SendAsync(request, Ct);
    }

    private async Task<(Guid UserId, string Token)> CreateCallerAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: Ct);
    }

    private async Task<LiveGameSession> LoadLiveSessionAsync(Guid liveId)
    {
        using var scope = _factory.Services.CreateScope();
        var live = await scope.ServiceProvider.GetRequiredService<ILiveSessionRepository>().GetByIdAsync(liveId, Ct);
        live.Should().NotBeNull();
        return live!;
    }

    private async Task<int> CountLiveSessionsAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.LiveGameSessions.AsNoTracking().CountAsync(s => s.CreatedByUserId == userId, Ct);
    }

    private async Task<int> CountCompanionSessionsAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.SessionTrackingSessions.AsNoTracking().CountAsync(s => s.UserId == userId, Ct);
    }

    private async Task<bool> CompanionExistsAsync(Guid trackingSessionId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.SessionTrackingSessions.AsNoTracking().AnyAsync(s => s.Id == trackingSessionId, Ct);
    }

    private async Task<int> CountActiveGameSessionsAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IGameSessionRepository>()
            .CountActiveByUserIdAsync(userId, Ct);
    }

    private async Task SeedActiveGameSessionsAsync(Guid userId, Guid gameId, int count)
    {
        using var scope = _factory.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IGameSessionRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        for (var i = 0; i < count; i++)
        {
            // In Setup: CountActiveByUserIdAsync conta Setup, InProgress e Paused.
            await repo.AddAsync(new GameSession(Guid.NewGuid(), gameId, [new SessionPlayer("Aaron", 1)], userId), Ct);
        }

        await uow.SaveChangesAsync(Ct);
    }

    private async Task<Guid> SeedUserAsync(bool findableByName = false)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var userId = Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = userId,
            Email = $"live-atomic-start-{userId:N}@test.local",
            DisplayName = "Live Atomic Start Test User",
            PasswordHash = "not-a-real-hash",
            Role = "user",
            Tier = "free",
            Status = "Active",
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow,
            FindableByName = findableByName,
        });

        await db.SaveChangesAsync(Ct);
        return userId;
    }

    private async Task<Guid> SeedPrivateGameAsync(Guid ownerId, string title)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var privateGameId = Guid.NewGuid();
        db.PrivateGames.Add(new PrivateGameEntity
        {
            Id = privateGameId,
            OwnerId = ownerId,
            Title = title,
            MinPlayers = 1,
            MaxPlayers = 6,
            Source = PrivateGameSource.Manual,
        });

        await db.SaveChangesAsync(Ct);
        return privateGameId;
    }

    private async Task<Guid> SeedSharedGameAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var gameId = Guid.NewGuid();
        db.SharedGames.Add(new SharedGameEntity
        {
            Id = gameId,
            Title = $"Live Atomic Start Catalog Game {gameId:N}",
            YearPublished = 2024,
            MinPlayers = 1,
            MaxPlayers = 6,
            PlayingTimeMinutes = 60,
            MinAge = 10,
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            Description = string.Empty,
            CreatedBy = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow,
        });

        await db.SaveChangesAsync(Ct);
        return gameId;
    }
}
