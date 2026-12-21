using Api.BoundedContexts.GameManagement.Application.EventHandlers;
using Api.BoundedContexts.GameManagement.Domain.Events;
using Api.BoundedContexts.UserNotifications.Domain.Aggregates;
using Api.BoundedContexts.UserNotifications.Domain.Repositories;
using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.EventHandlers;

/// <summary>
/// #5397 (#5286: no purchase offers, anywhere): the notice of a session closed for the quota says what to do and
/// offers no plan. Nothing reaches this handler today; this test is what keeps the text honest.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
public sealed class GameSessionTerminatedEventHandlerTests : IDisposable
{
    private readonly MeepleAiDbContext _dbContext = TestDbContextFactory.CreateInMemoryDbContext();
    private readonly Mock<INotificationRepository> _notifications = new();
    private readonly List<Notification> _saved = new();
    private readonly GameSessionTerminatedEventHandler _handler;

    public GameSessionTerminatedEventHandlerTests()
    {
        _notifications
            .Setup(r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((n, _) => _saved.Add(n))
            .ReturnsAsync(true);
        _handler = new GameSessionTerminatedEventHandler(
            _dbContext, NullLogger<GameSessionTerminatedEventHandler>.Instance, _notifications.Object);
    }

    public void Dispose() => _dbContext.Dispose();

    [Fact]
    [Trait("Issue", "5397")]
    public async Task ASessionClosedForTheQuota_IsNotifiedWithoutAnOffer()
    {
        await _handler.Handle(
            new GameSessionTerminatedEvent(Guid.NewGuid(), Guid.NewGuid(), "QuotaExceeded", DateTime.UtcNow),
            CancellationToken.None);

        var notice = _saved.Should().ContainSingle().Subject;
        notice.Message.Should().Contain("Complete or abandon existing sessions");
        notice.Message.Should().NotContainEquivalentOf("upgrade")
            .And.NotContainEquivalentOf("subscription");
    }
}
