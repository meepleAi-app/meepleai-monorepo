using System.Net;
using System.Text.Json;
using Api.BoundedContexts.GameToolkit.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SessionTracking;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Infrastructure;

/// <summary>
/// #5323: the anonymous routes of the catalog never show a user's address. Since #5160 every user has a
/// <c>DisplayName</c>, so the old <c>DisplayName ?? Email</c> no longer falls back to the address; the risk left
/// is a name that IS the address (OAuth, an admin edit, an accepted invitation), which only
/// <c>PlayerDisplayNames.ForOthers</c> catches. And a personal toolkit dashboard is its owner's: it is not listed,
/// nor counted, in the public detail or in the search (decision of 2026-12-13, ADR-101).
/// </summary>
public sealed partial class SharedGameCatalogEndpointsIntegrationTests
{
    private const string AddressAsName = "marta.rossi@example.test";

    [Fact]
    public async Task Detail_lists_no_personal_dashboard_nor_its_owner()
    {
        var game = await CreateTestGameAsync(GameStatus.Published);
        var owner = await SeedUserAsync(AddressAsName, displayName: AddressAsName);
        await SeedPersonalDashboardAsync(game.Id, owner);
        // A second dashboard made now: two new ones were the threshold of «new this week» (>= 2) before #5323.
        await SeedPersonalDashboardAsync(game.Id, await SeedUserAsync("other@example.test", displayName: "Other"));

        var response = await _client.GetAsync($"/api/v1/shared-games/{game.Id}", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        ShouldNotExposeTheAddress(body, AddressAsName);
        body.Should().NotContain(owner.ToString(), "a dashboard's owner is not named, nor identified, in public");

        using var json = JsonDocument.Parse(body);
        var detail = json.RootElement;
        detail.GetProperty("toolkits").GetArrayLength().Should().Be(0, "a personal dashboard is not a public toolkit");
        detail.GetProperty("toolkitsCount").GetInt32().Should().Be(0);
        detail.GetProperty("contributorsCount").GetInt32().Should().Be(0, "a dashboard's owner is not a contributor");
        detail.GetProperty("isNew").GetBoolean().Should().BeFalse("new personal dashboards are no new catalog content");
    }

    [Fact]
    public async Task Search_neither_counts_a_personal_dashboard_nor_finds_it_with_the_toolkit_chip()
    {
        var game = await CreateTestGameAsync(GameStatus.Published);
        var owner = await SeedUserAsync(AddressAsName, displayName: AddressAsName);
        await SeedPersonalDashboardAsync(game.Id, owner);
        await SeedPersonalDashboardAsync(game.Id, await SeedUserAsync("other@example.test", displayName: "Other"));

        var withChip = await _client.GetAsync(
            $"/api/v1/shared-games?search={Uri.EscapeDataString(game.Title)}&hasToolkit=true",
            TestContext.Current.CancellationToken);
        var withChipBody = await withChip.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        withChip.StatusCode.Should().Be(HttpStatusCode.OK, withChipBody);
        withChipBody.Should().NotContain(game.Id.ToString(), "the toolkit chip does not find a personal dashboard");

        var plain = await _client.GetAsync(
            $"/api/v1/shared-games?search={Uri.EscapeDataString(game.Title)}",
            TestContext.Current.CancellationToken);
        var plainBody = await plain.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        plain.StatusCode.Should().Be(HttpStatusCode.OK, plainBody);

        using var json = JsonDocument.Parse(plainBody);
        var card = json.RootElement.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("id").GetGuid() == game.Id);
        card.GetProperty("toolkitsCount").GetInt32().Should().Be(0);
        card.GetProperty("contributorsCount").GetInt32().Should().Be(0);
        card.GetProperty("newThisWeekCount").GetInt32().Should().Be(0, "two new dashboards are no new catalog content");

        var newChip = await _client.GetAsync(
            $"/api/v1/shared-games?search={Uri.EscapeDataString(game.Title)}&isNew=true",
            TestContext.Current.CancellationToken);
        var newChipBody = await newChip.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        newChip.StatusCode.Should().Be(HttpStatusCode.OK, newChipBody);
        newChipBody.Should().NotContain(game.Id.ToString(), "the «new» chip does not count personal dashboards");

        // The «Contrib» sort is a constant now (#5329 gives the count a source): it still has to run.
        var byContributors = await _client.GetAsync(
            $"/api/v1/shared-games?search={Uri.EscapeDataString(game.Title)}&sortBy=Contrib&sortDescending=true",
            TestContext.Current.CancellationToken);
        var byContributorsBody = await byContributors.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        byContributors.StatusCode.Should().Be(HttpStatusCode.OK, byContributorsBody);
        byContributorsBody.Should().Contain(game.Id.ToString());
    }

    [Fact]
    public async Task Contributors_show_a_neutral_name_for_a_name_that_is_or_holds_the_address()
    {
        var game = await CreateTestGameAsync(GameStatus.Published);
        var isTheAddress = await SeedUserAsync(AddressAsName, displayName: AddressAsName);
        var holdsTheAddress = await SeedUserAsync(
            "luca.bianchi@example.test", displayName: "Luca (luca.bianchi@example.test)");
        // What an accepted invitation stores as the name: the part of the address before the «@».
        var isTheLocalPart = await SeedUserAsync("paolo.neri@example.test", displayName: "paolo.neri");
        var named = await SeedUserAsync("anna.verdi@example.test", displayName: "Anna");
        var gone = Guid.NewGuid(); // a contributor whose account no longer exists (users rows are hard-deleted)
        await SeedContributorsAsync(game.Id, isTheAddress, holdsTheAddress, isTheLocalPart, named, gone);

        var response = await _client.GetAsync(
            $"/api/v1/shared-games/{game.Id}/contributors", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        ShouldNotExposeTheAddress(body, AddressAsName);
        ShouldNotExposeTheAddress(body, "luca.bianchi@example.test");
        ShouldNotExposeTheAddress(body, "paolo.neri@example.test");
        ShouldNotExposeTheAddress(body, "anna.verdi@example.test");

        using var json = JsonDocument.Parse(body);
        var names = json.RootElement.EnumerateArray()
            .ToDictionary(c => c.GetProperty("userId").GetGuid(), c => c.GetProperty("userName").GetString());
        names[isTheAddress].Should().Be("Giocatore");
        names[holdsTheAddress].Should().Be("Giocatore");
        names[isTheLocalPart].Should().Be("Giocatore", "the part before the @ is the address without its domain");
        names[named].Should().Be("Anna", "a usable name is shown as it is");
        names[gone].Should().Be("Giocatore", "a contributor without an account gets the same neutral name");
    }

    [Fact]
    public async Task TopContributors_leave_out_a_name_that_is_the_address_or_its_part_before_the_at()
    {
        var game = await CreateTestGameAsync(GameStatus.Published);
        var named = await SeedUserAsync("anna.verdi@example.test", displayName: "Anna");
        var isTheAddress = await SeedUserAsync(AddressAsName, displayName: AddressAsName);
        var isTheLocalPart = await SeedUserAsync("paolo.neri@example.test", displayName: "paolo.neri");
        await SeedCompletedSessionsAsync(game.Id, named, isTheAddress, isTheLocalPart);

        // The key is per limit and the host's cache outlives a test: a limit no other test asks for.
        var response = await _client.GetAsync(
            "/api/v1/shared-games/top-contributors?limit=19", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        ShouldNotExposeTheAddress(body, AddressAsName);
        ShouldNotExposeTheAddress(body, "paolo.neri@example.test");
        body.Should().Contain(named.ToString(), "a user with a name fit to show stays on the leaderboard");
        body.Should().NotContain(isTheAddress.ToString()).And.NotContain(isTheLocalPart.ToString());
    }

    [Fact]
    public async Task BadgeLeaderboard_shows_a_neutral_name_for_a_name_that_is_or_holds_the_address()
    {
        var game = await CreateTestGameAsync(GameStatus.Published);
        var isTheAddress = await SeedUserAsync(AddressAsName, displayName: AddressAsName);
        var holdsTheAddress = await SeedUserAsync(
            "luca.bianchi@example.test", displayName: "Luca (luca.bianchi@example.test)");
        // What an accepted invitation stores as the name: the part of the address before the «@».
        var isTheLocalPart = await SeedUserAsync("paolo.neri@example.test", displayName: "paolo.neri");
        var named = await SeedUserAsync("anna.verdi@example.test", displayName: "Anna");
        var gone = Guid.NewGuid(); // a contributor whose account no longer exists (users rows are hard-deleted)
        await SeedContributorsAsync(game.Id, isTheAddress, holdsTheAddress, isTheLocalPart, named, gone);

        var response = await _client.GetAsync(
            "/api/v1/badges/leaderboard?period=AllTime&pageSize=100", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        ShouldNotExposeTheAddress(body, AddressAsName);
        ShouldNotExposeTheAddress(body, "luca.bianchi@example.test");
        ShouldNotExposeTheAddress(body, "paolo.neri@example.test");
        ShouldNotExposeTheAddress(body, "anna.verdi@example.test");

        using var json = JsonDocument.Parse(body);
        var rows = json.RootElement.EnumerateArray().ToList();
        rows.Select(r => r.GetProperty("rank").GetInt32()).Should().Equal(
            new[] { 1, 2, 3, 4, 5 }, "nobody leaves the leaderboard: only the name becomes neutral");
        var names = rows.ToDictionary(r => r.GetProperty("userId").GetGuid(), r => r.GetProperty("userName").GetString());
        names[isTheAddress].Should().Be("Giocatore");
        names[holdsTheAddress].Should().Be("Giocatore");
        names[isTheLocalPart].Should().Be("Giocatore", "the part before the @ is the address without its domain");
        names[named].Should().Be("Anna", "a usable name is shown as it is");
        names[gone].Should().Be("Giocatore", "a contributor without an account gets the same neutral name");
    }

    [Fact]
    public async Task SessionContributors_show_a_neutral_name_for_a_name_that_is_or_holds_the_address()
    {
        var game = await CreateTestGameAsync(GameStatus.Published);
        var isTheAddress = await SeedUserAsync(AddressAsName, displayName: AddressAsName);
        var holdsTheAddress = await SeedUserAsync(
            "luca.bianchi@example.test", displayName: "Luca (luca.bianchi@example.test)");
        // What an accepted invitation stores as the name: the part of the address before the «@».
        var isTheLocalPart = await SeedUserAsync("paolo.neri@example.test", displayName: "paolo.neri");
        var named = await SeedUserAsync("anna.verdi@example.test", displayName: "Anna");
        const string GuestAddress = "ospite.gialli@example.test";
        await SeedFinalizedTrackingSessionsAsync(
            game.Id, GuestAddress, isTheAddress, holdsTheAddress, isTheLocalPart, named);

        var response = await _client.GetAsync(
            $"/api/v1/games/{game.Id}/session-contributors", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        ShouldNotExposeTheAddress(body, AddressAsName);
        ShouldNotExposeTheAddress(body, "luca.bianchi@example.test");
        ShouldNotExposeTheAddress(body, "paolo.neri@example.test");
        ShouldNotExposeTheAddress(body, "anna.verdi@example.test");
        ShouldNotExposeTheAddress(body, GuestAddress);

        using var json = JsonDocument.Parse(body);
        var rows = json.RootElement.EnumerateArray()
            .ToDictionary(c => c.GetProperty("userId").GetGuid());
        rows.Keys.Should().BeEquivalentTo(
            new[] { isTheAddress, holdsTheAddress, isTheLocalPart, named }, "nobody registered leaves the strip");
        foreach (var unfit in new[] { isTheAddress, holdsTheAddress, isTheLocalPart })
        {
            rows[unfit].GetProperty("displayName").GetString().Should().Be("Giocatore");
            rows[unfit].GetProperty("initials").GetString().Should().Be("G", "the initials come from the shown name");
            rows[unfit].GetProperty("sessionCount").GetInt32().Should().Be(1);
        }
        rows[named].GetProperty("displayName").GetString().Should().Be("Anna", "a usable name is shown as it is");
        rows[named].GetProperty("initials").GetString().Should().Be("A");
    }

    private static void ShouldNotExposeTheAddress(string body, string address)
    {
        body.Should().NotContainEquivalentOf(address, "an anonymous route never shows a user's address");
        var localPart = address[..address.IndexOf('@', StringComparison.Ordinal)];
        body.Should().NotContainEquivalentOf(localPart, "nor the part of it before the @");
    }

    private async Task<Guid> SeedUserAsync(string email, string displayName)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var user = new UserEntity
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = displayName,
            Role = "user",
            CreatedAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return user.Id;
    }

    private async Task SeedPersonalDashboardAsync(Guid gameId, Guid ownerId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        db.Toolkits.Add(Toolkit.CreateDefault(gameId).Override(ownerId));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task SeedCompletedSessionsAsync(Guid gameId, params Guid[] userIds)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        foreach (var userId in userIds)
        {
            db.GameSessions.Add(new GameSessionEntity
            {
                Id = Guid.NewGuid(),
                GameId = gameId,
                CreatedByUserId = userId,
                Status = "Completed",
                StartedAt = DateTime.UtcNow.AddHours(-1),
                CompletedAt = DateTime.UtcNow,
                PlayersJson = "[]",
            });
        }

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// One finalized SessionTracking session per user, the user in the owner's seat; the last one also seats a guest
    /// (no UserId) called <paramref name="guestName"/>.
    /// </summary>
    private async Task SeedFinalizedTrackingSessionsAsync(Guid gameId, string guestName, params Guid[] userIds)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        for (var i = 0; i < userIds.Length; i++)
        {
            var session = new SessionEntity
            {
                Id = Guid.NewGuid(),
                UserId = userIds[i],
                GameId = gameId,
                SessionCode = $"PN{i:D4}",
                SessionType = "Standard",
                Status = "Finalized",
                SessionDate = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = userIds[i],
                FinalizedAt = DateTime.UtcNow,
            };
            session.Participants.Add(new ParticipantEntity
            {
                Id = Guid.NewGuid(),
                SessionId = session.Id,
                UserId = userIds[i],
                DisplayName = "Seat",
                IsOwner = true,
                JoinOrder = 1,
                CreatedAt = DateTime.UtcNow,
            });
            if (i == userIds.Length - 1)
            {
                session.Participants.Add(new ParticipantEntity
                {
                    Id = Guid.NewGuid(),
                    SessionId = session.Id,
                    UserId = null,
                    DisplayName = guestName,
                    JoinOrder = 2,
                    CreatedAt = DateTime.UtcNow,
                });
            }
            db.SessionTrackingSessions.Add(session);
        }

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task SeedContributorsAsync(Guid gameId, params Guid[] userIds)
    {
        using var scope = _factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IContributorRepository>();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        for (var i = 0; i < userIds.Length; i++)
        {
            await repository.AddAsync(
                Contributor.Create(userIds[i], gameId, isPrimary: i == 0), TestContext.Current.CancellationToken);
        }
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
