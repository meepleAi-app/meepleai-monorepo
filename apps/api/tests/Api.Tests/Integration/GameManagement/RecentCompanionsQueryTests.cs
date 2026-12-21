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
/// per il foglio «Chi gioca?». Lette dalle partite live degli ultimi 90 giorni create dall'utente (decisione del
/// 2026-12-13): un posto lo scrive chi crea la partita, quindi le partite degli altri non entrano, anche con l'utente
/// seduto col suo account. Un compagno con account porta il nome del suo profilo, non l'etichetta del posto.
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

    [Fact(DisplayName = "Un compagno con account è uno, col nome del suo profilo; il chiamante non c'è (#5315)")]
    public async Task Companions_GroupAccountsByUserId_WithTheProfileName_AndLeaveOutTheCaller()
    {
        var (callerId, token) = await CreateCallerAsync();
        var friendId = await SeedUserAsync("Giulia Bianchi");

        // Due partite del chiamante, con l'amica seduta col suo account sotto due etichette diverse dal profilo.
        await SeedLiveSessionAsync(callerId, DaysAgo(10),
            new Seat(callerId, "Aaron", Role: PlayerRole.Host), new Seat(friendId, "Giuly"));
        await SeedLiveSessionAsync(callerId, DaysAgo(2),
            new Seat(callerId, "Aaron", Role: PlayerRole.Host), new Seat(friendId, "Giulia"));

        var companions = await GetCompanionsOkAsync(token);

        companions.Should().ContainSingle("un account è una persona, qualunque etichetta abbia avuto il suo posto");
        var friend = companions[0];
        friend.UserId.Should().Be(friendId);
        friend.DisplayName.Should().Be("Giulia Bianchi",
            "il nome di un account è quello del suo profilo: l'etichetta del posto la sceglie chi lo scrive");
        friend.LastPlayedAt.Should().BeCloseTo(DaysAgo(2), TimeSpan.FromSeconds(1));
    }

    [Theory(DisplayName = "Un compagno con account senza nome nel profilo: l'etichetta del posto (#5315)")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Companions_AccountWithABlankProfileName_FallsBackToTheSeatLabel(string profileName)
    {
        var (callerId, token) = await CreateCallerAsync();
        var friendId = await SeedUserAsync(profileName);

        await SeedLiveSessionAsync(callerId, DaysAgo(1),
            new Seat(callerId, "Aaron", Role: PlayerRole.Host), new Seat(friendId, "Giulia"));

        var companions = await GetCompanionsOkAsync(token);

        companions.Select(c => (c.UserId, c.DisplayName)).Should().Equal(
            [((Guid?)friendId, "Giulia")],
            "un profilo senza nome non dice chi è: resta l'etichetta, che in una partita del chiamante ha scritto lui");
    }

    [Fact(DisplayName = "Un compagno col nome del profilo oltre i 50 caratteri lo ha accorciato al limite di un posto (#5315)")]
    public async Task Companions_ProfileNameLongerThanASeat_IsCutToTheSeatLimit()
    {
        var (callerId, token) = await CreateCallerAsync();
        // 60 caratteri: il profilo ne accetta 100 (la colonna 128), un posto 50 (PlayerNameLimit, #5150).
        var profileName = "Giulia Bianchi " + new string('x', 45);
        var friendId = await SeedUserAsync(profileName);

        await SeedLiveSessionAsync(callerId, DaysAgo(1),
            new Seat(callerId, "Aaron", Role: PlayerRole.Host), new Seat(friendId, "Giulia"));

        var companions = await GetCompanionsOkAsync(token);

        companions.Select(c => (c.UserId, c.DisplayName)).Should().Equal(
            [((Guid?)friendId, profileName[..50])],
            "il foglio fa sedere un compagno col nome che riceve, e oltre i 50 caratteri lo rifiuta: niente tocco");
    }

    [Theory(DisplayName = "Un compagno col nome del profilo che mostra un indirizzo email: l'etichetta del posto (#5315)")]
    [InlineData("Marta ({email})")]
    [InlineData("{email}")]
    [InlineData("dj@home.tv")]
    public async Task Companions_ProfileNameThatShowsAnAddress_FallsBackToTheSeatLabel(string profileTemplate)
    {
        var (callerId, token) = await CreateCallerAsync();
        // Il profilo rifiuta una «@» nel nome, OAuth e un admin no (PlayerDisplayNames, #4780).
        var email = $"marta-{Guid.NewGuid():N}@test.local";
        var friendId = await SeedUserAsync(profileTemplate.Replace("{email}", email, StringComparison.Ordinal), email);

        await SeedLiveSessionAsync(callerId, DaysAgo(1),
            new Seat(callerId, "Aaron", Role: PlayerRole.Host), new Seat(friendId, "Marta"));

        var companions = await GetCompanionsOkAsync(token);

        companions.Select(c => (c.UserId, c.DisplayName)).Should().Equal(
            [((Guid?)friendId, "Marta")],
            "il nome che gli altri giocatori vedono non è mai l'indirizzo di un account, né qualcosa con la sua forma");
    }

    [Theory(DisplayName = "Un compagno col nome del profilo uguale alla parte dell'indirizzo prima della «@»: l'etichetta del posto (#5338)")]
    [Trait("Issue", "5338")]
    [InlineData("{local}")]
    [InlineData("{LOCAL}")]
    [InlineData("{local} (2)")]
    public async Task Companions_ProfileNameThatIsThePartBeforeTheAt_FallsBackToTheSeatLabel(string profileTemplate)
    {
        // #5338: i compagni li sceglie chi crea la partita, collegando qualunque account. Il nome del profilo di un
        // account che chi legge ha fatto sedere non deve dirgli la parte del suo indirizzo prima della «@».
        var (callerId, token) = await CreateCallerAsync();
        var local = $"marta.rossi.{Guid.NewGuid():N}"[..30];
        var friendId = await SeedUserAsync(
            profileTemplate
                .Replace("{local}", local, StringComparison.Ordinal)
                .Replace("{LOCAL}", local.ToUpperInvariant(), StringComparison.Ordinal),
            $"{local}@test.local");

        await SeedLiveSessionAsync(callerId, DaysAgo(1),
            new Seat(callerId, "Aaron", Role: PlayerRole.Host), new Seat(friendId, "Marta"));

        var companions = await GetCompanionsOkAsync(token);

        companions.Select(c => (c.UserId, c.DisplayName)).Should().Equal(
            [((Guid?)friendId, "Marta")],
            "la parte dell'indirizzo prima della «@» non arriva a chi ha collegato l'account");
    }

    [Fact(DisplayName = "Le partite create da un altro non portano compagni, anche col chiamante seduto (#5315)")]
    public async Task Companions_LeaveOutGamesCreatedByOthers_EvenWithTheCallerSeated()
    {
        var (callerId, token) = await CreateCallerAsync();
        var otherId = await SeedUserAsync("Sara");
        var accountOfOtherId = await SeedUserAsync("Giulia Bianchi");

        // Un'altra persona fa sedere il chiamante col suo account: una partita creata e mai avviata (non costa quota),
        // una completata, una in cui il chiamante guardava soltanto. Le etichette le sceglie lei.
        await SeedUnstartedLiveSessionAsync(otherId, DaysAgo(1),
            new Seat(otherId, "Sara", Role: PlayerRole.Host),
            new Seat(callerId, "Aaron"),
            new Seat(accountOfOtherId, "Supporto MeepleAI"),
            new Seat(null, "Ospite di Sara"));
        await SeedLiveSessionAsync(otherId, DaysAgo(2),
            new Seat(otherId, "Sara", Role: PlayerRole.Host),
            new Seat(callerId, "Aaron"),
            new Seat(null, "Marco"));
        await SeedLiveSessionAsync(otherId, DaysAgo(3),
            new Seat(otherId, "Sara", Role: PlayerRole.Host),
            new Seat(callerId, "Aaron", Role: PlayerRole.Spectator),
            new Seat(null, "Luca"));

        var companions = await GetCompanionsOkAsync(token);

        companions.Should().BeEmpty(
            "i posti di una partita li scrive chi la crea: dalle partite degli altri nessun nome entra fra i compagni");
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

    [Fact(DisplayName = "Niente oltre 90 giorni, né dalle partite degli altri, né chi guardava o era stato tolto (#5315)")]
    public async Task Companions_LeaveOutOldGames_GamesOfOthers_SpectatorsAndRemovedPlayers()
    {
        var (callerId, token) = await CreateCallerAsync();
        var strangerId = await SeedUserAsync();
        var spectatorAccountId = await SeedUserAsync("Spettatrice");

        await SeedLiveSessionAsync(callerId, DaysAgo(91), new Seat(callerId, "Aaron"), new Seat(null, "Vecchio"));
        await SeedLiveSessionAsync(callerId, DaysAgo(89),
            new Seat(callerId, "Aaron"),
            new Seat(null, "Recente"),
            new Seat(null, "Spettatore", Role: PlayerRole.Spectator),
            new Seat(spectatorAccountId, "Spettatrice con account", Role: PlayerRole.Spectator),
            new Seat(null, "Tolto", IsActive: false));
        // Una partita di un altro, senza il chiamante.
        await SeedLiveSessionAsync(strangerId, DaysAgo(1), new Seat(strangerId, "Sara"), new Seat(null, "Estraneo"));
        // Una partita di un altro da cui il chiamante era stato tolto.
        await SeedLiveSessionAsync(strangerId, DaysAgo(1),
            new Seat(strangerId, "Sara"), new Seat(callerId, "Aaron", IsActive: false), new Seat(null, "Lontano"));

        var companions = await GetCompanionsOkAsync(token);

        companions.Select(c => c.DisplayName).Should().Equal("Recente");
    }

    // ── Contratto HTTP (letto come lo leggerà il frontend) ─────────────────────────

    private sealed record CompanionBody(Guid? UserId, string DisplayName, DateTime LastPlayedAt);

    // ── Semina ────────────────────────────────────────────────────────────────

    private sealed record Seat(Guid? UserId, string Name, bool IsActive = true, PlayerRole Role = PlayerRole.Player);

    /// <summary>
    /// Una partita completata come riga, cominciata e creata in <paramref name="playedAt"/>, finita un'ora dopo.
    /// </summary>
    private Task SeedLiveSessionAsync(Guid createdBy, DateTime playedAt, params Seat[] seats) =>
        SeedLiveSessionAsync(createdBy, LiveSessionStatus.Completed, playedAt, seats);

    /// <summary>Una partita creata in <paramref name="createdAt"/> e mai avviata: nessuna quota, nessun inizio.</summary>
    private Task SeedUnstartedLiveSessionAsync(Guid createdBy, DateTime createdAt, params Seat[] seats) =>
        SeedLiveSessionAsync(createdBy, LiveSessionStatus.Created, createdAt, seats);

    private async Task SeedLiveSessionAsync(Guid createdBy, LiveSessionStatus status, DateTime playedAt, Seat[] seats)
    {
        var completed = status == LiveSessionStatus.Completed;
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
            Status = (int)status,
            CreatedAt = playedAt,
            StartedAt = completed ? playedAt : null,
            CompletedAt = completed ? playedAt.AddHours(1) : null,
            UpdatedAt = completed ? playedAt.AddHours(1) : playedAt,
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

    /// <summary>Il chiamante, col nome «Aaron» nel profilo.</summary>
    private async Task<(Guid UserId, string Token)> CreateCallerAsync()
    {
        var callerId = await SeedUserAsync("Aaron");
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await TestSessionHelper.CreateUserSessionAsync(db, callerId, Ct);
    }

    /// <summary>Un utente col nome <paramref name="displayName"/> nel profilo, e l'indirizzo <paramref name="email"/>.</summary>
    private async Task<Guid> SeedUserAsync(string displayName = "Recent Companions Test User", string? email = null)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var userId = Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = userId,
            Email = email ?? $"recent-companions-{userId:N}@test.local",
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
}
