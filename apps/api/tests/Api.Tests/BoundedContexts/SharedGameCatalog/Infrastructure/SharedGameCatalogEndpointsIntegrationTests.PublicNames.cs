using System.Net;
using System.Text.Json;
using Api.BoundedContexts.GameToolkit.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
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
    }

    [Fact]
    public async Task Search_neither_counts_a_personal_dashboard_nor_finds_it_with_the_toolkit_chip()
    {
        var game = await CreateTestGameAsync(GameStatus.Published);
        var owner = await SeedUserAsync(AddressAsName, displayName: AddressAsName);
        await SeedPersonalDashboardAsync(game.Id, owner);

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
    }

    [Fact]
    public async Task Contributors_show_a_neutral_name_for_a_name_that_is_or_holds_the_address()
    {
        var game = await CreateTestGameAsync(GameStatus.Published);
        var isTheAddress = await SeedUserAsync(AddressAsName, displayName: AddressAsName);
        var holdsTheAddress = await SeedUserAsync(
            "luca.bianchi@example.test", displayName: "Luca (luca.bianchi@example.test)");
        var named = await SeedUserAsync("anna.verdi@example.test", displayName: "Anna");
        var gone = Guid.NewGuid(); // a contributor whose account no longer exists (users rows are hard-deleted)
        await SeedContributorsAsync(game.Id, isTheAddress, holdsTheAddress, named, gone);

        var response = await _client.GetAsync(
            $"/api/v1/shared-games/{game.Id}/contributors", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        ShouldNotExposeTheAddress(body, AddressAsName);
        ShouldNotExposeTheAddress(body, "luca.bianchi@example.test");
        ShouldNotExposeTheAddress(body, "anna.verdi@example.test");

        using var json = JsonDocument.Parse(body);
        var names = json.RootElement.EnumerateArray()
            .ToDictionary(c => c.GetProperty("userId").GetGuid(), c => c.GetProperty("userName").GetString());
        names[isTheAddress].Should().Be("Giocatore");
        names[holdsTheAddress].Should().Be("Giocatore");
        names[named].Should().Be("Anna", "a usable name is shown as it is");
        names[gone].Should().Be("Giocatore", "a contributor without an account gets the same neutral name");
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
