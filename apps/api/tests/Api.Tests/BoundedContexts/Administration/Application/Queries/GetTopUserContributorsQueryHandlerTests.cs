using Api.BoundedContexts.Administration.Application.Queries.GetTopUserContributors;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Services;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.Administration.Application.Queries;

/// <summary>
/// #5333: <see cref="GetTopUserContributorsQueryHandler"/> lists the users who uploaded the most to any signed-in
/// user, a stranger with invitation-only registration. A user whose name is not fit to show leaves the list, like
/// the catalog's leaderboard (#5323).
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Administration")]
[Trait("Issue", "5333")]
public class GetTopUserContributorsQueryHandlerTests
{
    [Theory]
    [MemberData(nameof(AnotherUsersName.Names), MemberType = typeof(AnotherUsersName))]
    public async Task AContributor_IsListedOnlyByAChosenName(string name, bool shown)
    {
        using var context = TestDbContextFactory.CreateInMemoryDbContext();
        var contributorId = SeedContributor(context, AnotherUsersName.Email, name, uploads: 2);
        var otherId = SeedContributor(context, "luca.neri@altrove.it", "Luca", uploads: 1);
        await context.SaveChangesAsync();

        var response = await CreateHandler(context).Handle(new GetTopUserContributorsQuery(), default);

        var expected = shown
            ? new[] { (contributorId, name), (otherId, "Luca") }
            : new[] { (otherId, "Luca") };
        response.Items.Select(i => (i.Id, i.DisplayName)).Should().Equal(expected);
        AnotherUsersName.ShouldShowOnlyAChosenName(response, name, shown);
    }

    private static Guid SeedContributor(MeepleAiDbContext context, string email, string name, int uploads)
    {
        var id = Guid.NewGuid();
        context.Set<UserEntity>().Add(new UserEntity
        {
            Id = id,
            Email = email,
            DisplayName = name,
            Role = "user",
            CreatedAt = DateTime.UtcNow,
        });
        for (var i = 0; i < uploads; i++)
        {
            context.PdfDocuments.Add(new PdfDocumentEntity
            {
                Id = Guid.NewGuid(),
                FileName = $"rules-{i}.pdf",
                FilePath = "/tmp/rules.pdf",
                UploadedByUserId = id,
            });
        }

        return id;
    }

    private static GetTopUserContributorsQueryHandler CreateHandler(MeepleAiDbContext context)
    {
        var cache = new Mock<IHybridCacheService>();
        cache
            .Setup(c => c.GetOrCreateAsync(
                It.IsAny<string>(),
                It.IsAny<Func<CancellationToken, Task<TopUserContributorsResponse>>>(),
                It.IsAny<string[]?>(),
                It.IsAny<TimeSpan?>(),
                It.IsAny<CancellationToken>()))
            .Returns<string, Func<CancellationToken, Task<TopUserContributorsResponse>>, string[]?, TimeSpan?, CancellationToken>(
                (_, factory, _, _, ct) => factory(ct));

        return new GetTopUserContributorsQueryHandler(
            context,
            cache.Object,
            NullLogger<GetTopUserContributorsQueryHandler>.Instance);
    }
}
