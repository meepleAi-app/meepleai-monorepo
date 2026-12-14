using Api.BoundedContexts.Administration.Application.Queries.GetTopUserContributors;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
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

    [Fact]
    public async Task TheCacheKey_IsNotTheOneWrittenBefore5333()
    {
        // An entry listing a hidden name must not be served.
        using var context = TestDbContextFactory.CreateInMemoryDbContext();
        var cache = new KeyRecordingHybridCache();

        await CreateHandler(context, cache).Handle(new GetTopUserContributorsQuery(), default);

        cache.Keys.Should().ContainSingle().Which.Should().NotBe("discover:topUserContributors");
    }

    private static GetTopUserContributorsQueryHandler CreateHandler(
        MeepleAiDbContext context, KeyRecordingHybridCache? cache = null) =>
        new(context, cache ?? new KeyRecordingHybridCache(), NullLogger<GetTopUserContributorsQueryHandler>.Instance);
}
