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
/// #5323: an anonymous SessionTracking route names a player. <c>GET /api/v1/game-sessions/invite/{token}</c> names the
/// owner's seat. A seat name is a snapshot written through <c>ForOthers</c> when the server seated the player: it keeps
/// the part of the address before the «@» that an accepted invitation stores as the name, and a typed seat name can be
/// the address itself. On this route it goes through <c>ForPublic</c>, judged against the address of the linked user.
/// </summary>
/// <remarks>
/// #5373: <c>GET /api/v1/game-sessions/{id}/share</c>, the other anonymous route that listed the seats of a session, is
/// gone; a test here keeps it so.
/// </remarks>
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

    /// <summary>
    /// #5373: <c>GET /api/v1/game-sessions/{id}/share</c> gave anyone who knew the id of a session its players, ranks,
    /// scores and place, without the owner's consent, and nothing in the frontend called it. It is gone: a session with
    /// seats and scores answers 404, and no player's name is in the body. A random id answered 404 already, so the
    /// session is a real one.
    /// </summary>
    [Fact]
    [Trait("Issue", "5373")]
    public async Task ASessionWithSeatsAndScores_IsNotReadAnonymously_ItsShareRouteIsGone()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var marta = AddUser(db, MartaAddress, "Marta");
        var anna = AddUser(db, AnnaAddress, "Anna");
        var gameId = await TestSessionHelper.SeedSharedGameAsync(db, "Brass");
        var sessionId = AddSession(db, gameId, anna, inviteToken: null, inviteExpiresAt: null,
            (anna, "Anna", 1, 45m),
            (marta, "Marta", 2, 30m),
            (null, "Ospite Gialli", 3, 20m));
        await db.SaveChangesAsync(Ct);

        var response = await _client.GetAsync($"/api/v1/game-sessions/{sessionId}/share", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, body);
        body.Should().NotContain("Anna").And.NotContain("Marta").And.NotContain("Ospite Gialli");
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
