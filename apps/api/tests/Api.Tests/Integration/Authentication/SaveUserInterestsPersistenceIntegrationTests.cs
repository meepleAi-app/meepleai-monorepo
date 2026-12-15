using Api.BoundedContexts.Authentication.Application.Commands;
using Api.BoundedContexts.Authentication.Application.Commands.UserProfile;
using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.SharedKernel.Domain.ValueObjects;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Api.Tests.Integration.Authentication;

/// <summary>
/// #5385 — the interests chosen at onboarding reach <c>users."Interests"</c> and come back. Before, the handler set them on
/// the aggregate and saved, but <c>UserRepository.UpdateAsync</c> did not copy them to the row and <c>MapToDomain</c> did not
/// read them: they were lost without an error. Each step runs the real handler in a scope of its own, and the reread is
/// made from a fresh context, on Postgres: a fake repository, or a reread from the same tracker, would show the list the
/// handler set and hide the bug.
/// </summary>
/// <remarks>
/// The second trap: if only the write were fixed, every other update of the user (preferences, profile, role…) would load
/// a user without interests and write NULL over the saved ones. <see cref="AnotherUpdateOfTheUser_KeepsTheInterests"/>
/// runs one in between.
/// </remarks>
[Collection("Integration-GroupB")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5385")]
public sealed class SaveUserInterestsPersistenceIntegrationTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private string _databaseName = string.Empty;
    private ServiceProvider? _serviceProvider;
    private readonly Guid _userId = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public SaveUserInterestsPersistenceIntegrationTests(SharedTestcontainersFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_interests5385_{Guid.NewGuid():N}";
        var connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);
        var services = IntegrationServiceCollectionBuilder.CreateBase(connectionString);
        services.AddScoped<IUserRepository, UserRepository>();
        _serviceProvider = services.BuildServiceProvider();

        await using var scope = _serviceProvider.CreateAsyncScope();
        await TestMigrationHelper.MigrateWithRetryAsync(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>(), Ct);
        var repository = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        await repository.AddAsync(
            new User(_userId, new Email($"{_userId:N}@example.com"), "Marta", PasswordHash.Create("UniqueT3stPwd!"), Role.User),
            Ct);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_serviceProvider is not null)
            await _serviceProvider.DisposeAsync();
        try { await _fixture.DropIsolatedDatabaseAsync(_databaseName); }
        catch { /* ignore cleanup errors */ }
    }

    [Fact]
    public async Task SavedInterests_AreInTheRow_AndOnTheUserReadAgain()
    {
        await SaveInterestsAsync("strategy", "dice");

        (await ReadColumnAsync()).Should().Equal("strategy", "dice");
        (await ReadThroughTheRepositoryAsync()).Should().Equal("strategy", "dice");
    }

    [Fact]
    public async Task AnotherUpdateOfTheUser_KeepsTheInterests()
    {
        await SaveInterestsAsync("strategy", "dice");

        await RunInScopeAsync(async services =>
        {
            var handler = new UpdatePreferencesCommandHandler(
                services.GetRequiredService<IUserRepository>(), services.GetRequiredService<IUnitOfWork>());
            await handler.Handle(new UpdatePreferencesCommand { UserId = _userId, Language = "it" }, Ct);
        });

        (await ReadColumnAsync()).Should().Equal(["strategy", "dice"], "an update of the preferences does not touch the interests");
        await RunInScopeAsync(async services =>
        {
            var language = await services.GetRequiredService<MeepleAiDbContext>().Users.AsNoTracking()
                .Where(u => u.Id == _userId).Select(u => u.Language).SingleAsync(Ct);
            language.Should().Be("it", "the preferences update must have been saved, or the test proves nothing");
        });
    }

    [Fact]
    public async Task SavingAgain_ReplacesTheList()
    {
        await SaveInterestsAsync("strategy", "dice");
        await SaveInterestsAsync("party");

        (await ReadColumnAsync()).Should().Equal("party");
    }

    [Fact]
    public async Task AUserAddedWithInterests_KeepsThem()
    {
        // No handler does it today, but AddAsync writes every field of the user: the interests too.
        var id = Guid.NewGuid();
        var user = new User(id, new Email($"{id:N}@example.com"), "Luca", PasswordHash.Create("UniqueT3stPwd!"), Role.User);
        user.UpdateInterests(["family", "party"]);
        await RunInScopeAsync(async services =>
        {
            await services.GetRequiredService<IUserRepository>().AddAsync(user, Ct);
            await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(Ct);
        });

        (await ReadColumnAsync(id)).Should().Equal("family", "party");
    }

    private Task SaveInterestsAsync(params string[] interests) =>
        RunInScopeAsync(services => new SaveUserInterestsCommandHandler(
                services.GetRequiredService<IUserRepository>(),
                services.GetRequiredService<IUnitOfWork>(),
                NullLogger<SaveUserInterestsCommandHandler>.Instance)
            .Handle(new SaveUserInterestsCommand(_userId, [.. interests]), Ct));

    private Task<List<string>?> ReadColumnAsync() => ReadColumnAsync(_userId);

    private async Task<List<string>?> ReadColumnAsync(Guid userId)
    {
        List<string>? interests = null;
        await RunInScopeAsync(async services =>
            interests = await services.GetRequiredService<MeepleAiDbContext>().Users.AsNoTracking()
                .Where(u => u.Id == userId).Select(u => u.Interests).SingleAsync(Ct));
        return interests;
    }

    private async Task<IReadOnlyList<string>?> ReadThroughTheRepositoryAsync()
    {
        IReadOnlyList<string>? interests = null;
        await RunInScopeAsync(async services =>
            interests = (await services.GetRequiredService<IUserRepository>().GetByIdAsync(_userId, Ct))!.Interests);
        return interests;
    }

    private async Task RunInScopeAsync(Func<IServiceProvider, Task> action)
    {
        await using var scope = _serviceProvider!.CreateAsyncScope();
        await action(scope.ServiceProvider);
    }
}
