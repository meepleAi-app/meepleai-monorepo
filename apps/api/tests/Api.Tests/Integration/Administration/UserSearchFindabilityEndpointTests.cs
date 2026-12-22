using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.GameManagement;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.Administration;

/// <summary>
/// The host of <see cref="UserSearchFindabilityEndpointTests"/>: host and database per class. Every test seeds its own
/// users, whose names carry a token of that test only, and searches for that token: the rows of the other tests never
/// match.
/// </summary>
public sealed class UserSearchFindabilityHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "user_findability");

/// <summary>
/// #5447: <c>GET /users/search</c> finds only who already played with the caller, or who chose to be found by name; the
/// proposals of #5368 follow the same rule (<c>CanProposeSeatsQuery</c>).
/// <para>
/// «Played with» is a table both sides agreed to: a night where both are seated (organizer, RSVP <c>Accepted</c>, email
/// guest <c>Accepted</c> on their own address), or a live game where both consented (the creator, or a seat linked with
/// the account's consent: an accepted proposal, or the account linking itself). A relation one side writes alone does not
/// count: an RSVP <c>Pending</c>/<c>Declined</c>/<c>Maybe</c>, a seat proposed and not accepted, a seat linked without
/// consent (every seat linked to somebody else before #5368), a member of an AgentMemory group.
/// </para>
/// <para>
/// Every «not found» test also searches a control user, found by the setting, with the same token: a search that failed
/// (the handler answers an error with an empty list) would otherwise pass every «not found» for nothing. It is not a
/// theoretical case: the search reads the view <c>vw_user_profiles</c>, which <c>Program.cs</c> creates at startup, before
/// this host has migrated its database, so here it never exists unless the test creates it — and without it every search
/// answered an empty list, every «found» was red and every «not found» green, for nothing.
/// </para>
/// </summary>
[Collection("Integration-GroupB")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "Administration")]
[Trait("Concern", "Security")]
[Trait("Issue", "5447")]
public sealed class UserSearchFindabilityEndpointTests : IClassFixture<UserSearchFindabilityHostFixture>, IAsyncLifetime
{
    private const string AcceptedRsvp = "Accepted";
    private const string AgentMemoryFlag = "Features:AgentMemory.Enabled";

    private readonly WebApplicationFactory<Program> _factory;

    public UserSearchFindabilityEndpointTests(UserSearchFindabilityHostFixture host)
    {
        _factory = host.Factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// The view the search reads (see the class summary), and the flag the AgentMemory groups need: both idempotent, so
    /// they run before every test of the class on its one database.
    /// </summary>
    public async ValueTask InitializeAsync()
    {
        await WithDbAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("CREATE OR REPLACE VIEW vw_user_profiles AS SELECT * FROM users;", Ct);

            if (!await db.SystemConfigurations.AnyAsync(c => c.Key == AgentMemoryFlag, Ct))
            {
                db.SystemConfigurations.Add(new SystemConfigurationEntity
                {
                    Id = Guid.NewGuid(),
                    Key = AgentMemoryFlag,
                    Value = "true",
                    ValueType = "Boolean",
                    Description = "Seed di prova (#5447): i gruppi AgentMemory",
                    Category = "FeatureFlags",
                    IsActive = true,
                    RequiresRestart = false,
                    Environment = "All",
                    Version = 1,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow,
                });
                await db.SaveChangesAsync(Ct);
            }
        });
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ── nights ───────────────────────────────────────────────────────────────────────

    /// <summary>The ways two accounts are both seated at a night.</summary>
    public static TheoryData<string> SeatedTogether => new()
    {
        "caller organizes, target RSVP Accepted",
        "target organizes, caller RSVP Accepted",
        "both RSVP Accepted at a third person's night",
        "caller organizes, target email guest Accepted",
        "target organizes, caller email guest Accepted",
    };

    [Theory(DisplayName = "#5447: two accounts seated at the same night find each other")]
    [MemberData(nameof(SeatedTogether))]
    public async Task SeatedAtTheSameNight_IsFound(string relation)
    {
        var w = await WorldAsync();

        switch (relation)
        {
            case "caller organizes, target RSVP Accepted":
                await SeedNightAsync(w.Caller.Id, rsvps: [(w.Target.Id, AcceptedRsvp)]);
                break;
            case "target organizes, caller RSVP Accepted":
                await SeedNightAsync(w.Target.Id, rsvps: [(w.Caller.Id, AcceptedRsvp)]);
                break;
            case "both RSVP Accepted at a third person's night":
                await SeedNightAsync(w.Third.Id, rsvps: [(w.Caller.Id, AcceptedRsvp), (w.Target.Id, AcceptedRsvp)]);
                break;
            case "caller organizes, target email guest Accepted":
                await SeedNightAsync(w.Caller.Id, invitations: [(w.Target.Email, "Accepted", w.Target.Id)]);
                break;
            case "target organizes, caller email guest Accepted":
                await SeedNightAsync(w.Target.Id, invitations: [(w.Caller.Email, "Accepted", w.Caller.Id)]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(relation), relation, null);
        }

        (await SearchAsync(w.Caller, w.Token)).Should().Contain(w.Target.Id, relation);
        (await SearchAsync(w.Target, w.Token)).Should().Contain(w.Caller.Id, "the relation goes both ways");
    }

    /// <summary>The nights where one of the two is not seated: a relation written by one side.</summary>
    public static TheoryData<string> NotSeatedTogether => new()
    {
        "target RSVP Pending",
        "target RSVP Declined",
        "target RSVP Maybe",
        "caller RSVP Pending at the target's night",
        "target email guest Pending",
        "target email guest Declined",
        "target answered Accepted from an invitation addressed to someone else",
    };

    [Theory(DisplayName = "#5447: a night where one of the two is not seated finds nobody")]
    [MemberData(nameof(NotSeatedTogether))]
    public async Task NotSeatedAtTheSameNight_IsNotFound(string relation)
    {
        var w = await WorldAsync();

        switch (relation)
        {
            case "target RSVP Pending":
                await SeedNightAsync(w.Caller.Id, rsvps: [(w.Target.Id, "Pending")]);
                break;
            case "target RSVP Declined":
                await SeedNightAsync(w.Caller.Id, rsvps: [(w.Target.Id, "Declined")]);
                break;
            case "target RSVP Maybe":
                await SeedNightAsync(w.Caller.Id, rsvps: [(w.Target.Id, "Maybe")]);
                break;
            case "caller RSVP Pending at the target's night":
                await SeedNightAsync(w.Target.Id, rsvps: [(w.Caller.Id, "Pending")]);
                break;
            case "target email guest Pending":
                await SeedNightAsync(w.Caller.Id, invitations: [(w.Target.Email, "Pending", null)]);
                break;
            case "target email guest Declined":
                await SeedNightAsync(w.Caller.Id, invitations: [(w.Target.Email, "Declined", w.Target.Id)]);
                break;
            case "target answered Accepted from an invitation addressed to someone else":
                // #4759: a forwarded link answers, it does not seat.
                await SeedNightAsync(w.Caller.Id, invitations: [($"forwarded@{w.Token}.example.test", "Accepted", w.Target.Id)]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(relation), relation, null);
        }

        await ShouldNotFindEachOtherAsync(w, relation);
    }

    // ── live games ───────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5447: an accepted seat links the creator and the account, both ways")]
    public async Task AnAcceptedSeat_IsFound_BothWays()
    {
        var w = await WorldAsync();
        var sessionId = await CreateLiveGameWithOwnSeatAsync(w.Caller);
        await ProposeAsync(w.Caller, sessionId, w.Target);

        var accepted = await SendAsync(w.Target.Token, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/seat-proposal/accept");
        accepted.StatusCode.Should().Be(HttpStatusCode.NoContent, await accepted.Content.ReadAsStringAsync(Ct));

        (await SearchAsync(w.Caller, w.Token)).Should().Contain(w.Target.Id, "the target accepted a seat at the caller's game");
        (await SearchAsync(w.Target, w.Token)).Should().Contain(w.Caller.Id, "the target's seat is accepted, and the caller created the game");
    }

    [Fact(DisplayName = "#5447: two accounts that accepted a seat at a third person's game find each other")]
    public async Task TwoAcceptedSeats_AtAThirdPersonsGame_AreFound()
    {
        var w = await WorldAsync();
        var sessionId = await CreateLiveGameWithOwnSeatAsync(w.Third);
        await ProposeAsync(w.Third, sessionId, w.Caller, color: "Blue");
        await ProposeAsync(w.Third, sessionId, w.Target, color: "Green");
        foreach (var seated in new[] { w.Caller, w.Target })
        {
            var accepted = await SendAsync(seated.Token, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/seat-proposal/accept");
            accepted.StatusCode.Should().Be(HttpStatusCode.NoContent, await accepted.Content.ReadAsStringAsync(Ct));
        }

        (await SearchAsync(w.Caller, w.Token)).Should().Contain(w.Target.Id);
        (await SearchAsync(w.Target, w.Token)).Should().Contain(w.Caller.Id);
    }

    [Theory(DisplayName = "#5447: a seat proposed and not accepted finds nobody")]
    [InlineData("pending")]
    [InlineData("declined")]
    public async Task AProposedSeat_NotAccepted_IsNotFound(string answer)
    {
        var w = await WorldAsync();
        var sessionId = await CreateLiveGameWithOwnSeatAsync(w.Caller);
        await ProposeAsync(w.Caller, sessionId, w.Target);

        if (answer == "declined")
        {
            var declined = await SendAsync(w.Target.Token, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/seat-proposal/decline");
            declined.StatusCode.Should().Be(HttpStatusCode.NoContent, await declined.Content.ReadAsStringAsync(Ct));
        }

        await ShouldNotFindEachOtherAsync(w, $"the proposal is {answer}");
    }

    /// <summary>
    /// Before #5368 the creator linked a seat to any account, and that row looks the same as one linked today by an
    /// internal sender (the start of a night) or by the account itself, except for the consent mark. Without the mark it
    /// is a relation the creator wrote alone.
    /// </summary>
    [Fact(DisplayName = "#5447: a seat linked to an account without its consent (the rows older than #5368) finds nobody")]
    public async Task ASeatLinkedWithoutConsent_IsNotFound()
    {
        var w = await WorldAsync();
        var sessionId = await CreateLiveGameWithOwnSeatAsync(w.Caller);
        await WithDbAsync(async db =>
        {
            db.SessionPlayers.Add(new SessionPlayerEntity
            {
                Id = Guid.NewGuid(),
                LiveGameSessionId = sessionId,
                UserId = w.Target.Id,
                DisplayName = w.Target.Name,
                Color = "Blue",
                Role = "Player",
                JoinedAt = DateTime.UtcNow,
                IsActive = true,
            });
            await db.SaveChangesAsync(Ct);
            return 0;
        });

        await ShouldNotFindEachOtherAsync(w, "a seat linked without consent is written by the creator alone");
    }

    // ── groups ───────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5447: a member of an AgentMemory group is not found by the group's creator")]
    public async Task AGroupMember_IsNotFound()
    {
        var w = await WorldAsync();
        var created = await SendAsync(w.Caller.Token, HttpMethod.Post, "/api/v1/agent-memory/groups",
            new { name = $"Gruppo {w.Token}", initialMemberUserIds = new[] { w.Target.Id } });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));

        await ShouldNotFindEachOtherAsync(w, "anyone adds anyone to a group, without consent");
    }

    // ── the setting ──────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5447: an account with «they can find me by name» on is found by anyone")]
    public async Task TheSettingOn_IsFound()
    {
        var w = await WorldAsync();
        await SetFindableAsync(w.Target, true);

        (await SearchAsync(w.Caller, w.Token)).Should().Contain(w.Target.Id);
    }

    [Fact(DisplayName = "#5447: with the setting off (the default) and no relation, nobody is found; turned off again, the account leaves")]
    public async Task TheSettingOff_WithoutARelation_IsNotFound()
    {
        var w = await WorldAsync();
        await ShouldNotFindEachOtherAsync(w, "the setting is off by default");

        await SetFindableAsync(w.Target, true);
        await SetFindableAsync(w.Target, false);
        (await SearchAsync(w.Caller, w.Token)).Should().NotContain(w.Target.Id, "the setting was turned off again");
    }

    [Fact(DisplayName = "#5447: the caller does not find themselves, even with the setting on")]
    public async Task TheCaller_DoesNotFindThemselves()
    {
        var w = await WorldAsync();
        await SetFindableAsync(w.Caller, true);

        var found = await SearchAsync(w.Caller, w.Token);

        found.Should().NotContain(w.Caller.Id).And.Contain(w.Control.Id);
    }

    [Fact(DisplayName = "#5447: the preferences carry findableByName, off by default; the response is the client's contract")]
    public async Task ThePreferences_CarryTheSetting_AndMatchTheContract()
    {
        var w = await WorldAsync();

        var fresh = await GetPreferencesAsync(w.Target);
        // Not `?.`: a response without the field would skip the assertion, and pass.
        fresh.ContainsKey("findableByName").Should().BeTrue(fresh.ToJsonString());
        fresh["findableByName"]!.GetValue<bool>().Should().BeFalse("the setting is off by default");

        await SetFindableAsync(w.Target, true);
        var on = await GetPreferencesAsync(w.Target);

        var contract = Contract("user-preferences.json");
        JsonNode.DeepEquals(on, contract).Should().BeTrue(
            $"the response must be tests/fixtures/contracts/user-preferences.json.\nresponse: {on.ToJsonString()}\ncontract: {contract.ToJsonString()}");

        var profile = await SendAsync(w.Target.Token, HttpMethod.Get, "/api/v1/users/profile");
        var profileBody = await profile.Content.ReadAsStringAsync(Ct);
        profile.StatusCode.Should().Be(HttpStatusCode.OK, profileBody);
        var profileJson = JsonNode.Parse(profileBody)!.AsObject();
        profileJson.ContainsKey("findableByName").Should().BeTrue(profileBody);
        profileJson["findableByName"]!.GetValue<bool>().Should().BeTrue(profileBody);
    }

    // ── proposals (#5368) ────────────────────────────────────────────────────────────

    [Theory(DisplayName = "#5447: a proposal to an account the search would not show is 422 player_not_found, and seats nobody")]
    [InlineData("players")]
    [InlineData("initialPlayers")]
    public async Task AProposalToAnUnfindableAccount_Is422PlayerNotFound(string route)
    {
        var w = await WorldAsync();

        var response = await ProposeThroughAsync(route, w.Caller, w.Target);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error").GetString().Should().Be("player_not_found");
        (await ReadAsync(db => db.SessionPlayers.AnyAsync(p => p.ProposedUserId == w.Target.Id || p.UserId == w.Target.Id, Ct)))
            .Should().BeFalse("nothing is proposed");
    }

    [Theory(DisplayName = "#5447: a proposal to a findable account is created")]
    [InlineData("players", "setting")]
    [InlineData("initialPlayers", "setting")]
    [InlineData("players", "night")]
    public async Task AProposalToAFindableAccount_IsCreated(string route, string findableBy)
    {
        var w = await WorldAsync();
        if (findableBy == "setting")
            await SetFindableAsync(w.Target, true);
        else
            await SeedNightAsync(w.Caller.Id, rsvps: [(w.Target.Id, AcceptedRsvp)]);

        var response = await ProposeThroughAsync(route, w.Caller, w.Target);

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync(Ct));
        (await ReadAsync(db => db.SessionPlayers.CountAsync(p => p.ProposedUserId == w.Target.Id, Ct)))
            .Should().Be(1, "the seat is proposed to the account");
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────

    private sealed record Account(Guid Id, string Name, string Email, string Token);

    /// <summary>
    /// The accounts of one test, all named with <paramref name="Token"/>: the caller, the target, a third person and a
    /// control that turned the setting on.
    /// </summary>
    private sealed record World(string Token, Account Caller, Account Target, Account Third, Account Control);

    private async Task<World> WorldAsync()
    {
        // users.Email is unique and this class shares one database: a token of its own for each test, in the names too.
        var token = $"{Guid.NewGuid():N}"[..10];
        var world = await WithDbAsync(async db =>
        {
            var caller = await SeedAccountAsync(db, $"Carla {token}", $"carla@{token}.example.test");
            var target = await SeedAccountAsync(db, $"Tobia {token}", $"tobia@{token}.example.test");
            var third = await SeedAccountAsync(db, $"Terzo {token}", $"terzo@{token}.example.test");
            var control = await SeedAccountAsync(db, $"Kevin {token}", $"kevin@{token}.example.test");
            return new World(token, caller, target, third, control);
        });

        await SetFindableAsync(world.Control, true);
        return world;
    }

    private async Task<Account> SeedAccountAsync(MeepleAiDbContext db, string name, string email)
    {
        var userId = Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = userId,
            Email = email,
            DisplayName = name,
            PasswordHash = "not-a-real-hash",
            Role = "user",
            Tier = "free",
            Status = "Active",
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(Ct);
        var (_, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(db, userId, Ct);
        return new Account(userId, name, email, sessionToken);
    }

    /// <summary>
    /// Neither finds the other, while both find the control: the search ran and answered, it did not fail into an empty
    /// list.
    /// </summary>
    private async Task ShouldNotFindEachOtherAsync(World w, string because)
    {
        var byCaller = await SearchAsync(w.Caller, w.Token);
        byCaller.Should().Contain(w.Control.Id, "the control is found by the setting: the search ran");
        byCaller.Should().NotContain(w.Target.Id, because);

        var byTarget = await SearchAsync(w.Target, w.Token);
        byTarget.Should().Contain(w.Control.Id, "the control is found by the setting: the search ran");
        byTarget.Should().NotContain(w.Caller.Id, because);
    }

    private async Task<List<Guid>> SearchAsync(Account who, string term)
    {
        var response = await SendAsync(who.Token, HttpMethod.Get, $"/api/v1/users/search?query={Uri.EscapeDataString(term)}&limit=50");
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.EnumerateArray()
            .Select(e => Guid.Parse(e.GetProperty("id").GetString()!))
            .ToList();
    }

    private async Task SetFindableAsync(Account who, bool findable)
    {
        var response = await SendAsync(who.Token, HttpMethod.Put, "/api/v1/users/preferences", new { findableByName = findable });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task<JsonObject> GetPreferencesAsync(Account who)
    {
        var response = await SendAsync(who.Token, HttpMethod.Get, "/api/v1/users/preferences");
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonNode.Parse(body)!.AsObject();
    }

    /// <summary>A night organized by <paramref name="organizerId"/>, with its RSVP rows and its email invitations.</summary>
    private Task SeedNightAsync(
        Guid organizerId,
        (Guid UserId, string Status)[]? rsvps = null,
        (string Email, string Status, Guid? RespondedBy)[]? invitations = null) =>
        WithDbAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var nightId = Guid.NewGuid();
            db.GameNightEvents.Add(new GameNightEventEntity
            {
                Id = nightId,
                OrganizerId = organizerId,
                Title = "Serata",
                ScheduledAt = now.AddDays(-2),
                GameIdsJson = "[]",
                Status = "Published",
                CreatedAt = now.AddDays(-7),
            });

            foreach (var (userId, status) in rsvps ?? [])
            {
                db.GameNightRsvps.Add(new GameNightRsvpEntity
                {
                    Id = Guid.NewGuid(),
                    EventId = nightId,
                    UserId = userId,
                    Status = status,
                    RespondedAt = status == "Pending" ? null : now.AddDays(-5),
                    CreatedAt = now.AddDays(-7),
                });
            }

            foreach (var (email, status, respondedBy) in invitations ?? [])
            {
                db.GameNightInvitations.Add(new GameNightInvitationEntity
                {
                    Id = Guid.NewGuid(),
                    Token = Guid.NewGuid().ToString("N"),
                    UnsubscribeKey = Guid.NewGuid().ToString("N"),
                    GameNightId = nightId,
                    Email = email,
                    Status = status,
                    ExpiresAt = now.AddDays(7),
                    RespondedAt = respondedBy is null ? null : now.AddDays(-5),
                    RespondedByUserId = respondedBy,
                    CreatedAt = now.AddDays(-7),
                    CreatedBy = organizerId,
                });
            }

            await db.SaveChangesAsync(Ct);
            return nightId;
        });

    /// <summary>A live game created by <paramref name="creator"/>, who takes the first seat with their own account.</summary>
    private async Task<Guid> CreateLiveGameWithOwnSeatAsync(Account creator)
    {
        var gameId = await WithDbAsync(db => TestSessionHelper.SeedSharedGameAsync(db, $"Catan {Guid.NewGuid():N}"));
        var created = await SendAsync(creator.Token, HttpMethod.Post, "/api/v1/live-sessions", new { gameName = "Catan", gameId });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var sessionId = await created.Content.ReadFromJsonAsync<Guid>(Ct);

        var own = await SendAsync(creator.Token, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/players",
            new { displayName = creator.Name, color = "Red", userId = creator.Id });
        own.StatusCode.Should().Be(HttpStatusCode.Created, await own.Content.ReadAsStringAsync(Ct));
        return sessionId;
    }

    /// <summary>
    /// <paramref name="creator"/> proposes a seat to <paramref name="target"/>. Since #5447 a proposal needs the target to
    /// be findable: the target turns the setting on for it, and off again once the proposal is made, so that the setting
    /// does not decide the searches that follow.
    /// </summary>
    private async Task ProposeAsync(Account creator, Guid sessionId, Account target, string color = "Blue")
    {
        await SetFindableAsync(target, true);
        var proposed = await SendAsync(creator.Token, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/players",
            new { displayName = $"Ospite {color}", color, userId = target.Id });
        proposed.StatusCode.Should().Be(HttpStatusCode.Created, await proposed.Content.ReadAsStringAsync(Ct));
        await SetFindableAsync(target, false);
    }

    /// <summary>A proposal to <paramref name="target"/> through one of the two routes of #5368.</summary>
    private async Task<HttpResponseMessage> ProposeThroughAsync(string route, Account creator, Account target)
    {
        var gameId = await WithDbAsync(db => TestSessionHelper.SeedSharedGameAsync(db, $"Catan {Guid.NewGuid():N}"));
        if (route == "initialPlayers")
        {
            return await SendAsync(creator.Token, HttpMethod.Post, "/api/v1/live-sessions", new
            {
                gameName = "Catan",
                gameId,
                initialPlayers = new object[]
                {
                    new { displayName = creator.Name, userId = creator.Id },
                    new { displayName = "Ospite", userId = target.Id },
                },
            });
        }

        var sessionId = await CreateLiveGameWithOwnSeatAsync(creator);
        return await SendAsync(creator.Token, HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/players",
            new { displayName = "Ospite", color = "Blue", userId = target.Id });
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

    private Task WithDbAsync(Func<MeepleAiDbContext, Task> work) => ReadAsync(async db =>
    {
        await work(db);
        return true;
    });

    /// <summary>The response the client's preferences schema parses, as the frontend test pins it.</summary>
    private static JsonObject Contract(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        var relative = Path.Combine("tests", "fixtures", "contracts", name);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, relative)))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the contract files live at the root of the monorepo, next to the test binary's ancestors");
        return JsonNode.Parse(File.ReadAllText(Path.Combine(dir!.FullName, relative)))!.AsObject();
    }
}
