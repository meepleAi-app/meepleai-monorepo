using System.Net;
using System.Text.Json;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.GameManagement;
using Api.Infrastructure.Entities.SessionTracking;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>La fixture di <see cref="GameNightSharedSummaryEndpointsTests"/>: host per classe, database fresco per test.</summary>
public sealed class GameNightSharedSummaryHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "gn_shared_summary");

/// <summary>
/// #5323: the shared summary of a night (<c>GET /api/v1/game-nights/shared/{token}/summary</c>) is anonymous, the
/// token being its only credential. The names in it are seat names, written through <c>ForOthers</c> when the night
/// started: they keep the part of the address before the «@» that an accepted invitation stores as the name, and a
/// typed seat name can be the address itself. On this route they go through <c>ForPublic</c>, judged against the
/// address of the linked user; the participants' own summary keeps them.
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5323")]
public sealed class GameNightSharedSummaryEndpointsTests
    : IClassFixture<GameNightSharedSummaryHostFixture>, IAsyncLifetime
{
    // The seat names and the addresses of the users they are linked to (one per user: users.Email is unique).
    private const string MartaAddress = "marta.rossi@example.test";      // her seat is the address
    private const string LucaAddress = "luca.bianchi@example.test";      // his seat holds the address
    private const string PaoloAddress = "paolo.neri@example.test";       // his seat is the part before the @
    private const string OtherPaoloAddress = "paolo.neri@altro.test";    // seated as «paolo.neri (2)»
    private const string GuestAddress = "ospite.gialli@example.test";    // a guest (no account) typed it as the name
    private const string AnnaAddress = "anna.verdi@example.test";        // her seat is «Anna», fit to show

    private readonly GameNightSharedSummaryHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public GameNightSharedSummaryEndpointsTests(GameNightSharedSummaryHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
        _client = _hostFixture.Client;
    }

    // Host, client e database appartengono alla fixture.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task SharedSummary_shows_no_address_nor_its_part_before_the_at_and_keeps_ranks_and_the_fit_name()
    {
        var night = await SeedNightAsync(organizerId: null);

        var response = await _client.GetAsync($"/api/v1/game-nights/shared/{night.ShareToken}/summary", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        foreach (var address in new[]
                 { MartaAddress, LucaAddress, PaoloAddress, OtherPaoloAddress, GuestAddress, AnnaAddress })
        {
            ShouldNotExposeTheAddress(body, address);
        }

        using var json = JsonDocument.Parse(body);
        var games = json.RootElement.GetProperty("games").EnumerateArray()
            .ToDictionary(g => g.GetProperty("sessionId").GetGuid());

        // The winner of a game has no name when the name is not fit to show: the MVP groups by name, and «Giocatore»
        // would merge different people. The winner's id and the count of winners stay true.
        var first = games[night.Sessions[0]];
        first.GetProperty("winnerName").ValueKind.Should().Be(JsonValueKind.Null, "the winner's seat is the local part");
        first.GetProperty("winnerId").GetGuid().Should().Be(night.Winners[0]);
        TopPlayers(first).Should().Equal(("Giocatore", 1), ("Giocatore", 2), ("Anna", 3));

        var second = games[night.Sessions[1]];
        second.GetProperty("winnerName").ValueKind.Should().Be(JsonValueKind.Null, "the winner's seat is the address");
        TopPlayers(second).Should().Equal(
            new[] { ("Giocatore", 1), ("Giocatore", 2), ("Anna", 3) },
            "nobody leaves the leaderboard, a guest with an address as the name included: only the name is neutral");

        var third = games[night.Sessions[2]];
        third.GetProperty("winnerName").GetString().Should().Be("Anna", "a usable name is shown as it is");
        TopPlayers(third).Should().Equal(
            new[] { ("Anna", 1), ("Giocatore", 2) },
            "«paolo.neri (2)» is the part before the @ of the second paolo.neri, with the seat suffix");

        json.RootElement.GetProperty("kpis").GetProperty("winnersCount").GetInt32().Should().Be(3);
        var mvp = json.RootElement.GetProperty("mvp");
        mvp.GetProperty("playerName").GetString().Should().Be(
            "Anna", "two wins of two different people are not one «Giocatore» with two wins");
        mvp.GetProperty("wins").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task SharedSummary_names_no_mvp_rather_than_the_runner_up_when_the_one_with_most_wins_is_hidden()
    {
        string shareToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            var paolo = AddUser(db, PaoloAddress, "paolo.neri");
            var anna = AddUser(db, AnnaAddress, "Anna");
            var gameId = AddGame(db, anna);

            // «paolo.neri» (the part before the @) wins two games, «Anna» one; a guest the host named with an
            // address inside a longer name sits third in the first game.
            var first = AddTrackingSession(db, gameId, anna, "GNM001",
                (paolo, "paolo.neri", 1), (anna, "Anna", 2), (null, $"Ospite ({GuestAddress})", 3));
            var second = AddTrackingSession(db, gameId, anna, "GNM002", (anna, "Anna", 1), (paolo, "paolo.neri", 2));
            var third = AddTrackingSession(db, gameId, anna, "GNM003", (paolo, "paolo.neri", 1), (anna, "Anna", 2));
            (_, shareToken) = AddSharedNight(db, anna, gameId, first, second, third);
            await db.SaveChangesAsync(Ct);
        }

        var response = await _client.GetAsync($"/api/v1/game-nights/shared/{shareToken}/summary", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        ShouldNotExposeTheAddress(body, PaoloAddress);
        ShouldNotExposeTheAddress(body, GuestAddress);

        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("kpis").GetProperty("winnersCount").GetInt32().Should().Be(3);
        json.RootElement.GetProperty("mvp").ValueKind.Should().Be(
            JsonValueKind.Null,
            "the most wins are «paolo.neri»'s, who has no public name: «Anna, 1 win» would crown the runner-up");
        var firstGame = json.RootElement.GetProperty("games").EnumerateArray().First();
        TopPlayers(firstGame).Should().Equal(("Giocatore", 1), ("Anna", 2), ("Giocatore", 3));
    }

    /// <summary>
    /// #5338: a seat linked to an account can carry a name the account's owner never chose — written by a host who
    /// added a player at the live table of the night, whom the tracking session follows. Judged against the account's
    /// address, that name made the page an oracle on the part before the «@». A linked seat shows the account's profile
    /// name instead, as the winner of a game and in its leaderboard.
    /// </summary>
    [Fact]
    [Trait("Issue", "5338")]
    public async Task SharedSummary_names_a_linked_seat_by_the_profile_whatever_the_seat_says()
    {
        var probe = "m (" + new string('7', 46) + ")";
        Guid[] sessions;
        string shareToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            var anna = AddUser(db, AnnaAddress, "Anna");
            var marta = AddUser(db, MartaAddress, "Marta");          // a name fit to show
            var paolo = AddUser(db, PaoloAddress, "paolo.neri");     // the part before the @
            var gameId = AddGame(db, anna);

            // Marta wins each game under a different seat name; Paolo, second, too.
            var first = AddTrackingSession(db, gameId, anna, "GNP001", (marta, "marta.rossi", 1), (paolo, "paolo.neri", 2));
            var second = AddTrackingSession(db, gameId, anna, "GNP002", (marta, "Il Capitano", 1), (paolo, "La Vedetta", 2));
            var third = AddTrackingSession(db, gameId, anna, "GNP003",
                (marta, probe, 1), (paolo, "p (" + new string('7', 46) + ")", 2));
            (_, shareToken) = AddSharedNight(db, anna, gameId, first, second, third);
            sessions = [first.SessionId, second.SessionId, third.SessionId];
            await db.SaveChangesAsync(Ct);
        }

        var response = await _client.GetAsync($"/api/v1/game-nights/shared/{shareToken}/summary", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        var games = json.RootElement.GetProperty("games").EnumerateArray()
            .ToDictionary(g => g.GetProperty("sessionId").GetGuid());
        foreach (var sessionId in sessions)
        {
            games[sessionId].GetProperty("winnerName").GetString().Should().Be("Marta");
            TopPlayers(games[sessionId]).Should().Equal(("Marta", 1), ("Giocatore", 2));
        }
        foreach (var seatName in new[] { "marta.rossi", "Il Capitano", "La Vedetta", probe })
        {
            body.Should().NotContain(seatName, "the name on the seat is not what a stranger reads");
        }
        var mvp = json.RootElement.GetProperty("mvp");
        mvp.GetProperty("playerName").GetString().Should().Be("Marta");
        mvp.GetProperty("wins").GetInt32().Should().Be(3, "the three wins are one account's, whatever its seats say");
    }

    [Fact]
    [Trait("Issue", "5338")]
    public async Task SharedSummary_names_no_mvp_when_a_hidden_account_wins_most_under_different_seat_names()
    {
        string shareToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            var paolo = AddUser(db, PaoloAddress, "paolo.neri");     // a profile no stranger may read
            var anna = AddUser(db, AnnaAddress, "Anna");
            var gameId = AddGame(db, anna);

            var first = AddTrackingSession(db, gameId, anna, "GNH001", (paolo, "Il Capitano", 1), (anna, "Anna", 2));
            var second = AddTrackingSession(db, gameId, anna, "GNH002", (paolo, "La Vedetta", 1), (anna, "Anna", 2));
            var third = AddTrackingSession(db, gameId, anna, "GNH003", (anna, "Anna", 1), (paolo, "Paolo", 2));
            (_, shareToken) = AddSharedNight(db, anna, gameId, first, second, third);
            await db.SaveChangesAsync(Ct);
        }

        var response = await _client.GetAsync($"/api/v1/game-nights/shared/{shareToken}/summary", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("mvp").ValueKind.Should().Be(
            JsonValueKind.Null,
            "Paolo won two games under two seat names and has no public name: «Anna, 1 win» would crown the runner-up");
    }

    [Fact]
    [Trait("Issue", "5338")]
    public async Task SharedSummary_counts_the_wins_of_each_player_apart_even_under_the_same_seat_name()
    {
        string shareToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            var lucaRossi = AddUser(db, "luca.rossi@example.test", "Luca Rossi");
            var lucaBianchi = AddUser(db, "luca.bianchi@example.test", "Luca Bianchi");
            var anna = AddUser(db, AnnaAddress, "Anna");
            var gameId = AddGame(db, anna);

            // Three different people the host seated as «Luca» (two accounts and a guest), and another guest.
            var first = AddTrackingSession(db, gameId, anna, "GNL001", (lucaRossi, "Luca", 1), (anna, "Anna", 2));
            var second = AddTrackingSession(db, gameId, anna, "GNL002", (lucaBianchi, "Luca", 1), (anna, "Anna", 2));
            var third = AddTrackingSession(db, gameId, anna, "GNL003", (null, "Luca", 1), (anna, "Anna", 2));
            var fourth = AddTrackingSession(db, gameId, anna, "GNL004", (null, "Gino", 1), (anna, "Anna", 2));
            (_, shareToken) = AddSharedNight(db, anna, gameId, first, second, third, fourth);
            await db.SaveChangesAsync(Ct);
        }

        var response = await _client.GetAsync($"/api/v1/game-nights/shared/{shareToken}/summary", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("games").EnumerateArray()
            .Select(g => g.GetProperty("winnerName").GetString())
            .Should().Equal("Luca Rossi", "Luca Bianchi", "Luca", "Gino");
        var mvp = json.RootElement.GetProperty("mvp");
        mvp.GetProperty("playerName").GetString().Should().Be("Luca Rossi", "the first of four players with one win each");
        mvp.GetProperty("wins").GetInt32().Should().Be(1, "the wins of the others are not his, and two guests are two players");
    }

    /// <summary>
    /// #5368: a seat added at the live table of a night joins the tracking session as a guest under the host's label, and
    /// the host usually labels it with the profile name of the person proposed. Until that person answers, the shared
    /// summary shows a neutral label; a plain guest with the same name keeps it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Issue", "5368")]
    public async Task SharedSummary_does_not_name_a_seat_waiting_for_the_answer_of_the_account_it_is_proposed_to(bool proposed)
    {
        const string label = "Marta Rossi";
        string shareToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            var anna = AddUser(db, AnnaAddress, "Anna");
            var marta = AddUser(db, MartaAddress, label);
            var gameId = AddGame(db, anna);
            var trackingId = AddGameInProgress(db, gameId, anna, ("Anna", anna, null), (label, null, proposed ? marta : null));
            shareToken = AddSharedNightInProgress(db, anna, gameId, trackingId);
            await db.SaveChangesAsync(Ct);
        }

        var response = await _client.GetAsync($"/api/v1/game-nights/shared/{shareToken}/summary", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var names = JsonDocument.Parse(body).RootElement.GetProperty("games").EnumerateArray().Single()
            .GetProperty("topPlayers").EnumerateArray().Select(p => p.GetProperty("playerName").GetString()).ToList();
        if (proposed)
        {
            body.Should().NotContain(label, "the account proposed has not agreed to sit");
            names.Should().BeEquivalentTo("Anna", "in attesa di conferma");
        }
        else
        {
            names.Should().BeEquivalentTo(new[] { "Anna", label }, "a guest keeps the name the host gave it");
        }
    }

    [Fact]
    public async Task ParticipantSummary_keeps_the_seat_names_as_the_players_of_the_night_know_them()
    {
        Guid organizerId;
        string sessionToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (organizerId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: Ct);
        }
        var night = await SeedNightAsync(organizerId);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get, $"/api/v1/game-nights/{night.Id}/summary", sessionToken);
        var response = await _client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        var first = json.RootElement.GetProperty("games").EnumerateArray()
            .Single(g => g.GetProperty("sessionId").GetGuid() == night.Sessions[0]);
        first.GetProperty("winnerName").GetString().Should().Be(
            "paolo.neri", "among the players of the night the seat keeps its name: #5323 filters the public route only");
        TopPlayers(first).Should().Contain(("paolo.neri", 1));
    }

    /// <summary>The top players of a game as (name, rank); every seeded seat has a rank.</summary>
    private static List<(string Name, int Rank)> TopPlayers(JsonElement game) =>
        game.GetProperty("topPlayers").EnumerateArray()
            .Select(p => (p.GetProperty("playerName").GetString()!, p.GetProperty("rank").GetInt32()))
            .ToList();

    private static void ShouldNotExposeTheAddress(string body, string address)
    {
        body.Should().NotContainEquivalentOf(address, "an anonymous route never shows a user's address");
        var localPart = address[..address.IndexOf('@', StringComparison.Ordinal)];
        body.Should().NotContainEquivalentOf(localPart, "nor the part of it before the @");
    }

    private sealed record SeededNight(Guid Id, string ShareToken, IReadOnlyList<Guid> Sessions, IReadOnlyList<Guid> Winners);

    /// <summary>
    /// A completed, shared night of three games. Game 1: «paolo.neri» (the local part, as an accepted invitation
    /// stores it) wins over «Luca (luca.bianchi@…)» and «Anna». Game 2: the address as a seat name wins over a guest
    /// whose typed name is an address, and «Anna». Game 3: «Anna» wins over «paolo.neri (2)», the second user whose
    /// address starts with paolo.neri.
    /// </summary>
    private async Task<SeededNight> SeedNightAsync(Guid? organizerId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var marta = AddUser(db, MartaAddress, MartaAddress);
        var luca = AddUser(db, LucaAddress, $"Luca ({LucaAddress})");
        var paolo = AddUser(db, PaoloAddress, "paolo.neri");
        var otherPaolo = AddUser(db, OtherPaoloAddress, "paolo.neri");
        var anna = AddUser(db, AnnaAddress, "Anna");

        var gameId = AddGame(db, anna);

        var (session1, winner1) = AddTrackingSession(db, gameId, anna, "GNS001",
            (paolo, "paolo.neri", 1), (luca, $"Luca ({LucaAddress})", 2), (anna, "Anna", 3));
        var (session2, winner2) = AddTrackingSession(db, gameId, anna, "GNS002",
            (marta, MartaAddress, 1), (null, GuestAddress, 2), (anna, "Anna", 3));
        var (session3, winner3) = AddTrackingSession(db, gameId, anna, "GNS003",
            (anna, "Anna", 1), (otherPaolo, "paolo.neri (2)", 2));

        var (eventId, shareToken) = AddSharedNight(
            db, organizerId ?? anna, gameId, (session1, winner1), (session2, winner2), (session3, winner3));

        await db.SaveChangesAsync(Ct);
        return new SeededNight(
            eventId, shareToken, new[] { session1, session2, session3 }, new[] { winner1, winner2, winner3 });
    }

    /// <summary>A completed, shared night of <paramref name="games"/>, in this order; returns its id and token.</summary>
    private static (Guid Id, string ShareToken) AddSharedNight(
        MeepleAiDbContext db, Guid organizerId, Guid gameId, params (Guid SessionId, Guid WinnerId)[] games)
    {
        var eventId = Guid.NewGuid();
        var shareToken = $"share{Guid.NewGuid():N}";
        var night = new GameNightEventEntity
        {
            Id = eventId,
            OrganizerId = organizerId,
            Title = "Serata condivisa",
            ScheduledAt = DateTimeOffset.UtcNow.AddDays(-1),
            GameIdsJson = JsonSerializer.Serialize(new List<Guid> { gameId }),
            Status = "Completed",
            ShareToken = shareToken,
            IsShared = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        var order = 0;
        foreach (var (sessionId, winnerId) in games)
        {
            order++;
            night.Sessions.Add(new GameNightSessionEntity
            {
                Id = Guid.NewGuid(),
                GameNightEventId = eventId,
                SessionId = sessionId,
                GameId = gameId,
                GameTitle = "Brass",
                PlayOrder = order,
                Status = "Completed",
                WinnerId = winnerId,
                StartedAt = DateTimeOffset.UtcNow.AddHours(-4 + order),
                CompletedAt = DateTimeOffset.UtcNow.AddHours(-3 + order),
            });
        }
        db.GameNightEvents.Add(night);
        return (eventId, shareToken);
    }

    /// <summary>
    /// #5368: a game of the night still being played. A tracking session with its participants, unranked, and the live game
    /// that hangs off it, with the same seats; a seat with <c>ProposedTo</c> waits for that account's answer, and is a guest
    /// in the tracking session until then. Returns the id of the tracking session.
    /// </summary>
    private static Guid AddGameInProgress(
        MeepleAiDbContext db, Guid gameId, Guid ownerId, params (string Name, Guid? UserId, Guid? ProposedTo)[] seats)
    {
        var session = new SessionEntity
        {
            Id = Guid.NewGuid(),
            UserId = ownerId,
            GameId = gameId,
            SessionCode = "GNL" + Guid.NewGuid().ToString("N")[..3].ToUpperInvariant(),
            SessionType = "Standard",
            Status = "Active",
            SessionDate = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = ownerId,
        };
        var live = new LiveGameSessionEntity
        {
            Id = Guid.NewGuid(),
            SessionCode = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
            GameId = gameId,
            GameName = "Brass",
            CreatedByUserId = ownerId,
            Status = 2, // InProgress
            CreatedAt = DateTime.UtcNow.AddHours(-1),
            StartedAt = DateTime.UtcNow.AddHours(-1),
            UpdatedAt = DateTime.UtcNow,
            ScoringConfigJson = """{"enabledDimensions":["points"],"dimensionUnits":{"points":"pts"}}""",
            TrackingSessionId = session.Id,
        };
        var colors = new[] { "Red", "Blue", "Green", "Yellow" };
        for (var i = 0; i < seats.Length; i++)
        {
            session.Participants.Add(new ParticipantEntity
            {
                Id = Guid.NewGuid(),
                SessionId = session.Id,
                UserId = seats[i].UserId,
                DisplayName = seats[i].Name,
                IsOwner = seats[i].UserId == ownerId,
                JoinOrder = i + 1,
                CreatedAt = DateTime.UtcNow,
            });
            live.Players.Add(new SessionPlayerEntity
            {
                Id = Guid.NewGuid(),
                LiveGameSessionId = live.Id,
                UserId = seats[i].UserId,
                ProposedUserId = seats[i].ProposedTo,
                ProposedAt = seats[i].ProposedTo is null ? null : DateTime.UtcNow,
                DisplayName = seats[i].Name,
                Color = colors[i],
                Role = i == 0 ? "Host" : "Player",
                JoinedAt = DateTime.UtcNow,
                IsActive = true,
            });
        }
        db.SessionTrackingSessions.Add(session);
        db.LiveGameSessions.Add(live);
        return session.Id;
    }

    /// <summary>A shared night with one game, <paramref name="trackingId"/>, still being played; returns its token.</summary>
    private static string AddSharedNightInProgress(MeepleAiDbContext db, Guid organizerId, Guid gameId, Guid trackingId)
    {
        var eventId = Guid.NewGuid();
        var shareToken = $"share{Guid.NewGuid():N}";
        var night = new GameNightEventEntity
        {
            Id = eventId,
            OrganizerId = organizerId,
            Title = "Serata in corso",
            ScheduledAt = DateTimeOffset.UtcNow.AddHours(-2),
            GameIdsJson = JsonSerializer.Serialize(new List<Guid> { gameId }),
            Status = "InProgress",
            ShareToken = shareToken,
            IsShared = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        night.Sessions.Add(new GameNightSessionEntity
        {
            Id = Guid.NewGuid(),
            GameNightEventId = eventId,
            SessionId = trackingId,
            GameId = gameId,
            GameTitle = "Brass",
            PlayOrder = 1,
            Status = "InProgress",
            StartedAt = DateTimeOffset.UtcNow.AddHours(-1),
        });
        db.GameNightEvents.Add(night);
        return shareToken;
    }

    private static Guid AddGame(MeepleAiDbContext db, Guid createdBy)
    {
        var gameId = Guid.NewGuid();
        db.SharedGames.Add(new SharedGameEntity
        {
            Id = gameId,
            Title = "Brass",
            YearPublished = 2018,
            MinPlayers = 2,
            MaxPlayers = 4,
            PlayingTimeMinutes = 120,
            MinAge = 14,
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            Description = string.Empty,
            CreatedBy = createdBy,
            CreatedAt = DateTime.UtcNow,
        });
        return gameId;
    }

    private static Guid AddUser(MeepleAiDbContext db, string email, string displayName)
    {
        var user = new UserEntity
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = displayName,
            Role = "user",
            CreatedAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        return user.Id;
    }

    /// <summary>A finalized tracking session with its seats; returns its id and the id of the seat ranked first.</summary>
    private static (Guid SessionId, Guid WinnerId) AddTrackingSession(
        MeepleAiDbContext db, Guid gameId, Guid ownerId, string code,
        params (Guid? UserId, string SeatName, int Rank)[] seats)
    {
        var session = new SessionEntity
        {
            Id = Guid.NewGuid(),
            UserId = ownerId,
            GameId = gameId,
            SessionCode = code,
            SessionType = "Standard",
            Status = "Finalized",
            SessionDate = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = ownerId,
            FinalizedAt = DateTime.UtcNow,
        };
        var winnerId = Guid.Empty;
        for (var i = 0; i < seats.Length; i++)
        {
            var participant = new ParticipantEntity
            {
                Id = Guid.NewGuid(),
                SessionId = session.Id,
                UserId = seats[i].UserId,
                DisplayName = seats[i].SeatName,
                IsOwner = seats[i].UserId == ownerId,
                JoinOrder = i + 1,
                FinalRank = seats[i].Rank,
                CreatedAt = DateTime.UtcNow,
            };
            if (seats[i].Rank == 1)
                winnerId = participant.Id;
            session.Participants.Add(participant);
        }
        db.SessionTrackingSessions.Add(session);
        return (session.Id, winnerId);
    }
}
