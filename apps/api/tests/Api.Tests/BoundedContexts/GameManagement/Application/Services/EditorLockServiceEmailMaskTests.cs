using Api.BoundedContexts.GameManagement.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Services;

/// <summary>
/// #5374: the editor lock names whoever holds it to another editor by a masked address that hides the domain. Its
/// private mask moved into <c>DataMasking.MaskEmailForDisplay</c>, which the user search and the regulars use too;
/// these tests hold what the lock shows to what it showed before.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5374")]
public sealed class EditorLockServiceEmailMaskTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EditorLockService NewService() => new(
        new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
        NullLogger<EditorLockService>.Instance,
        TimeProvider.System);

    [Fact]
    public async Task ALockHeldByAnother_NamesTheHolderWithoutTheDomain()
    {
        var service = NewService();
        var gameId = Guid.NewGuid();
        await service.AcquireLockAsync(gameId, Guid.NewGuid(), "john.doe@example.com", Ct);

        var refused = await service.AcquireLockAsync(gameId, Guid.NewGuid(), "anna@altrove.it", Ct);

        refused.Success.Should().BeFalse();
        refused.LockStatus.LockedByUserEmail.Should().Be("j***@e***.com");
        refused.Message.Should().Contain("j***@e***.com").And.NotContain("example").And.NotContain("john.doe");
    }

    [Fact]
    public async Task ALockWithoutAnAddress_NamesAnUnknownUser()
    {
        var service = NewService();
        var gameId = Guid.NewGuid();
        await service.AcquireLockAsync(gameId, Guid.NewGuid(), string.Empty, Ct);

        var refused = await service.AcquireLockAsync(gameId, Guid.NewGuid(), "anna@altrove.it", Ct);

        refused.LockStatus.LockedByUserEmail.Should().Be("Unknown user");
    }
}
