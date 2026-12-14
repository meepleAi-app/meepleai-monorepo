using System.Text.RegularExpressions;
using Api.BoundedContexts.Authentication.Domain.Constants;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.Authentication;
using Api.Infrastructure.Migrations;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.Authentication;

/// <summary>
/// #5333 — the migration <see cref="RenameAddressLikeDisplayNames"/>, the very SQL it runs, on Postgres. It gives a
/// generated name to the names that still show an address: the one the acceptance of an invitation saved (the part
/// of the invited address before the «@», cleaned and cut), and any name with an «@».
/// </summary>
/// <remarks>
/// The form the invitation saved is written here as <c>AcceptInvitationCommandHandler</c> wrote it before #5333
/// (<see cref="NameTheInvitationSaved"/>), so the SQL is held to the C# it replaces, on the cases where the two could
/// part: case, characters removed, the cut at 50, nothing left.
/// </remarks>
[Collection("Integration-GroupB")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5333")]
public sealed class RenameAddressLikeDisplayNamesIntegrationTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private string _databaseName = string.Empty;
    private ServiceProvider? _serviceProvider;
    private Guid _inviterId;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public RenameAddressLikeDisplayNamesIntegrationTests(SharedTestcontainersFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_rename5333_{Guid.NewGuid():N}";
        var connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);
        _serviceProvider = IntegrationServiceCollectionBuilder.CreateBase(connectionString).BuildServiceProvider();

        await using (var scope = _serviceProvider.CreateAsyncScope())
        {
            await TestMigrationHelper.MigrateWithRetryAsync(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>(), Ct);
        }

        _inviterId = await InsertUserAsync("admin-5333@example.com", "Admin");
    }

    public async ValueTask DisposeAsync()
    {
        if (_serviceProvider is not null)
            await _serviceProvider.DisposeAsync();
        try { await _fixture.DropIsolatedDatabaseAsync(_databaseName); }
        catch { /* ignore cleanup errors */ }
    }

    [Theory]
    [InlineData("marta.rossi@vecchio.it")]
    [InlineData("Anna+Gioco@Example.com")]
    [InlineData("luca_neri-1@example.com")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.bbbbbbbbbbbbbbbbbbbbbbbbbbbbb@example.com")]
    public async Task TheNameTheInvitationSaved_GetsAGeneratedOne(string invitedEmail)
    {
        var saved = NameTheInvitationSaved(invitedEmail);
        var userId = await InsertUserAsync(invitedEmail.ToLowerInvariant(), saved);
        await InsertAcceptedInvitationAsync(invitedEmail, acceptedBy: userId);

        await RenameAsync();

        var stored = await ReadNameAsync(userId);
        GeneratedDisplayName.IsGenerated(stored).Should().BeTrue($"«{saved}» was the address before the «@»; now «{stored}»");
    }

    [Fact]
    public async Task TheUserFallback_WhenNothingWasLeftOfTheAddress_Stays()
    {
        // «User» shows nothing of the address.
        const string invitedEmail = "!!!@example.com";
        NameTheInvitationSaved(invitedEmail).Should().Be("User");
        var userId = await InsertUserAsync(invitedEmail, "User");
        await InsertAcceptedInvitationAsync(invitedEmail, acceptedBy: userId);

        await RenameAsync();

        (await ReadNameAsync(userId)).Should().Be("User");
    }

    [Fact]
    public async Task ANameChosenAfterwards_Stays()
    {
        var userId = await InsertUserAsync("marta.rossi@vecchio.it", "Marta Rossi");
        await InsertAcceptedInvitationAsync("marta.rossi@vecchio.it", acceptedBy: userId);

        await RenameAsync();

        (await ReadNameAsync(userId)).Should().Be("Marta Rossi");
    }

    [Fact]
    public async Task AProvisionedInvitation_KeepsTheNameTheAdminWrote()
    {
        // pending_user_id: the admin created the account with a name, which the invitation did not touch.
        var userId = await InsertUserAsync("marta.rossi@vecchio.it", "marta.rossi");
        await InsertAcceptedInvitationAsync("marta.rossi@vecchio.it", acceptedBy: userId, pendingUser: userId);

        await RenameAsync();

        (await ReadNameAsync(userId)).Should().Be("marta.rossi");
    }

    [Fact]
    public async Task TheSameNameWithoutAnInvitationOfTheirOwn_Stays()
    {
        // Marta accepted an invitation and kept its name; Mario registered and chose that very name: only Marta's goes.
        var martaId = await InsertUserAsync("marta.rossi@vecchio.it", "marta.rossi");
        await InsertAcceptedInvitationAsync("marta.rossi@vecchio.it", acceptedBy: martaId);
        var marioId = await InsertUserAsync("mario@example.com", "marta.rossi");

        await RenameAsync();

        GeneratedDisplayName.IsGenerated(await ReadNameAsync(martaId)).Should().BeTrue();
        (await ReadNameAsync(marioId)).Should().Be("marta.rossi");
    }

    [Fact]
    public async Task AnInvitationNotAcceptedYet_TouchesNoOne()
    {
        var userId = await InsertUserAsync("marta.rossi@vecchio.it", "marta.rossi");
        await InsertInvitationAsync("marta.rossi@vecchio.it", status: "Pending", acceptedBy: null, pendingUser: null);

        await RenameAsync();

        (await ReadNameAsync(userId)).Should().Be("marta.rossi");
    }

    [Theory]
    [InlineData("DJ@Home.TV")]
    [InlineData("Marta (marta.rossi@vecchio.it)")]
    [InlineData("old.address@provider.it")]
    public async Task AnyNameWithAnAt_GetsAGeneratedOne(string name)
    {
        var userId = await InsertUserAsync("someone-5333@example.com", name);

        await RenameAsync();

        GeneratedDisplayName.IsGenerated(await ReadNameAsync(userId)).Should().BeTrue();
    }

    [Theory]
    [InlineData("Anna Bianchi")]
    [InlineData("José Ñúñez")]
    [InlineData("Player-ab12cd3")]
    public async Task ANameWithoutAnAtOrAnInvitation_Stays(string name)
    {
        var userId = await InsertUserAsync("anna-5333@example.com", name);

        await RenameAsync();

        (await ReadNameAsync(userId)).Should().Be(name);
    }

    [Fact]
    public async Task EveryRenamedRow_GetsANameOfItsOwn_AndASecondRunChangesNothing()
    {
        // The generated name is made per row (gen_random_uuid), not once for the whole update.
        var first = await InsertUserAsync("first-5333@example.com", "first@example.com");
        var second = await InsertUserAsync("second-5333@example.com", "second@example.com");

        await RenameAsync();
        var afterFirstRun = (await ReadNameAsync(first), await ReadNameAsync(second));
        await RenameAsync();

        afterFirstRun.Item1.Should().NotBe(afterFirstRun.Item2);
        (await ReadNameAsync(first), await ReadNameAsync(second)).Should().Be(afterFirstRun);
    }

    /// <summary>The name <c>AcceptInvitationCommandHandler</c> saved before #5333, from the invited address.</summary>
    private static string NameTheInvitationSaved(string invitedEmail)
    {
        var rawName = invitedEmail.ToLowerInvariant().Split('@')[0];
        var displayName = Regex.Replace(rawName, @"[^a-zA-Z0-9._\-]", "", RegexOptions.None, TimeSpan.FromSeconds(1));
        if (string.IsNullOrWhiteSpace(displayName))
            displayName = "User";
        return displayName.Length > 50 ? displayName[..50] : displayName;
    }

    private async Task RenameAsync()
    {
        await using var scope = _serviceProvider!.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>().Database
            .ExecuteSqlRawAsync(RenameAddressLikeDisplayNames.RenameSql, Ct);
    }

    private Task InsertAcceptedInvitationAsync(string email, Guid acceptedBy, Guid? pendingUser = null) =>
        InsertInvitationAsync(email, status: "Accepted", acceptedBy, pendingUser);

    private async Task InsertInvitationAsync(string email, string status, Guid? acceptedBy, Guid? pendingUser)
    {
        await using var scope = _serviceProvider!.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        db.Set<InvitationTokenEntity>().Add(new InvitationTokenEntity
        {
            Id = Guid.NewGuid(),
            Email = email,
            Role = "user",
            TokenHash = Guid.NewGuid().ToString("N"),
            InvitedByUserId = _inviterId,
            Status = status,
            ExpiresAt = DateTime.UtcNow.AddDays(7),
            CreatedAt = DateTime.UtcNow.AddDays(-1),
            AcceptedAt = acceptedBy is null ? null : DateTime.UtcNow,
            AcceptedByUserId = acceptedBy,
            PendingUserId = pendingUser,
        });
        await db.SaveChangesAsync(Ct);
    }

    private async Task<Guid> InsertUserAsync(string email, string displayName)
    {
        var id = Guid.NewGuid();
        await using var scope = _serviceProvider!.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        db.Users.Add(new UserEntity
        {
            Id = id,
            Email = $"{id:N}.{email}",
            DisplayName = displayName,
            Role = "user",
            Tier = "free",
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(Ct);
        return id;
    }

    private async Task<string?> ReadNameAsync(Guid id)
    {
        await using var scope = _serviceProvider!.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>().Users.AsNoTracking()
            .Where(u => u.Id == id)
            .Select(u => u.DisplayName)
            .SingleAsync(Ct);
    }
}
