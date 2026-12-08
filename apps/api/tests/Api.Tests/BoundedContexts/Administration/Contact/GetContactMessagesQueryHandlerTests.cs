using Api.BoundedContexts.Administration.Application.Queries.Contact;
using Api.BoundedContexts.Administration.Domain.ValueObjects;
using Api.Infrastructure.Entities.Administration;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.Administration.Contact;

/// <summary>
/// #5266: the admin list shows the contact form messages most recent first, one page at a time.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Administration")]
public sealed class GetContactMessagesQueryHandlerTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ListsTheMessagesMostRecentFirst_OnePageAtATime_WithTheTotal()
    {
        await using var db = TestDbContextFactory.CreateInMemoryDbContext();
        db.ContactMessages.AddRange(
            Row("oldest", Now.AddDays(-3)),
            Row("newest", Now),
            Row("middle", Now.AddDays(-1)));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var handler = new GetContactMessagesQueryHandler(db);

        var first = await handler.Handle(new GetContactMessagesQuery(Page: 1, PageSize: 2), TestContext.Current.CancellationToken);
        var second = await handler.Handle(new GetContactMessagesQuery(Page: 2, PageSize: 2), TestContext.Current.CancellationToken);

        first.Items.Select(i => i.Message).Should().Equal("newest", "middle");
        second.Items.Select(i => i.Message).Should().Equal("oldest");
        first.TotalCount.Should().Be(3);
        first.Items[0].Name.Should().Be("Ada");
        first.Items[0].Email.Should().Be("ada@example.com");
        first.Items[0].Subject.Should().Be(ContactSubject.Support);
        first.Items[0].ReceivedAt.Should().Be(Now);
    }

    [Theory]
    [InlineData(0, 0, 1, 1)]
    [InlineData(-3, 500, 1, 100)]
    public async Task ClampsThePaging(int page, int pageSize, int expectedPage, int expectedPageSize)
    {
        await using var db = TestDbContextFactory.CreateInMemoryDbContext();
        var handler = new GetContactMessagesQueryHandler(db);

        var result = await handler.Handle(new GetContactMessagesQuery(page, pageSize), TestContext.Current.CancellationToken);

        result.Page.Should().Be(expectedPage);
        result.PageSize.Should().Be(expectedPageSize);
    }

    private static ContactMessageEntity Row(string message, DateTime receivedAt) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Ada",
        Email = "ada@example.com",
        Subject = ContactSubject.Support,
        Message = message,
        ReceivedAt = receivedAt,
    };
}
