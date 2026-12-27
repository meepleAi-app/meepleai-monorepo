using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Events;
using Api.BoundedContexts.UserNotifications.Application.EventHandlers;
using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.UserNotifications.Application.EventHandlers;

/// <summary>
/// #5515: a member answers a night whose organizer deleted the account. The event carries a null organizer, and the
/// handler tells nobody instead of sending a notification to no one, or to the empty guid.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "UserNotifications")]
[Trait("Issue", "5515")]
public sealed class GameNightRsvpReceivedNotificationHandlerTests
{
    private readonly Mock<INotificationDispatcher> _dispatcher = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly GameNightRsvpReceivedNotificationHandler _sut;

    public GameNightRsvpReceivedNotificationHandlerTests()
    {
        _sut = new GameNightRsvpReceivedNotificationHandler(
            _dispatcher.Object, _users.Object, NullLogger<GameNightRsvpReceivedNotificationHandler>.Instance);
    }

    [Fact]
    public async Task ANightWithAnOrganizer_TellsTheOrganizer()
    {
        var organizerId = Guid.NewGuid();
        var evt = new GameNightRsvpReceivedEvent(Guid.NewGuid(), Guid.NewGuid(), RsvpStatus.Accepted, organizerId);

        await _sut.Handle(evt, TestContext.Current.CancellationToken);

        _dispatcher.Verify(
            d => d.DispatchAsync(
                It.Is<NotificationMessage>(m => m.RecipientUserId == organizerId), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ANightWithoutAnOrganizer_TellsNobody()
    {
        var evt = new GameNightRsvpReceivedEvent(Guid.NewGuid(), Guid.NewGuid(), RsvpStatus.Accepted, organizerId: null);

        var act = () => _sut.Handle(evt, TestContext.Current.CancellationToken);

        await act.Should().NotThrowAsync();
        _dispatcher.Verify(d => d.DispatchAsync(It.IsAny<NotificationMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
