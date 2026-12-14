using Api.BoundedContexts.GameToolkit.Application.Queries.GetRecommendedToolkits;
using Api.BoundedContexts.GameToolkit.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.GameToolkit;
using Api.Services;
using Api.SharedKernel.Domain.Validation;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.GameToolkit.Application.Queries;

/// <summary>
/// #5333: <see cref="GetRecommendedToolkitsQueryHandler"/> names the authors of the toolkits it recommends to any
/// signed-in user, a stranger with invitation-only registration.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameToolkit")]
[Trait("Issue", "5333")]
public class GetRecommendedToolkitsQueryHandlerTests
{
    [Theory]
    [MemberData(nameof(AnotherUsersName.Names), MemberType = typeof(AnotherUsersName))]
    public async Task AuthorName_IsNeverTheirAddress(string name, bool shown)
    {
        using var context = TestDbContextFactory.CreateInMemoryDbContext();
        var authorId = Guid.NewGuid();
        context.Set<UserEntity>().Add(new UserEntity
        {
            Id = authorId,
            Email = AnotherUsersName.Email,
            DisplayName = name,
            Role = "user",
            CreatedAt = DateTime.UtcNow,
        });
        SeedPublishedToolkit(context, authorId);
        await context.SaveChangesAsync();

        var response = await CreateHandler(context).Handle(new GetRecommendedToolkitsQuery(), default);

        response.Items.Should().ContainSingle().Which.AuthorName.Should().Be(shown ? name : PlayerDisplayNames.Player);
        AnotherUsersName.ShouldShowOnlyAChosenName(response, name, shown);
    }

    [Fact]
    public async Task AuthorName_WhenTheAccountIsGone_IsTheNeutralName()
    {
        using var context = TestDbContextFactory.CreateInMemoryDbContext();
        SeedPublishedToolkit(context, Guid.NewGuid());
        await context.SaveChangesAsync();

        var response = await CreateHandler(context).Handle(new GetRecommendedToolkitsQuery(), default);

        response.Items.Should().ContainSingle().Which.AuthorName.Should().Be(PlayerDisplayNames.Player);
    }

    private static GetRecommendedToolkitsQueryHandler CreateHandler(MeepleAiDbContext context)
    {
        var cache = new Mock<IHybridCacheService>();
        cache
            .Setup(c => c.GetOrCreateAsync(
                It.IsAny<string>(),
                It.IsAny<Func<CancellationToken, Task<RecommendedToolkitsResponse>>>(),
                It.IsAny<string[]?>(),
                It.IsAny<TimeSpan?>(),
                It.IsAny<CancellationToken>()))
            .Returns<string, Func<CancellationToken, Task<RecommendedToolkitsResponse>>, string[]?, TimeSpan?, CancellationToken>(
                (_, factory, _, _, ct) => factory(ct));

        return new GetRecommendedToolkitsQueryHandler(
            context,
            cache.Object,
            NullLogger<GetRecommendedToolkitsQueryHandler>.Instance);
    }

    private static void SeedPublishedToolkit(MeepleAiDbContext context, Guid authorId)
    {
#pragma warning disable CS0618 // legacy Version assignment in test fixture for paired-write coverage
        context.GameToolkits.Add(new GameToolkitEntity
        {
            Id = Guid.NewGuid(),
            Name = "Test Toolkit",
            CreatedByUserId = authorId,
            Version = 1,
            VersionSemver = "0.1.0",
            IsPublished = true,
            TemplateStatus = (int)TemplateStatus.Approved,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        });
#pragma warning restore CS0618
    }
}
