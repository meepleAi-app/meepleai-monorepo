using System.Net;
using System.Text.Json;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SessionTracking;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.SessionTracking.Endpoints;

/// <summary>La fixture di <see cref="SessionPublicNamesEndpointsIntegrationTests"/>: host per classe, database fresco per test.</summary>
public sealed class SessionPublicNamesHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "session_public_names");

/// <summary>
/// #5323: two anonymous SessionTracking routes name players. <c>GET /api/v1/game-sessions/{id}/share</c> lists the
/// seats of a session, <c>GET /api/v1/game-sessions/invite/{token}</c> names the owner's seat. A seat name is a
/// snapshot written through <c>ForOthers</c> when the server seated the player: it keeps the part of the address before
/// the «@» that an accepted invitation stores as the name, and a typed seat name can be the address itself. On these
/// routes it goes through <c>ForPublic</c>, judged against the address of the linked user.
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Issue", "5323")]
public sealed class SessionPublicNamesEndpointsIntegrationTests
    : IClassFixture<SessionPublicNamesHostFixture>, IAsyncLifetime
{
    // The seat names and the addresses of the users they are linked to (one per user: users.Email is unique).
    private const string MartaAddress = "marta.rossi@example.test";      // her seat is the address
    private const string LucaAddress = "luca.bianchi@example.test";      // his seat holds the address
    private const string PaoloAddress = "paolo.neri@example.test";       // his seat is the part before the @
    private const string OtherPaoloAddress = "paolo.neri@altro.test";    // seated as «paolo.neri (2)»
    private const string GuestAddress = "ospite.gialli@example.test";    // a guest (no account) typed it as the name
    private const string OtherGuestAddress = "lia.rosa@example.test";    // a guest whose typed name holds it
    private const string AnnaAddress = "anna.verdi@example.test";        // her seat is «Anna», fit to show

    private readonly SessionPublicNamesHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public SessionPublicNamesEndpointsIntegrationTests(SessionPublicNamesHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
        // No session cookie: both routes are read by anyone.
        _client = _hostFixture.Client;
    }

    // Host, client e database appartengono alla fixture.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task ShareableSession_shows_no_address_nor_its_part_before_the_at_and_keeps_ranks_and_scores()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var marta = AddUser(db, MartaAddress, MartaAddress);
        var luca = AddUser(db, LucaAddress, $"Luca ({LucaAddress})");
        var paolo = AddUser(db, PaoloAddress, "paolo.neri");
        var otherPaolo = AddUser(db, OtherPaoloAddress, "paolo.neri");
        var anna = AddUser(db, AnnaAddress, "Anna");
        var gameId = await TestSessionHelper.SeedSharedGameAsync(db, "Brass");

        // Scores decide the order of the list; the seat named with the local part wins.
        var sessionId = AddSession(db, gameId, anna, inviteToken: null, inviteExpiresAt: null,
            (paolo, "paolo.neri", 1, 60m),
            (marta, MartaAddress, 2, 50m),
            (anna, "Anna", 3, 45m),
            (luca, $"Luca ({LucaAddress})", 4, 40m),
            (otherPaolo, "paolo.neri (2)", 5, 30m),
            (null, GuestAddress, 6, 20m),
            (null, $"Lia ({OtherGuestAddress})", 7, 10m));
        await db.SaveChangesAsync(Ct);

        var response = await _client.GetAsync($"/api/v1/game-sessions/{sessionId}/share", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        foreach (var address in new[]
                 { MartaAddress, LucaAddress, PaoloAddress, OtherPaoloAddress, GuestAddress, OtherGuestAddress, AnnaAddress })
        {
            ShouldNotExposeTheAddress(body, address);
        }

        using var json = JsonDocument.Parse(body);
        var participants = json.RootElement.GetProperty("participants").EnumerateArray()
            .Select(p => (
                Name: p.GetProperty("displayName").GetString()!,
                Rank: p.GetProperty("finalRank").GetInt32(),
                Score: p.GetProperty("totalScore").GetDecimal(),
                IsWinner: p.GetProperty("isWinner").GetBoolean()))
            .ToList();
        participants.Should().Equal(
            new[]
            {
                ("Giocatore", 1, 60m, true),
                ("Giocatore", 2, 50m, false),
                ("Anna", 3, 45m, false),
                ("Giocatore", 4, 40m, false),
                ("Giocatore", 5, 30m, false),
                ("Giocatore", 6, 20m, false),
                ("Giocatore", 7, 10m, false),
            },
            "nobody leaves the list and ranks, scores and the winner stay true: only an unfit name becomes neutral");
        json.RootElement.GetProperty("stats").GetProperty("totalParticipants").GetInt32().Should().Be(7);
    }

    /// <summary>
    /// #5338: a participant linked to an account carries the name whoever seated them wrote — a host adding a player
    /// at the live table, whom the tracking session follows. Judged against the account's address, that name made the
    /// page an oracle on the part before the «@». A linked participant shows the account's profile name instead.
    /// </summary>
    [Fact]
    [Trait("Issue", "5338")]
    public async Task ShareableSession_names_a_linked_participant_by_the_profile_whatever_the_seat_says()
    {
        (string Marta, string Paolo)[] seatNames =
        [
            ("marta.rossi", "paolo.neri"),                                               // the part before the @
            ("Il Capitano", "La Vedetta"),                                               // any name
            ("m (" + new string('7', 46) + ")", "p (" + new string('7', 46) + ")"),      // a probe for its start
        ];
        var sessions = new List<Guid>();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            var anna = AddUser(db, AnnaAddress, "Anna");
            var marta = AddUser(db, MartaAddress, "Marta");          // a name fit to show
            var paolo = AddUser(db, PaoloAddress, "paolo.neri");     // the part before the @
            var gameId = await TestSessionHelper.SeedSharedGameAsync(db, "Brass");
            foreach (var (martaSeat, paoloSeat) in seatNames)
            {
                sessions.Add(AddSession(db, gameId, anna, inviteToken: null, inviteExpiresAt: null,
                    (marta, martaSeat, 1, 30m),
                    (paolo, paoloSeat, 2, 20m)));
            }
            await db.SaveChangesAsync(Ct);
        }

        for (var i = 0; i < sessions.Count; i++)
        {
            var response = await _client.GetAsync($"/api/v1/game-sessions/{sessions[i]}/share", Ct);
            var body = await response.Content.ReadAsStringAsync(Ct);

            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            using var json = JsonDocument.Parse(body);
            json.RootElement.GetProperty("participants").EnumerateArray()
                .Select(p => p.GetProperty("displayName").GetString())
                .Should().Equal(
                    new[] { "Marta", "Giocatore" },
                    $"the seats say «{seatNames[i].Marta}» and «{seatNames[i].Paolo}», and a stranger reads the profiles");
            body.Should().NotContain(seatNames[i].Marta).And.NotContain(seatNames[i].Paolo);
        }
    }

    [Theory]
    [InlineData(MartaAddress, MartaAddress, "Organizzatore")]
    [InlineData(LucaAddress, $"Luca ({LucaAddress})", "Organizzatore")]
    [InlineData(PaoloAddress, "paolo.neri", "Organizzatore")]
    [InlineData(PaoloAddress, "Paolo.Neri", "Organizzatore")]
    [InlineData(PaoloAddress, "paolo.neri (2)", "Organizzatore")]
    [InlineData("marta+games@example.test", "martagames", "Organizzatore")]
    [InlineData(AnnaAddress, "Anna", "Anna")]
    public async Task InvitePreview_names_the_owner_without_the_address_nor_its_part_before_the_at(
        string ownerAddress, string ownerSeat, string expected)
    {
        var token = await SeedInvitedSessionAsync(ownerAddress, ownerSeat, inviteExpiresAt: null);

        var response = await _client.GetAsync($"/api/v1/game-sessions/invite/{token}", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        ShouldNotExposeTheAddress(body, ownerAddress);
        if (!string.Equals(expected, ownerSeat, StringComparison.Ordinal))
            body.Should().NotContainEquivalentOf(ownerSeat, "an unfit seat name is not shown in any form");

        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("ownerDisplayName").GetString().Should().Be(expected);
        json.RootElement.GetProperty("canJoin").GetBoolean().Should().BeTrue();
    }

    /// <summary>
    /// #5338: the owner's role passes to any seat (<c>Session.AssignParticipantRole</c>), and a seat is linked to any
    /// account by whoever writes it. Judged against that account's address, the owner's seat name made the preview an
    /// oracle on the part before the «@». The owner's seat is named by the account's profile instead.
    /// </summary>
    [Fact]
    [Trait("Issue", "5338")]
    public async Task InvitePreview_names_an_owner_seat_linked_to_another_account_by_its_profile_whatever_the_seat_says()
    {
        (string SeatName, bool OfMarta)[] owners =
        [
            ("marta.rossi", true), ("Il Capitano", true), ("m (" + new string('7', 46) + ")", true),
            ("paolo.neri", false), ("Il Capitano", false),
        ];
        var tokens = new List<(string Token, string SeatName, string Expected)>();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            var anna = AddUser(db, AnnaAddress, "Anna");                 // created the session
            var marta = AddUser(db, MartaAddress, "Marta");              // a name fit to show
            var paolo = AddUser(db, PaoloAddress, "paolo.neri");         // the part before the @
            var gameId = await TestSessionHelper.SeedSharedGameAsync(db, "Azul");
            foreach (var (seatName, ofMarta) in owners)
            {
                var token = Guid.NewGuid().ToString("N");
                var host = ofMarta ? marta : paolo;
                var sessionId = AddSession(db, gameId, anna, token, inviteExpiresAt: null,
                    (anna, "Anna", null, null),
                    (host, seatName, null, null));
                // The owner's role passed from Anna's seat to the other one.
                foreach (var seat in db.SessionTrackingSessions.Local.Single(s => s.Id == sessionId).Participants)
                {
                    seat.IsOwner = seat.UserId == host;
                }
                tokens.Add((token, seatName, ofMarta ? "Marta" : "Organizzatore"));
            }
            await db.SaveChangesAsync(Ct);
        }

        foreach (var (token, seatName, expected) in tokens)
        {
            var response = await _client.GetAsync($"/api/v1/game-sessions/invite/{token}", Ct);
            var body = await response.Content.ReadAsStringAsync(Ct);

            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            using var json = JsonDocument.Parse(body);
            json.RootElement.GetProperty("ownerDisplayName").GetString().Should().Be(
                expected, $"the owner's seat says «{seatName}», and a stranger reads the profile of its account");
            body.Should().NotContain(seatName);
        }
    }

    [Fact]
    public async Task InvitePreview_of_an_expired_link_still_hides_the_owner_address()
    {
        var token = await SeedInvitedSessionAsync(PaoloAddress, "paolo.neri", DateTime.UtcNow.AddHours(-1));

        var response = await _client.GetAsync($"/api/v1/game-sessions/invite/{token}", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        ShouldNotExposeTheAddress(body, PaoloAddress);
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("ownerDisplayName").GetString().Should().Be("Organizzatore");
        json.RootElement.GetProperty("canJoin").GetBoolean().Should().BeFalse("the link is expired");
    }

    private static void ShouldNotExposeTheAddress(string body, string address)
    {
        body.Should().NotContainEquivalentOf(address, "an anonymous route never shows a user's address");
        var localPart = address[..address.IndexOf('@', StringComparison.Ordinal)];
        body.Should().NotContainEquivalentOf(localPart, "nor the part of it before the @");
    }

    /// <summary>An active session whose owner seat is <paramref name="ownerSeat"/>, with an invite token; returns the token.</summary>
    private async Task<string> SeedInvitedSessionAsync(string ownerAddress, string ownerSeat, DateTime? inviteExpiresAt)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var owner = AddUser(db, ownerAddress, ownerSeat);
        var guest = AddUser(db, "giulia.blu@example.test", "Giulia");
        var gameId = await TestSessionHelper.SeedSharedGameAsync(db, "Azul");

        var token = Guid.NewGuid().ToString("N");
        AddSession(db, gameId, owner, token, inviteExpiresAt,
            (owner, ownerSeat, null, null),
            (guest, "Giulia", null, null));
        await db.SaveChangesAsync(Ct);
        return token;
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

    /// <summary>
    /// An active tracking session owned by <paramref name="ownerId"/> with its seats in order; a seat with a score
    /// gets one score entry of that value. The owner's seat is the one linked to <paramref name="ownerId"/>.
    /// </summary>
    private static Guid AddSession(
        MeepleAiDbContext db, Guid gameId, Guid ownerId, string? inviteToken, DateTime? inviteExpiresAt,
        params (Guid? UserId, string SeatName, int? Rank, decimal? Score)[] seats)
    {
        var session = new SessionEntity
        {
            Id = Guid.NewGuid(),
            UserId = ownerId,
            GameId = gameId,
            SessionCode = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
            SessionType = "Generic",
            Status = "Active",
            SessionDate = DateTime.UtcNow.AddMinutes(-30),
            CreatedAt = DateTime.UtcNow,
            CreatedBy = ownerId,
            InviteToken = inviteToken,
            InviteExpiresAt = inviteExpiresAt,
        };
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
            session.Participants.Add(participant);
            if (seats[i].Score is { } score)
            {
                db.SessionTrackingScoreEntries.Add(new ScoreEntryEntity
                {
                    Id = Guid.NewGuid(),
                    SessionId = session.Id,
                    ParticipantId = participant.Id,
                    RoundNumber = 1,
                    ScoreValue = score,
                    Timestamp = DateTime.UtcNow,
                    CreatedBy = ownerId,
                });
            }
        }
        db.SessionTrackingSessions.Add(session);
        return session.Id;
    }
}
