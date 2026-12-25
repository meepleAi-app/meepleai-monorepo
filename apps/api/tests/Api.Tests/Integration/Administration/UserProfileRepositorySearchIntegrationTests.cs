using Api.BoundedContexts.Administration.Infrastructure.Persistence;
using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.Repositories;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Domain.ValueObjects;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Api.Tests.Integration.Administration;

/// <summary>
/// #4727: the user search that any signed-in user can call. Against a real PostgreSQL, because the thing under
/// test is the ILIKE the in-memory provider cannot run: the email column matches nobody, and <c>%</c> / <c>_</c>
/// typed by the caller are characters, not wildcards (a two-character <c>__</c> used to match every account).
/// #5374: a partial match leaves out the generated names and the accounts that are not active. «Pl» matched every
/// generated name, fifty a call: term after term, that listed the accounts of everyone who never chose a name.
/// <para>
/// #5447: the search is among the accounts the searcher can reach. These tests are about the match on the name, so
/// every account they seed has «they can find me by name» on, and the searcher is nobody in particular
/// (<see cref="Searcher"/>); the reach itself is tested through the endpoint, in <c>UserSearchFindabilityEndpointTests</c>.
/// </para>
/// </summary>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "Administration")]
[Trait("Issue", "4727")]
public sealed class UserProfileRepositorySearchIntegrationTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private string _databaseName = string.Empty;
    private MeepleAiDbContext? _dbContext;
    private IUserRepository? _users;
    private IUnitOfWork? _unitOfWork;
    private UserProfileRepository? _sut;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public UserProfileRepositorySearchIntegrationTests(SharedTestcontainersFixture fixture)
    {
        _fixture = fixture;
    }

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_usersearch_{Guid.NewGuid():N}";
        var connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);

        var services = IntegrationServiceCollectionBuilder.CreateBase(connectionString);
        services.AddScoped<IUserRepository, UserRepository>();
        var provider = services.BuildServiceProvider();

        _dbContext = provider.GetRequiredService<MeepleAiDbContext>();
        _users = provider.GetRequiredService<IUserRepository>();
        _unitOfWork = provider.GetRequiredService<IUnitOfWork>();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await _dbContext.Database.MigrateAsync(Ct);
                break;
            }
            catch (NpgsqlException) when (attempt < 2)
            {
                await Task.Delay(TestConstants.Timing.RetryDelay, Ct);
            }
        }

        // UserProfile reads the view vw_user_profiles, which Program.cs creates at startup and no migration does.
        await _dbContext.Database.ExecuteSqlRawAsync(
            "CREATE OR REPLACE VIEW vw_user_profiles AS SELECT * FROM users;", Ct);

        _sut = new UserProfileRepository(_dbContext);
    }

    public async ValueTask DisposeAsync()
    {
        _dbContext?.Dispose();

        if (!string.IsNullOrEmpty(_databaseName))
        {
            try
            {
                await _fixture.DropIsolatedDatabaseAsync(_databaseName);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }
    }

    /// <summary>#5447: the searcher of every search here; no account, so the reach is the setting alone.</summary>
    private static readonly Guid Searcher = Guid.Parse("5447aaaa-0000-4000-8000-000000000001");

    private async Task SeedAsync(params (string Email, string DisplayName)[] people)
    {
        foreach (var (email, displayName) in people)
        {
            var user = new User(
                id: Guid.NewGuid(),
                email: new Email(email),
                displayName: displayName,
                passwordHash: PasswordHash.Create("UniqueT3stPwd!"),
                role: Role.User,
                tier: UserTier.Free);
            user.SetFindableByName(true);
            await _users!.AddAsync(user, Ct);
        }

        await _unitOfWork!.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task SearchByDisplayName_MatchesPartiallyAndIgnoresCase()
    {
        await SeedAsync(("carla@example.com", "Carla Bianchi"), ("dario@example.com", "Dario Verdi"));

        var result = await _sut!.SearchByDisplayNameAsync(Searcher, "CARL", 10, Ct);

        result.Select(u => u.DisplayName).Should().Equal("Carla Bianchi");
    }

    [Fact]
    public async Task SearchByDisplayName_NeverMatchesTheEmailColumn()
    {
        await SeedAsync(("mario.rossi@gmail.com", "Mario"), ("anna@gmail.com", "Anna"));

        (await _sut!.SearchByDisplayNameAsync(Searcher, "gmail", 10, Ct)).Should().BeEmpty();
        (await _sut.SearchByDisplayNameAsync(Searcher, "rossi", 10, Ct)).Should().BeEmpty();
        (await _sut.SearchByDisplayNameAsync(Searcher, "mario.rossi@gmail.com", 10, Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task SearchByDisplayName_WildcardsTypedByTheCallerAreLiteralCharacters()
    {
        await SeedAsync(
            ("anna@example.com", "Anna"),
            ("bruno@example.com", "Bruno"),
            ("sicuro@example.com", "100%Sicuro"),
            ("trattino@example.com", "Sotto_linea"));

        // Two characters that used to be two wildcards, and so matched every name.
        (await _sut!.SearchByDisplayNameAsync(Searcher, "__", 10, Ct)).Should().BeEmpty();
        (await _sut.SearchByDisplayNameAsync(Searcher, "%%", 10, Ct)).Should().BeEmpty();

        // The same characters still find the names that really contain them.
        (await _sut.SearchByDisplayNameAsync(Searcher, "100%", 10, Ct)).Select(u => u.DisplayName).Should().Equal("100%Sicuro");
        (await _sut.SearchByDisplayNameAsync(Searcher, "o_l", 10, Ct)).Select(u => u.DisplayName).Should().Equal("Sotto_linea");
    }

    [Fact]
    public async Task SearchByDisplayName_AppliesTheLimitInNameOrder()
    {
        await SeedAsync(("c@example.com", "Utente C"), ("a@example.com", "Utente A"), ("b@example.com", "Utente B"));

        var result = await _sut!.SearchByDisplayNameAsync(Searcher, "utente", 2, Ct);

        result.Select(u => u.DisplayName).Should().Equal("Utente A", "Utente B");
    }

    [Fact]
    [Trait("Issue", "5374")]
    public async Task SearchByDisplayName_LeavesOutTheGeneratedNames_ButFindsOneWrittenWhole()
    {
        await SeedAsync(
            ("g1@example.com", "Player-1a2b3c4"),
            ("g2@example.com", "Player-0f0f0f0"),
            ("chosen@example.com", "Player Uno"),
            ("longer@example.com", "Player-1a2b3c4d"),
            ("upper@example.com", "Player-1A2B3C4"));

        // A partial match finds the names somebody chose, whatever they look like, and none that was generated.
        string[] chosen = ["Player Uno", "Player-1a2b3c4d", "Player-1A2B3C4"];
        (await NamesFoundAsync("Pl")).Should().BeEquivalentTo(chosen);
        (await NamesFoundAsync("player")).Should().BeEquivalentTo(chosen);
        (await NamesFoundAsync("-0f0f")).Should().BeEmpty();

        // A generated name written whole is found, whatever its case.
        (await NamesFoundAsync("Player-1a2b3c4")).Should().BeEquivalentTo("Player-1a2b3c4", "Player-1a2b3c4d", "Player-1A2B3C4");
        (await NamesFoundAsync("PLAYER-0F0F0F0")).Should().BeEquivalentTo("Player-0f0f0f0");
    }

    [Fact]
    [Trait("Issue", "5374")]
    public async Task SearchByDisplayName_LeavesOutTheAccountsThatAreNotActive()
    {
        await SeedAsync(("attiva@example.com", "Carla Attiva"));
        await SeedUserAsync("sospesa@example.com", "Carla Sospesa", u => u.Suspend("test"));
        await SeedUserAsync("bandita@example.com", "Carla Bandita", u => u.Ban("test"));
        // #5515: the inviter is a user, because users.InvitedByUserId has a key to users.
        var inviter = new User(
            id: Guid.NewGuid(),
            email: new Email("invitante@example.com"),
            displayName: "Invitante",
            passwordHash: PasswordHash.Create("UniqueT3stPwd!"),
            role: Role.Admin,
            tier: UserTier.Free);
        await _users!.AddAsync(inviter, Ct);
        var pending = User.CreatePending(
            new Email("attesa@example.com"), "Carla In Attesa", Role.User, UserTier.Free,
            invitedByUserId: inviter.Id, expiresAt: DateTime.UtcNow.AddDays(7), TimeProvider.System);
        pending.SetFindableByName(true); // #5447: left out for its status, not for the reach
        await _users!.AddAsync(pending, Ct);
        await _unitOfWork!.SaveChangesAsync(Ct);

        (await NamesFoundAsync("carla")).Should().Equal("Carla Attiva");
    }

    private async Task<List<string?>> NamesFoundAsync(string term) =>
        (await _sut!.SearchByDisplayNameAsync(Searcher, term, 10, Ct)).Select(u => u.DisplayName).ToList();

    private async Task SeedUserAsync(string email, string displayName, Action<User> change)
    {
        var user = new User(
            id: Guid.NewGuid(),
            email: new Email(email),
            displayName: displayName,
            passwordHash: PasswordHash.Create("UniqueT3stPwd!"),
            role: Role.User,
            tier: UserTier.Free);
        user.SetFindableByName(true);
        change(user);
        await _users!.AddAsync(user, Ct);
        await _unitOfWork!.SaveChangesAsync(Ct);
    }
}
