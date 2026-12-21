using System.Net;
using System.Text.Json;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.BoundedContexts.UserLibrary.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.GameManagement;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Services.Pdf;
using Api.SharedKernel.Domain.Covers;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// La fixture di <see cref="InProgressLiveSessionQueryTests"/>: host e database per classe, con uno storage che firma
/// ogni chiave. Ogni test semina il proprio chiamante, i propri giochi e le proprie partite, con id nuovi: la lettura
/// è per utente, quindi le righe degli altri test non la toccano.
/// </summary>
/// <remarks>
/// Lo storage locale dei test non firma nessun indirizzo, quindi ogni copertina del catalogo sarebbe null e il
/// confronto con quella attesa passerebbe per niente. Il doppio firma ogni chiave e non ha stato da portare da un
/// test all'altro: la copertina attesa è un indirizzo vero, e dice quale livello ha vinto.
/// </remarks>
public sealed class InProgressLiveSessionHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "in_progress_live")
{
    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IBlobStorageService>();
            services.AddSingleton<IBlobStorageService, SigningOnlyBlobStorage>();
        }));

    /// <summary>
    /// Firma ogni chiave con un indirizzo che la contiene, sempre lo stesso per la stessa chiave, e non sa fare altro:
    /// ogni altra chiamata lancia, così un uso nuovo sul percorso di questi test si vede invece di avere una risposta
    /// inventata.
    /// </summary>
    private sealed class SigningOnlyBlobStorage : IBlobStorageService
    {
        public Task<string?> GetPresignedUrlForRawKeyAsync(string rawKey, int? expirySeconds = null) =>
            Task.FromResult<string?>($"https://storage.example.test/{rawKey}?expiry={expirySeconds}");

        public Task<BlobStorageResult> StoreAsync(
            Stream stream, string fileName, BlobCategory category, string resourceKey, CancellationToken ct = default) =>
            throw Unused();

        public Task<Stream?> RetrieveAsync(
            string fileId, BlobCategory category, string resourceKey, CancellationToken ct = default) =>
            throw Unused();

        public Task<bool> DeleteAsync(
            string fileId, BlobCategory category, string resourceKey, CancellationToken ct = default) =>
            throw Unused();

        public Task<bool> ExistsAsync(
            string fileId, BlobCategory category, string resourceKey, CancellationToken cancellationToken = default) =>
            throw Unused();

        public string GetStoragePath(string fileId, BlobCategory category, string resourceKey, string fileName) =>
            throw Unused();

        public Task<string?> GetPresignedDownloadUrlAsync(
            string fileId, BlobCategory category, string resourceKey, int? expirySeconds = null) =>
            throw Unused();

        public Task<bool> DeleteRawKeyAsync(string rawKey, CancellationToken ct = default) => throw Unused();

        public Task<bool> StoreRawKeyAsync(
            string rawKey, Stream stream, string contentType, CancellationToken ct = default) =>
            throw Unused();

        public Task<Stream?> RetrieveRawKeyAsync(string rawKey, CancellationToken ct = default) => throw Unused();

        private static NotSupportedException Unused() =>
            new("Questi test chiedono allo storage solo di firmare una chiave.");
    }
}

/// <summary>
/// #5464 — <c>GET /api/v1/live-sessions/in-progress</c>: la partita che il chiamante sta giocando, per la barra in
/// cima a ogni pagina («In corso da 45 min · 3 giocatori», «In pausa da 2 ore», «Riprendi»). Conta una partita
/// <b>iniziata</b> (<c>InProgress</c> o <c>Paused</c>, con un'ora d'inizio) creata dal chiamante (decisione del
/// 2026-12-13, come il riepilogo del gioco): <c>Created</c> e <c>Setup</c> non hanno un inizio da mostrare. Risponde
/// 204 se non ce n'è una.
/// </summary>
/// <remarks>
/// Integrazione e non unit: la lettura è una proiezione EF su Postgres (stato, ordine, conteggio dei giocatori), e il
/// provider in memoria non la esercita. Le partite si seminano come righe, con date e stati esatti.
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5464")]
public sealed class InProgressLiveSessionQueryTests : IClassFixture<InProgressLiveSessionHostFixture>
{
    private const string Route = "/api/v1/live-sessions/in-progress";

    private readonly WebApplicationFactory<Program> _factory;

    public InProgressLiveSessionQueryTests(InProgressLiveSessionHostFixture host)
    {
        _factory = host.Factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(DisplayName = "Partita in corso: la iniziata toccata per ultima, non quelle senza inizio né finite (#5464)")]
    public async Task Returns_the_most_recently_touched_started_session()
    {
        var (callerId, token) = await CreateCallerAsync();
        var friendId = await SeedUserAsync("Giulia");
        var gameId = await SeedCatalogGameAsync("Carcassonne", game =>
        {
            game.TintAuto = GameTint.Bosco;
            game.TintOverride = GameTint.Petrolio;
            game.PdfCoverR2Key = $"pdf-covers/{game.Id:N}";
        });
        await SeedLibraryEntryAsync(callerId, gameId, customCoverR2Key: $"user-covers/{callerId:N}/{gameId:N}");

        // In pausa da dieci ore: la più vecchia.
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Paused, UpdatedAt: HoursAgo(10))
        {
            GameId = gameId,
            StartedAt = HoursAgo(12),
            PausedAt = HoursAgo(10),
        });
        // In corso, ma toccata cinque ore fa: perde contro la prossima.
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.InProgress, UpdatedAt: HoursAgo(5))
        {
            GameId = gameId,
            StartedAt = HoursAgo(6),
        });

        // La vincente: toccata due ore fa, iniziata un'ora e mezza fa. Un ospite, un amico con l'account e il
        // chiamante giocano; chi guarda e chi è stato tolto non contano.
        var startedAt = HoursAgo(3);
        var expectedId = await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.InProgress, UpdatedAt: HoursAgo(2))
        {
            GameId = gameId,
            StartedAt = startedAt,
            Seats =
            [
                new Seat(callerId, "Aaron", PlayerRole.Host),
                new Seat(friendId, "Giuly"),
                new Seat(null, "Luca"),
                new Seat(null, "Spettatore", PlayerRole.Spectator),
                new Seat(null, "Tolto", IsActive: false),
            ],
        });

        // Più recenti di tutte, ma da ignorare: una partita in preparazione, una finita, e una «in corso» che non ha
        // un'ora d'inizio (la barra non saprebbe da quando dura). La partita in preparazione ha anche un'ora d'inizio,
        // e resta fuori lo stesso: a escluderla dev'essere lo stato, non solo l'ora che le manca di solito.
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Setup, UpdatedAt: HoursAgo(1))
        {
            GameId = gameId,
            StartedAt = HoursAgo(4),
        });
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, UpdatedAt: HoursAgo(1))
        {
            GameId = gameId,
            StartedAt = HoursAgo(4),
            CompletedAt = HoursAgo(1),
        });
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.InProgress, UpdatedAt: HoursAgo(1))
        {
            GameId = gameId,
            StartedAt = null,
        });

        var body = await GetOkAsync(token);

        body.GetProperty("id").GetGuid().Should().Be(expectedId);
        body.GetProperty("status").GetString().Should().Be("InProgress");
        body.GetProperty("startedAt").GetDateTime().Should().BeCloseTo(startedAt, TimeSpan.FromSeconds(1));
        body.GetProperty("pausedAt").ValueKind.Should().Be(JsonValueKind.Null);
        body.GetProperty("playerCount").GetInt32().Should().Be(3,
            "giocano il chiamante, l'amico e l'ospite: chi guarda non gioca e chi è stato tolto non c'è più");

        var game = body.GetProperty("game");
        game.GetProperty("id").GetGuid().Should().Be(gameId);
        game.GetProperty("isPrivate").GetBoolean().Should().BeFalse();
        game.GetProperty("title").GetString().Should().Be("Carcassonne");
        game.GetProperty("tint").GetString().Should().Be("Petrolio", "vale la tinta effettiva: quella dell'admin vince");
        // La copertina della card per questo utente: la sua vince su quella del PDF, quindi il gestore ha letto la
        // voce di libreria del chiamante.
        var expectedCover = await ExpectedCatalogCoverAsync(callerId, gameId);
        expectedCover.Should().Contain("user-covers");
        game.GetProperty("coverUrl").GetString().Should().Be(expectedCover);
    }

    [Fact(DisplayName = "Partita in corso: non quelle create da un altro, anche se il chiamante ci siede (#5464)")]
    public async Task Ignores_sessions_created_by_someone_else()
    {
        var (callerId, token) = await CreateCallerAsync();
        var hostId = await SeedUserAsync("Sara");
        var gameId = await SeedCatalogGameAsync("Azul");

        await SeedLiveSessionAsync(new LiveSeed(hostId, LiveSessionStatus.InProgress, UpdatedAt: HoursAgo(1))
        {
            GameId = gameId,
            StartedAt = HoursAgo(2),
            Seats = [new Seat(hostId, "Sara", PlayerRole.Host), new Seat(callerId, "Aaron")],
        });

        using var response = await GetAsync(token);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent,
            "i posti li scrive chi crea la partita: sedersi col proprio account non la rende la tua");
    }

    [Fact(DisplayName = "Partita in pausa: dice «Paused» e da quando è ferma (#5464)")]
    public async Task Paused_session_carries_its_pause_time()
    {
        var (callerId, token) = await CreateCallerAsync();
        var gameId = await SeedCatalogGameAsync("Wingspan");
        var pausedAt = HoursAgo(2);
        var expectedId = await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Paused, UpdatedAt: pausedAt)
        {
            GameId = gameId,
            StartedAt = HoursAgo(5),
            PausedAt = pausedAt,
            Seats = [new Seat(callerId, "Aaron", PlayerRole.Host), new Seat(null, "Marta")],
        });

        var body = await GetOkAsync(token);

        body.GetProperty("id").GetGuid().Should().Be(expectedId);
        body.GetProperty("status").GetString().Should().Be("Paused");
        body.GetProperty("pausedAt").GetDateTime().Should().BeCloseTo(pausedAt, TimeSpan.FromSeconds(1));
        body.GetProperty("playerCount").GetInt32().Should().Be(2);
    }

    /// <summary>
    /// Una partita a nome libero non ha un gioco, e un gioco cancellato (soft delete del catalogo o di un gioco privato)
    /// non si legge più: in entrambi i casi la barra mostra il nome che la partita porta con sé, in tinta della casa e
    /// senza copertina, e non fa un 500. Un gioco privato di un altro utente non si legge nemmeno: la sua immagine non
    /// è di chi chiede.
    /// </summary>
    [Theory(DisplayName = "Partita in corso: senza un gioco leggibile ripiega sul nome della partita (#5464)")]
    [InlineData("name-only", false)]
    [InlineData("deleted-catalog-game", false)]
    [InlineData("deleted-private-game", true)]
    [InlineData("private-game-of-someone-else", true)]
    public async Task Name_only_and_deleted_game_fall_back_to_the_session_name(string scenario, bool expectedIsPrivate)
    {
        var (callerId, token) = await CreateCallerAsync();
        var otherId = await SeedUserAsync("Sara");
        var seed = new LiveSeed(callerId, LiveSessionStatus.InProgress, UpdatedAt: HoursAgo(1))
        {
            StartedAt = HoursAgo(2),
            GameName = "Il gioco del bar",
        };
        seed = scenario switch
        {
            "name-only" => seed,
            "deleted-catalog-game" => seed with
            {
                GameId = await SeedCatalogGameAsync("Ritirato", game =>
                {
                    game.IsDeleted = true;
                    game.TintOverride = GameTint.Bordeaux;
                }),
            },
            "deleted-private-game" => seed with
            {
                PrivateGameId = await SeedPrivateGameAsync(callerId, "Buttato", imageUrl: "https://images.example.test/b.png", isDeleted: true),
            },
            "private-game-of-someone-else" => seed with
            {
                PrivateGameId = await SeedPrivateGameAsync(otherId, "Del vicino", imageUrl: "https://images.example.test/v.png"),
            },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null),
        };
        var expectedId = await SeedLiveSessionAsync(seed);

        var body = await GetOkAsync(token);

        body.GetProperty("id").GetGuid().Should().Be(expectedId);
        var game = body.GetProperty("game");
        game.GetProperty("id").ValueKind.Should().Be(JsonValueKind.Null);
        game.GetProperty("isPrivate").GetBoolean().Should().Be(expectedIsPrivate);
        game.GetProperty("title").GetString().Should().Be("Il gioco del bar");
        game.GetProperty("tint").GetString().Should().Be("Terracotta");
        game.GetProperty("coverUrl").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory(DisplayName = "Partita in corso: su un gioco privato è privata, in tinta della casa, con la sua immagine (#5464)")]
    [InlineData("https://images.example.test/grande.png", "https://images.example.test/mini.png", "https://images.example.test/grande.png")]
    [InlineData(null, "https://images.example.test/mini.png", "https://images.example.test/mini.png")]
    public async Task Private_game_session_is_private_and_terracotta(string? imageUrl, string? thumbnailUrl, string expectedCover)
    {
        var (callerId, token) = await CreateCallerAsync();
        var privateGameId = await SeedPrivateGameAsync(callerId, "Il prototipo", imageUrl, thumbnailUrl);
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.InProgress, UpdatedAt: HoursAgo(1))
        {
            PrivateGameId = privateGameId,
            StartedAt = HoursAgo(2),
            GameName = "Il prototipo",
            Seats = [new Seat(callerId, "Aaron", PlayerRole.Host)],
        });

        var body = await GetOkAsync(token);

        var game = body.GetProperty("game");
        game.GetProperty("id").GetGuid().Should().Be(privateGameId);
        game.GetProperty("isPrivate").GetBoolean().Should().BeTrue();
        game.GetProperty("title").GetString().Should().Be("Il prototipo");
        game.GetProperty("tint").GetString().Should().Be("Terracotta");
        game.GetProperty("coverUrl").GetString().Should().Be(expectedCover);
    }

    [Fact(DisplayName = "Partita in corso: 204 senza una partita iniziata, 401 senza autenticazione (#5464)")]
    public async Task Endpoint_answers_204_without_a_session_and_401_anonymous()
    {
        var (callerId, token) = await CreateCallerAsync();
        var gameId = await SeedCatalogGameAsync("Catan");
        // Né in preparazione né finita è «in corso».
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Setup, UpdatedAt: HoursAgo(1))
        {
            GameId = gameId,
        });
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, UpdatedAt: HoursAgo(2))
        {
            GameId = gameId,
            StartedAt = HoursAgo(4),
            CompletedAt = HoursAgo(2),
        });

        using var none = await GetAsync(token);
        none.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await none.Content.ReadAsStringAsync(Ct)).Should().BeEmpty();

        using var anonymous = await _factory.CreateClient().GetAsync(Route, Ct);
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── Semina ────────────────────────────────────────────────────────────────

    private sealed record Seat(
        Guid? UserId, string Name, PlayerRole Role = PlayerRole.Player, bool IsActive = true);

    /// <summary>
    /// Una partita come riga. <c>CreatedAt</c> sta sempre prima di <c>UpdatedAt</c>: quello che i test fanno variare
    /// è <c>UpdatedAt</c>, il criterio con cui la lettura sceglie.
    /// </summary>
    private sealed record LiveSeed(Guid CreatedBy, LiveSessionStatus Status, DateTime UpdatedAt)
    {
        public Guid? GameId { get; init; }
        public Guid? PrivateGameId { get; init; }
        public string GameName { get; init; } = "Partita di prova";
        public DateTime? StartedAt { get; init; }
        public DateTime? PausedAt { get; init; }
        public DateTime? CompletedAt { get; init; }
        public IReadOnlyList<Seat> Seats { get; init; } = [];
    }

    private async Task<Guid> SeedLiveSessionAsync(LiveSeed seed)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var liveId = Guid.NewGuid();
        var players = seed.Seats.Select((seat, index) => new SessionPlayerEntity
        {
            Id = Guid.NewGuid(),
            LiveGameSessionId = liveId,
            UserId = seat.UserId,
            DisplayName = seat.Name,
            Color = ((PlayerColor)index).ToString(),
            Role = seat.Role.ToString(),
            JoinedAt = seed.UpdatedAt,
            IsActive = seat.IsActive,
        }).ToList();

        var live = new LiveGameSessionEntity
        {
            Id = liveId,
            SessionCode = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
            GameId = seed.GameId,
            PrivateGameId = seed.PrivateGameId,
            GameName = seed.GameName,
            CreatedByUserId = seed.CreatedBy,
            Status = (int)seed.Status,
            CreatedAt = seed.UpdatedAt.AddHours(-1),
            StartedAt = seed.StartedAt,
            PausedAt = seed.PausedAt,
            CompletedAt = seed.CompletedAt,
            UpdatedAt = seed.UpdatedAt,
            ScoringConfigJson = """{"enabledDimensions":["points"],"dimensionUnits":{"points":"pts"}}""",
        };
        foreach (var player in players)
            live.Players.Add(player);

        db.LiveGameSessions.Add(live);
        await db.SaveChangesAsync(Ct);
        return liveId;
    }

    /// <summary>Al secondo: Postgres tiene i microsecondi, e le date seminate si confrontano con quelle lette.</summary>
    private static DateTime HoursAgo(int hours)
    {
        var then = DateTime.UtcNow.AddHours(-hours);
        return new DateTime(then.Ticks - (then.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }

    private async Task<Guid> SeedUserAsync(string displayName)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var userId = Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = userId,
            Email = $"in-progress-live-{userId:N}@test.local",
            DisplayName = displayName,
            PasswordHash = "not-a-real-hash",
            Role = "user",
            Tier = "free",
            Status = "Active",
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow,
        });

        await db.SaveChangesAsync(Ct);
        return userId;
    }

    private async Task<(Guid UserId, string Token)> CreateCallerAsync()
    {
        var callerId = await SeedUserAsync("Aaron");
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await TestSessionHelper.CreateUserSessionAsync(db, callerId, Ct);
    }

    private async Task<Guid> SeedCatalogGameAsync(string title, Action<SharedGameEntity>? configure = null)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var game = new SharedGameEntity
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
            CreatedBy = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow,
        };
        configure?.Invoke(game);
        db.SharedGames.Add(game);
        await db.SaveChangesAsync(Ct);
        return game.Id;
    }

    private async Task SeedLibraryEntryAsync(Guid userId, Guid sharedGameId, string? customCoverR2Key = null)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        db.UserLibraryEntries.Add(new UserLibraryEntryEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            SharedGameId = sharedGameId,
            AddedAt = DateTime.UtcNow,
            CustomCoverR2Key = customCoverR2Key,
            CurrentState = (int)GameStateType.Owned,
        });
        await db.SaveChangesAsync(Ct);
    }

    private async Task<Guid> SeedPrivateGameAsync(
        Guid ownerId, string title, string? imageUrl = null, string? thumbnailUrl = null, bool isDeleted = false)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var game = new PrivateGameEntity
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            Title = title,
            MinPlayers = 1,
            MaxPlayers = 4,
            Source = PrivateGameSource.Manual,
            ImageUrl = imageUrl,
            ThumbnailUrl = thumbnailUrl,
            IsDeleted = isDeleted,
            DeletedAt = isDeleted ? DateTime.UtcNow : null,
        };
        db.PrivateGames.Add(game);
        await db.SaveChangesAsync(Ct);
        return game.Id;
    }

    /// <summary>La copertina della card per il chiamante, risolta come la risolve la libreria, da ciò che legge lo scope.</summary>
    private async Task<string?> ExpectedCatalogCoverAsync(Guid userId, Guid sharedGameId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var blob = scope.ServiceProvider.GetRequiredService<IBlobStorageService>();

        var game = await db.SharedGames.AsNoTracking()
            .Include(g => g.CoverAssignments)
            .SingleAsync(g => g.Id == sharedGameId, Ct);
        var entry = await db.UserLibraryEntries.AsNoTracking()
            .SingleOrDefaultAsync(e => e.UserId == userId && e.SharedGameId == sharedGameId, Ct);

        return await CoverUrlResolver.ResolveForUserAsync(game, entry, CoverContext.Card, blob);
    }

    // ── HTTP ──────────────────────────────────────────────────────────────────

    private async Task<HttpResponseMessage> GetAsync(string token) =>
        await _factory.CreateClient().SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, Route, token), Ct);

    private async Task<JsonElement> GetOkAsync(string token)
    {
        using var response = await GetAsync(token);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);

        using var json = JsonDocument.Parse(text);
        return json.RootElement.Clone();
    }
}
