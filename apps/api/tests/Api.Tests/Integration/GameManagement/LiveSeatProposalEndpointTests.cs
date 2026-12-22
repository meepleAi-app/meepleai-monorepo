using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.DomainEventOutbox;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// L'host di <see cref="LiveSeatProposalEndpointTests"/>: gli eventi di dominio partono dentro la richiesta
/// (<see cref="DomainEventDispatchMode.Hybrid"/>), così il <c>PlayRecord</c> della chiusura e la notifica della proposta si
/// scrivono subito. In <c>OutboxOnly</c> resterebbero nell'outbox, e «nessun PlayRecord col suo account» passerebbe per
/// niente. Host e database per classe: ogni test semina i propri utenti e la propria partita, con id nuovi, e legge solo
/// righe di quegli id.
/// </summary>
public sealed class LiveSeatProposalHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "live_seat_proposal")
{
    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IOptions<DomainEventOutboxOptions>>();
            services.AddSingleton<IOptions<DomainEventOutboxOptions>>(
                Options.Create(new DomainEventOutboxOptions { Mode = DomainEventDispatchMode.Hybrid }));
        }));
}

/// <summary>
/// #5368: sulle due rotte live che fanno sedere qualcuno — <c>POST /live-sessions/{id}/players</c> e <c>initialPlayers</c>
/// di <c>POST /live-sessions</c> — un account che non è il chiamante riceve una proposta, non il posto. Finché non accetta,
/// il posto è un ospite col nome scelto da chi propone, e l'account non ottiene niente: né l'accesso alla partita, né un
/// partecipante del tracciamento, né il nome del suo profilo sulla pagina pubblica, né un <c>PlayRecord</c> col suo id alla
/// chiusura. Accettando il posto è suo, col nome del profilo; rifiutando resta un ospite, e la stessa persona non si
/// ripropone nella stessa partita. Un nome già preso al tavolo diventa «Luca (2)» su entrambe le rotte.
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Concern", "Security")]
[Trait("Issue", "5368")]
public sealed class LiveSeatProposalEndpointTests : IClassFixture<LiveSeatProposalHostFixture>
{
    /// <summary>The «Aggiungi giocatore» dialog's route.</summary>
    public const string AddPlayerRoute = "players";

    /// <summary>The «Chi gioca?» sheet's route.</summary>
    public const string InitialPlayersRoute = "initialPlayers";

    private const string GuestLabel = "Ospite M";
    private const string ProfileName = "Marta Rossi";

    /// <summary>What the public lobby shows for a seat waiting for its account (<c>PlayerDisplayNames.AwaitingConfirmation</c>).</summary>
    private const string AwaitingLabel = "in attesa di conferma";

    private readonly WebApplicationFactory<Program> _factory;

    public LiveSeatProposalEndpointTests(LiveSeatProposalHostFixture host)
    {
        _factory = host.Factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ── proposal of a stranger ───────────────────────────────────────────────────────

    [Theory(DisplayName = "#5368: a stranger proposed a seat gets no access, no tracking seat, no name in the lobby, no PlayRecord")]
    [InlineData(AddPlayerRoute)]
    [InlineData(InitialPlayersRoute)]
    public async Task AProposedStranger_GetsNothing_UntilTheyAccept(string route)
    {
        var w = await WorldAsync();
        var sessionId = await SeatTheStrangerAsync(w, route);

        // No access: the proposed account reads the game as anyone else who is not at the table.
        var asStranger = await SendAsync(w.StrangerToken, HttpMethod.Get, $"/api/v1/live-sessions/{sessionId}");
        var asNobody = await SendAsync(w.NobodyToken, HttpMethod.Get, $"/api/v1/live-sessions/{sessionId}");
        asStranger.IsSuccessStatusCode.Should().BeFalse(await asStranger.Content.ReadAsStringAsync(Ct));
        asStranger.StatusCode.Should().Be(asNobody.StatusCode, "a proposal grants nothing");

        // The table sees a guest waiting for an answer, not an account.
        var seat = await SeatOfAsync(w.HostToken, sessionId, GuestLabel);
        seat.GetProperty("userId").ValueKind.Should().Be(JsonValueKind.Null);
        seat.GetProperty("awaitingConfirmation").GetBoolean().Should().BeTrue();

        // No participant of the tracking session with the account.
        (await ReadAsync(db => db.SessionTrackingParticipants.AnyAsync(p => p.UserId == w.StrangerId, Ct)))
            .Should().BeFalse("the proposed account is not in the record of the game");

        // No profile name on the public lobby, nor the host's label: a neutral one until the account answers.
        var lobby = await LobbyAsync(sessionId);
        lobby.Should().Contain(AwaitingLabel).And.NotContain(GuestLabel).And.NotContain(ProfileName);

        // Told in the app, and only there.
        (await ReadAsync(db => db.Notifications.CountAsync(
                n => n.UserId == w.StrangerId && n.Type == "live_session_seat_proposed", Ct)))
            .Should().Be(1, "the proposed account is asked in its notifications");
        (await ReadAsync(db => db.NotificationQueueItems.AnyAsync(
                q => q.RecipientUserId == w.StrangerId && q.NotificationType == "live_session_seat_proposed", Ct)))
            .Should().BeFalse("no email nor Slack: the game name is free text of whoever proposes");

        // The close leaves the seat a guest: no PlayRecord row with the account.
        await StartAndCompleteAsync(w.HostToken, sessionId);
        (await LobbyAsync(sessionId)).Should().Contain(GuestLabel, "closed, the seat is a guest the host named")
            .And.NotContain(AwaitingLabel).And.NotContain(ProfileName);
        var recorded = await ReadAsync(db => db.RecordPlayers
            .Where(p => p.PlayRecord.SourceEventId == sessionId)
            .Select(p => new { p.UserId, p.DisplayName })
            .ToListAsync(Ct));
        recorded.Should().ContainSingle(p => p.DisplayName == GuestLabel).Which.UserId.Should().BeNull();
        recorded.Should().NotContain(p => p.UserId == w.StrangerId);

        // Nor is the account among the host's recent companions.
        var companions = await SendAsync(w.HostToken, HttpMethod.Get, "/api/v1/live-sessions/recent-companions");
        var companionsBody = await companions.Content.ReadAsStringAsync(Ct);
        companions.StatusCode.Should().Be(HttpStatusCode.OK, companionsBody);
        companionsBody.Should().NotContain(w.StrangerId.ToString()).And.NotContain(ProfileName);

        // Closed before an answer: too late to accept.
        var late = await SendAsync(w.StrangerToken, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/seat-proposal/accept");
        late.StatusCode.Should().Be(HttpStatusCode.Conflict, await late.Content.ReadAsStringAsync(Ct));
    }

    // ── the public lobby ─────────────────────────────────────────────────────────────

    /// <summary>
    /// The host usually labels the seat with the profile name of the person proposed: the «Chi gioca?» sheet and the
    /// dialog do. Shown to whoever holds the code, that label named an account that never agreed to sit.
    /// </summary>
    [Theory(DisplayName = "#5368: a seat labelled with the profile name of the person proposed is not named on the public lobby until they accept")]
    [InlineData(AddPlayerRoute)]
    [InlineData(InitialPlayersRoute)]
    public async Task APendingSeat_LabelledWithTheProfileName_IsNotNamedOnThePublicLobby_UntilAccepted(string route)
    {
        var w = await WorldAsync();
        var sessionId = await SeatTheStrangerAsync(w, route, label: ProfileName);

        // The table keeps the host's label.
        (await SeatOfAsync(w.HostToken, sessionId, ProfileName)).GetProperty("awaitingConfirmation").GetBoolean()
            .Should().BeTrue();

        (await LobbyAsync(sessionId)).Should().NotContain(ProfileName).And.Contain(AwaitingLabel);

        var accepted = await SendAsync(w.StrangerToken, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/seat-proposal/accept");
        accepted.StatusCode.Should().Be(HttpStatusCode.NoContent, await accepted.Content.ReadAsStringAsync(Ct));

        (await LobbyAsync(sessionId)).Should().Contain(ProfileName, "accepted, the seat is the account's")
            .And.NotContain(AwaitingLabel);
    }

    // ── acceptance ───────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "#5368: an accepted proposal links the seat, with the profile name, everywhere")]
    [InlineData(AddPlayerRoute)]
    [InlineData(InitialPlayersRoute)]
    public async Task AnAcceptedProposal_LinksTheSeat_WithTheProfileName(string route)
    {
        var w = await WorldAsync();
        var sessionId = await SeatTheStrangerAsync(w, route);

        var accepted = await SendAsync(w.StrangerToken, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/seat-proposal/accept");
        accepted.StatusCode.Should().Be(HttpStatusCode.NoContent, await accepted.Content.ReadAsStringAsync(Ct));

        var asStranger = await SendAsync(w.StrangerToken, HttpMethod.Get, $"/api/v1/live-sessions/{sessionId}");
        asStranger.StatusCode.Should().Be(HttpStatusCode.OK, "the seat is theirs now");
        var seat = await SeatOfAsync(w.HostToken, sessionId, ProfileName);
        seat.GetProperty("userId").GetGuid().Should().Be(w.StrangerId);
        seat.GetProperty("awaitingConfirmation").GetBoolean().Should().BeFalse();

        if (route == AddPlayerRoute)
        {
            // The guest participant the seat had joined is now the account's, under the seat's new name.
            (await ReadAsync(db => db.SessionTrackingParticipants
                    .Where(p => p.UserId == w.StrangerId).Select(p => p.DisplayName).ToListAsync(Ct)))
                .Should().Equal(ProfileName);
        }

        (await LobbyAsync(sessionId)).Should().Contain(ProfileName).And.NotContain(GuestLabel);

        await StartAndCompleteAsync(w.HostToken, sessionId);
        (await ReadAsync(db => db.RecordPlayers
                .Where(p => p.PlayRecord.SourceEventId == sessionId && p.UserId == w.StrangerId)
                .Select(p => p.DisplayName).ToListAsync(Ct)))
            .Should().Equal(ProfileName);
    }

    [Fact(DisplayName = "#5368: an accepted seat whose profile name is taken at the table becomes «Name (2)», not a 400")]
    public async Task AnAcceptedSeat_WithANameTakenAtTheTable_GetsASuffix()
    {
        var w = await WorldAsync(hostName: ProfileName);
        var sessionId = await SeatTheStrangerAsync(w, AddPlayerRoute);

        var accepted = await SendAsync(w.StrangerToken, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/seat-proposal/accept");

        accepted.StatusCode.Should().Be(HttpStatusCode.NoContent, await accepted.Content.ReadAsStringAsync(Ct));
        (await SeatOfAsync(w.HostToken, sessionId, $"{ProfileName} (2)")).GetProperty("userId").GetGuid().Should().Be(w.StrangerId);
    }

    // ── names taken at the table ─────────────────────────────────────────────────────

    [Theory(DisplayName = "#5368: a name already taken at the table becomes «Name (2)» on both routes, not a 400")]
    [InlineData(AddPlayerRoute)]
    [InlineData(InitialPlayersRoute)]
    public async Task ANameTakenAtTheTable_GetsASuffix(string route)
    {
        var w = await WorldAsync();
        Guid sessionId;
        if (route == InitialPlayersRoute)
        {
            sessionId = await CreateGameAsync(w.HostToken, w.GameId, new object[]
            {
                new { displayName = w.HostName, userId = w.HostId },
                new { displayName = "Luca" },
                new { displayName = "Luca" },
            });
        }
        else
        {
            sessionId = await CreateGameAsync(w.HostToken, w.GameId, initialPlayers: null);
            foreach (var (name, userId, color) in new (string, Guid?, string)[]
                     { (w.HostName, w.HostId, "Red"), ("Luca", null, "Blue"), ("Luca", null, "Green") })
            {
                var added = await SendAsync(w.HostToken, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/players",
                    new { displayName = name, color, userId });
                added.StatusCode.Should().Be(HttpStatusCode.Created, await added.Content.ReadAsStringAsync(Ct));
            }
        }

        var names = await SeatNamesAsync(w.HostToken, sessionId);
        names.Where(n => n.StartsWith("Luca", StringComparison.Ordinal)).Should().BeEquivalentTo("Luca", "Luca (2)");

        if (route == AddPlayerRoute)
        {
            // The tracking participant takes the name the seat ended up with: the close finds a guest again by name.
            var trackingId = await ReadAsync(db => db.LiveGameSessions
                .Where(s => s.Id == sessionId).Select(s => s.TrackingSessionId).SingleAsync(Ct));
            trackingId.Should().NotBeNull();
            (await ReadAsync(db => db.SessionTrackingParticipants
                    .Where(p => p.SessionId == trackingId && p.DisplayName.StartsWith("Luca"))
                    .Select(p => p.DisplayName).ToListAsync(Ct)))
                .Should().BeEquivalentTo("Luca", "Luca (2)");
        }
    }

    // ── decline ──────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "#5368: a declined proposal leaves a guest, and the same account is not proposed again in that game")]
    [InlineData(AddPlayerRoute)]
    [InlineData(InitialPlayersRoute)]
    public async Task ADeclinedProposal_LeavesAGuest(string route)
    {
        var w = await WorldAsync();
        var sessionId = await SeatTheStrangerAsync(w, route);

        var declined = await SendAsync(w.StrangerToken, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/seat-proposal/decline");
        declined.StatusCode.Should().Be(HttpStatusCode.NoContent, await declined.Content.ReadAsStringAsync(Ct));

        var seat = await SeatOfAsync(w.HostToken, sessionId, GuestLabel);
        seat.GetProperty("userId").ValueKind.Should().Be(JsonValueKind.Null);
        seat.GetProperty("awaitingConfirmation").GetBoolean().Should().BeFalse("nobody is asked any more");
        (await SendAsync(w.StrangerToken, HttpMethod.Get, $"/api/v1/live-sessions/{sessionId}"))
            .IsSuccessStatusCode.Should().BeFalse();

        var late = await SendAsync(w.StrangerToken, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/seat-proposal/accept");
        late.StatusCode.Should().Be(HttpStatusCode.NotFound, "a declined proposal is gone");

        // A guest again, named by the host's text.
        (await LobbyAsync(sessionId)).Should().Contain(GuestLabel).And.NotContain(AwaitingLabel);

        // Every proposal is a notification: once declined, the same person is not asked again in this game.
        var again = await SendAsync(w.HostToken, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/players",
            new { displayName = "Marta di nuovo", color = "Green", userId = w.StrangerId });
        again.StatusCode.Should().Be(HttpStatusCode.Conflict, await again.Content.ReadAsStringAsync(Ct));
        (await again.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error").GetString()
            .Should().Be("seat_proposal_declined");
        (await ReadAsync(db => db.Notifications.CountAsync(
                n => n.UserId == w.StrangerId && n.Type == "live_session_seat_proposed", Ct)))
            .Should().Be(1, "the refused proposal asks nobody");
        (await SeatNamesAsync(w.HostToken, sessionId)).Should().NotContain("Marta di nuovo");
    }

    // ── who answers ──────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5368: only the proposed account answers; anyone else gets a 404 and no seat, anonymous a 401")]
    public async Task OnlyTheProposedAccount_Answers()
    {
        var w = await WorldAsync();
        var sessionId = await SeatTheStrangerAsync(w, AddPlayerRoute);

        foreach (var token in new[] { w.NobodyToken, w.HostToken })
        {
            foreach (var answer in new[] { "accept", "decline" })
            {
                var response = await SendAsync(token, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/seat-proposal/{answer}");
                response.StatusCode.Should().Be(HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync(Ct));
            }
        }

        var anonymous = await _factory.CreateClient().PostAsync($"/api/v1/live-sessions/{sessionId}/seat-proposal/accept", null, Ct);
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var seat = await SeatOfAsync(w.HostToken, sessionId, GuestLabel);
        seat.GetProperty("userId").ValueKind.Should().Be(JsonValueKind.Null);
        seat.GetProperty("awaitingConfirmation").GetBoolean().Should().BeTrue("the proposal still waits for its account");
    }

    // ── an id of nobody ──────────────────────────────────────────────────────────────

    [Theory(DisplayName = "#5368: a userId with no account is 422 player_not_found on both routes, never 500, and seats nobody")]
    [InlineData(AddPlayerRoute)]
    [InlineData(InitialPlayersRoute)]
    public async Task AUserIdOfNobody_Is422PlayerNotFound(string route)
    {
        var w = await WorldAsync();
        var nobody = Guid.NewGuid();

        Guid? sessionId = null;
        HttpResponseMessage response;
        if (route == AddPlayerRoute)
        {
            sessionId = await CreateGameAsync(w.HostToken, w.GameId, initialPlayers: null);
            response = await SendAsync(w.HostToken, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/players",
                new { displayName = GuestLabel, color = "Blue", userId = nobody });
        }
        else
        {
            response = await SendAsync(w.HostToken, HttpMethod.Post, "/api/v1/live-sessions", new
            {
                gameName = "Catan",
                gameId = w.GameId,
                initialPlayers = new object[] { new { displayName = w.HostName, userId = w.HostId }, new { displayName = GuestLabel, userId = nobody } },
            });
        }

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error").GetString().Should().Be("player_not_found");
        (await ReadAsync(db => db.SessionPlayers.AnyAsync(p => p.DisplayName == GuestLabel
                && db.LiveGameSessions.Any(s => s.Id == p.LiveGameSessionId && s.CreatedByUserId == w.HostId), Ct)))
            .Should().BeFalse("nothing is seated");
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────

    /// <summary>The users and game of one test; <paramref name="HostName"/> is the host's profile name and their seat's.</summary>
    private sealed record World(
        Guid HostId, string HostName, string HostToken, Guid StrangerId, string StrangerToken, string NobodyToken, Guid GameId);

    private async Task<World> WorldAsync(string hostName = "Anna")
    {
        // users.Email is unique and this class shares one database: a domain of its own for each test.
        var domain = $"{Guid.NewGuid():N}"[..8] + ".example.test";
        return await WithDbAsync(async db =>
        {
            var hostId = await SeedUserAsync(db, $"anna.verdi@{domain}", hostName);
            // #5447: a seat is proposed only to an account the host can find by name. The stranger never played with
            // the host, so they chose to be found: these tests are about the proposal, the reach is UserSearchFindability's.
            var strangerId = await SeedUserAsync(db, $"marta.rossi@{domain}", ProfileName, findableByName: true);
            var nobodyId = await SeedUserAsync(db, $"terzo@{domain}", "Terzo");
            var (_, hostToken) = await TestSessionHelper.CreateUserSessionAsync(db, hostId, Ct);
            var (_, strangerToken) = await TestSessionHelper.CreateUserSessionAsync(db, strangerId, Ct);
            var (_, nobodyToken) = await TestSessionHelper.CreateUserSessionAsync(db, nobodyId, Ct);
            var gameId = await TestSessionHelper.SeedSharedGameAsync(db, $"Catan {domain}");
            return new World(hostId, hostName, hostToken, strangerId, strangerToken, nobodyToken, gameId);
        });
    }

    /// <summary>
    /// The host seats themselves, under their profile name, and proposes a seat to the stranger, named
    /// <paramref name="label"/> (<see cref="GuestLabel"/> unless told otherwise).
    /// </summary>
    private async Task<Guid> SeatTheStrangerAsync(World w, string route, string label = GuestLabel)
    {
        if (route == InitialPlayersRoute)
        {
            return await CreateGameAsync(w.HostToken, w.GameId, new object[]
            {
                new { displayName = w.HostName, userId = w.HostId },
                new { displayName = label, userId = w.StrangerId },
            });
        }

        var sessionId = await CreateGameAsync(w.HostToken, w.GameId, initialPlayers: null);
        foreach (var (name, userId, color) in new[] { (w.HostName, w.HostId, "Red"), (label, w.StrangerId, "Blue") })
        {
            var added = await SendAsync(w.HostToken, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/players",
                new { displayName = name, color, userId });
            added.StatusCode.Should().Be(HttpStatusCode.Created, await added.Content.ReadAsStringAsync(Ct));
        }

        return sessionId;
    }

    private async Task<Guid> CreateGameAsync(string token, Guid gameId, object[]? initialPlayers)
    {
        var created = await SendAsync(token, HttpMethod.Post, "/api/v1/live-sessions",
            initialPlayers is null
                ? new { gameName = "Catan", gameId }
                : (object)new { gameName = "Catan", gameId, initialPlayers });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        return await created.Content.ReadFromJsonAsync<Guid>(Ct);
    }

    private async Task StartAndCompleteAsync(string token, Guid sessionId)
    {
        var started = await SendAsync(token, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/start");
        started.IsSuccessStatusCode.Should().BeTrue(await started.Content.ReadAsStringAsync(Ct));
        var completed = await SendAsync(token, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/complete");
        completed.IsSuccessStatusCode.Should().BeTrue(await completed.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>The seat named <paramref name="displayName"/>, as the host reads the game.</summary>
    private async Task<JsonElement> SeatOfAsync(string token, Guid sessionId, string displayName)
    {
        var response = await SendAsync(token, HttpMethod.Get, $"/api/v1/live-sessions/{sessionId}");
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var players = JsonDocument.Parse(body).RootElement.GetProperty("players").EnumerateArray().ToList();
        players.Should().ContainSingle(p => p.GetProperty("displayName").GetString() == displayName, body);
        return players.Single(p => p.GetProperty("displayName").GetString() == displayName);
    }

    /// <summary>The names of the active seats, as the host reads the game.</summary>
    private async Task<List<string>> SeatNamesAsync(string token, Guid sessionId)
    {
        var response = await SendAsync(token, HttpMethod.Get, $"/api/v1/live-sessions/{sessionId}");
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("players").EnumerateArray()
            .Where(p => p.GetProperty("isActive").GetBoolean())
            .Select(p => p.GetProperty("displayName").GetString()!)
            .ToList();
    }

    /// <summary>The anonymous lobby of a live session, read by its code.</summary>
    private async Task<string> LobbyAsync(Guid sessionId)
    {
        var code = await ReadAsync(db => db.LiveGameSessions.Where(s => s.Id == sessionId).Select(s => s.SessionCode).SingleAsync(Ct));
        var response = await _factory.CreateClient().GetAsync($"/api/v1/live-sessions/code/{code}/public", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return body;
    }

    private async Task<HttpResponseMessage> SendAsync(string token, HttpMethod method, string uri, object? body = null)
    {
        var request = body is null
            ? TestSessionHelper.CreateAuthenticatedRequest(method, uri, token)
            : TestSessionHelper.CreateAuthenticatedRequest(method, uri, token, body);
        return await _factory.CreateClient().SendAsync(request, Ct);
    }

    private async Task<T> ReadAsync<T>(Func<MeepleAiDbContext, Task<T>> read)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>());
    }

    private Task<T> WithDbAsync<T>(Func<MeepleAiDbContext, Task<T>> work) => ReadAsync(work);

    private static async Task<Guid> SeedUserAsync(
        MeepleAiDbContext db, string email, string displayName, bool findableByName = false)
    {
        var userId = Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = userId,
            Email = email,
            DisplayName = displayName,
            PasswordHash = "not-a-real-hash",
            Role = "user",
            Tier = "free",
            Status = "Active",
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow,
            FindableByName = findableByName,
        });
        await db.SaveChangesAsync();
        return userId;
    }
}
