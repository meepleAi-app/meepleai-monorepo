using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.GameManagement;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// La fixture di <see cref="RecentCompanionsQueryTests"/>: host e database per classe. Ogni test semina il proprio
/// chiamante e le proprie partite: i compagni sono per utente, quindi le righe degli altri test non li toccano.
/// </summary>
public sealed class RecentCompanionsHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "recent_companions");

/// <summary>
/// #5315 — <c>GET /api/v1/live-sessions/recent-companions</c>: le persone con cui l'utente ha giocato di recente,
/// per il foglio «Chi gioca?». Lette dalle partite live degli ultimi 90 giorni in cui l'utente era il creatore o un
/// giocatore seduto col suo account.
/// </summary>
/// <remarks>
/// Integrazione e non unit: la query è una proiezione EF su Postgres (la finestra dei 90 giorni è un
/// <c>COALESCE</c>, la partecipazione un <c>EXISTS</c>). Le partite si seminano come righe, con date esatte.
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5315")]
public sealed class RecentCompanionsQueryTests : IClassFixture<RecentCompanionsHostFixture>
{
    private const string CompanionsRoute = "/api/v1/live-sessions/recent-companions";

    private readonly WebApplicationFactory<Program> _factory;

    public RecentCompanionsQueryTests(RecentCompanionsHostFixture host)
    {
        _factory = host.Factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(DisplayName = "Un compagno con account è uno, col nome dell'ultima partita; il chiamante non c'è (#5315)")]
    public async Task Companions_GroupAccountsByUserId_WithTheLatestName_AndLeaveOutTheCaller()
    {
        var (callerId, token) = await CreateCallerAsync();
        var friendId = await SeedUserAsync();

        // Creata dal chiamante, dieci giorni fa: l'amica col nome di allora.
        await SeedLiveSessionAsync(callerId, DaysAgo(10),
            new Seat(callerId, "Aaron", Role: PlayerRole.Host), new Seat(friendId, "Giuly"));
        // Creata dall'amica, con il chiamante seduto: il nome di oggi.
        await SeedLiveSessionAsync(friendId, DaysAgo(2),
            new Seat(friendId, "Giulia", Role: PlayerRole.Host), new Seat(callerId, "Aaron"));

        var companions = await GetCompanionsOkAsync(token);

        companions.Should().ContainSingle("un account è una persona, qualunque nome abbia usato");
        var friend = companions[0];
        friend.UserId.Should().Be(friendId);
        friend.DisplayName.Should().Be("Giulia", "il nome dell'ultima partita");
        friend.LastPlayedAt.Should().BeCloseTo(DaysAgo(2), TimeSpan.FromSeconds(1));
    }

    [Fact(DisplayName = "Gli ospiti si raggruppano per nome, senza maiuscole e spazi in più (#5315)")]
    public async Task Companions_GroupGuestsByNormalizedName()
    {
        var (callerId, token) = await CreateCallerAsync();

        await SeedLiveSessionAsync(callerId, DaysAgo(5),
            new Seat(callerId, "Aaron"), new Seat(null, "marco"), new Seat(null, "Marco Rossi"));
        await SeedLiveSessionAsync(callerId, DaysAgo(3),
            new Seat(callerId, "Aaron"), new Seat(null, "  MARCO  "), new Seat(null, "marco   rossi"));
        await SeedLiveSessionAsync(callerId, DaysAgo(1),
            new Seat(callerId, "Aaron"), new Seat(null, "Marco "));

        var companions = await GetCompanionsOkAsync(token);

        companions.Select(c => (c.UserId, c.DisplayName)).Should().Equal(
            [((Guid?)null, "Marco"), ((Guid?)null, "marco rossi")],
            "«Marco », «marco» e «  MARCO  » sono la stessa persona, col nome dell'ultima partita");
        companions[0].LastPlayedAt.Should().BeCloseTo(DaysAgo(1), TimeSpan.FromSeconds(1));
        companions[1].LastPlayedAt.Should().BeCloseTo(DaysAgo(3), TimeSpan.FromSeconds(1));
    }

    [Fact(DisplayName = "In ordine dall'ultima partita, al massimo otto (#5315)")]
    public async Task Companions_AreOrderedByLastGame_AndAtMostEight()
    {
        var (callerId, token) = await CreateCallerAsync();

        // L'ospite N ha giocato N giorni fa: l'1 è il più recente.
        for (var n = 10; n >= 1; n--)
        {
            await SeedLiveSessionAsync(callerId, DaysAgo(n), new Seat(callerId, "Aaron"), new Seat(null, $"Ospite {n}"));
        }

        var companions = await GetCompanionsOkAsync(token);

        companions.Select(c => c.DisplayName).Should().Equal(
            Enumerable.Range(1, 8).Select(n => $"Ospite {n}"),
            "i più recenti per primi, e il foglio ne mostra otto");
    }

    [Fact(DisplayName = "Niente oltre 90 giorni, né dalle partite senza il chiamante, né chi guardava o era stato tolto (#5315)")]
    public async Task Companions_LeaveOutOldGames_GamesWithoutTheCaller_SpectatorsAndRemovedPlayers()
    {
        var (callerId, token) = await CreateCallerAsync();
        var strangerId = await SeedUserAsync();

        await SeedLiveSessionAsync(callerId, DaysAgo(91), new Seat(callerId, "Aaron"), new Seat(null, "Vecchio"));
        await SeedLiveSessionAsync(callerId, DaysAgo(89),
            new Seat(callerId, "Aaron"),
            new Seat(null, "Recente"),
            new Seat(null, "Spettatore", Role: PlayerRole.Spectator),
            new Seat(null, "Tolto", IsActive: false));
        // Una partita di un altro, senza il chiamante.
        await SeedLiveSessionAsync(strangerId, DaysAgo(1), new Seat(strangerId, "Sara"), new Seat(null, "Estraneo"));
        // Una partita di un altro da cui il chiamante era stato tolto.
        await SeedLiveSessionAsync(strangerId, DaysAgo(1),
            new Seat(strangerId, "Sara"), new Seat(callerId, "Aaron", IsActive: false), new Seat(null, "Lontano"));

        var companions = await GetCompanionsOkAsync(token);

        companions.Select(c => c.DisplayName).Should().Equal("Recente");
    }

    [Fact(DisplayName = "Una partita di un altro in cui il chiamante guardava soltanto non porta compagni (#5315)")]
    public async Task Companions_LeaveOutGamesWhereTheCallerWasOnlyASpectator()
    {
        var (callerId, token) = await CreateCallerAsync();
        var strangerId = await SeedUserAsync();

        // Il chiamante siede col suo account, ma da spettatore: non ha giocato quella partita.
        await SeedLiveSessionAsync(strangerId, DaysAgo(1),
            new Seat(strangerId, "Sara", Role: PlayerRole.Host),
            new Seat(callerId, "Aaron", Role: PlayerRole.Spectator),
            new Seat(null, "Ospite di Sara"));

        var companions = await GetCompanionsOkAsync(token);

        companions.Should().BeEmpty("chi guarda non gioca: le persone di quella partita non sono suoi compagni");
    }

    // ── Contratto HTTP (letto come lo leggerà il frontend) ─────────────────────────

    private sealed record CompanionBody(Guid? UserId, string DisplayName, DateTime LastPlayedAt);

    // ── Semina ────────────────────────────────────────────────────────────────

    private sealed record Seat(Guid? UserId, string Name, bool IsActive = true, PlayerRole Role = PlayerRole.Player);

    /// <summary>
    /// Una partita completata come riga, cominciata e creata in <paramref name="playedAt"/>, finita un'ora dopo.
    /// </summary>
    private async Task SeedLiveSessionAsync(Guid createdBy, DateTime playedAt, params Seat[] seats)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var liveId = Guid.NewGuid();
        var players = seats.Select((seat, index) => new SessionPlayerEntity
        {
            Id = Guid.NewGuid(),
            LiveGameSessionId = liveId,
            UserId = seat.UserId,
            DisplayName = seat.Name,
            Color = ((PlayerColor)index).ToString(),
            Role = seat.Role.ToString(),
            JoinedAt = playedAt,
            IsActive = seat.IsActive,
        }).ToList();

        var live = new LiveGameSessionEntity
        {
            Id = liveId,
            SessionCode = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
            GameName = "Partita di prova",
            CreatedByUserId = createdBy,
            Status = (int)LiveSessionStatus.Completed,
            CreatedAt = playedAt,
            StartedAt = playedAt,
            CompletedAt = playedAt.AddHours(1),
            UpdatedAt = playedAt.AddHours(1),
            ScoringConfigJson = """{"enabledDimensions":["points"],"dimensionUnits":{"points":"pts"}}""",
            TurnOrderJson = JsonSerializer.Serialize(players.Select(p => p.Id)),
        };
        foreach (var player in players)
            live.Players.Add(player);

        db.LiveGameSessions.Add(live);
        await db.SaveChangesAsync(Ct);
    }

    private static DateTime DaysAgo(int days) => Today.AddDays(-days);

    /// <summary>Al secondo e fisso per la classe: le date seminate si confrontano con quelle lette.</summary>
    private static readonly DateTime Today = TruncateToSecond(DateTime.UtcNow);

    private static DateTime TruncateToSecond(DateTime value) =>
        new(value.Ticks - (value.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);

    // ── Helper ───────────────────────────────────────────────────────────────

    private async Task<List<CompanionBody>> GetCompanionsOkAsync(string token)
    {
        var client = _factory.CreateClient();
        var request = TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, CompanionsRoute, token);
        var response = await client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var companions = await response.Content.ReadFromJsonAsync<List<CompanionBody>>(Ct);
        companions.Should().NotBeNull();
        return companions!;
    }

    private async Task<(Guid UserId, string Token)> CreateCallerAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: Ct);
    }

    private async Task<Guid> SeedUserAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var userId = Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = userId,
            Email = $"recent-companions-{userId:N}@test.local",
            DisplayName = "Recent Companions Test User",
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
}
