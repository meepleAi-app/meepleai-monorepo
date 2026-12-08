using Api.BoundedContexts.Administration.Domain.Entities;
using Api.BoundedContexts.Administration.Domain.Events;
using Api.BoundedContexts.Administration.Domain.Repositories;
using Api.BoundedContexts.Administration.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.UserNotifications.Application.EventHandlers;
using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.BoundedContexts.UserNotifications.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Tests.BoundedContexts.Authentication.TestHelpers;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using Role = Api.SharedKernel.Domain.ValueObjects.Role;

namespace Api.Tests.UserNotifications.Application.EventHandlers;

/// <summary>
/// #5266: every admin and superadmin who can sign in is told, in-app and by email, that a message arrived
/// from the contact form, with the sender, the subject, an excerpt and a link to the list.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "UserNotifications")]
public sealed class ContactMessageReceivedAdminNotificationHandlerTests : IAsyncLifetime
{
    private readonly Mock<INotificationDispatcher> _dispatcher = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IContactMessageRepository> _messages = new();
    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();
    private ContactMessageReceivedAdminNotificationHandler _sut = null!;

    private readonly Guid _adminId = Guid.NewGuid();
    private readonly Guid _superAdminId = Guid.NewGuid();
    private readonly Guid _suspendedAdminId = Guid.NewGuid();

    public ValueTask InitializeAsync()
    {
        _sut = new ContactMessageReceivedAdminNotificationHandler(
            _db, _dispatcher.Object, _users.Object, _messages.Object,
            NullLogger<ContactMessageReceivedAdminNotificationHandler>.Instance);

        var suspended = new UserBuilder().WithId(_suspendedAdminId).WithEmail("gone@example.com")
            .WithDisplayName("Gone").WithRole(Role.Admin).Build();
        suspended.Suspend("left");
        _users.Setup(r => r.GetAdminUsersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<User>
        {
            new UserBuilder().WithId(_adminId).WithEmail("admin@example.com").WithDisplayName("Admin").WithRole(Role.Admin).Build(),
            new UserBuilder().WithId(_superAdminId).WithEmail("super@example.com").WithDisplayName("Super").WithRole(Role.SuperAdmin).Build(),
            suspended,
        });
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _db.DisposeAsync();

    private ContactMessage Stored(string text)
    {
        var message = ContactMessage.Hydrate(
            Guid.NewGuid(), "Ada", "ada@example.com", ContactSubject.Support, text, DateTime.UtcNow);
        _messages.Setup(r => r.GetByIdAsync(message.Id, It.IsAny<CancellationToken>())).ReturnsAsync(message);
        return message;
    }

    [Fact]
    public async Task NotifiesEveryAdminWhoCanSignIn_WithSenderSubjectTextAndLink()
    {
        var message = Stored("Il PDF di Catan non si carica.");
        var evt = new ContactMessageReceivedEvent(message.Id);

        await _sut.Handle(evt, TestContext.Current.CancellationToken);

        foreach (var recipient in new[] { _adminId, _superAdminId })
        {
            _dispatcher.Verify(d => d.DispatchAsync(
                It.Is<NotificationMessage>(m =>
                    m.RecipientUserId == recipient
                    && m.Type == NotificationType.AdminContactMessageReceived
                    && m.SourceEventId == evt.EventId
                    && m.DeepLinkPath == "/admin/users/contact-messages"
                    && ((GenericPayload)m.Payload).Body.Contains("Ada")
                    && ((GenericPayload)m.Payload).Body.Contains("ada@example.com")
                    && ((GenericPayload)m.Payload).Body.Contains("Supporto tecnico")
                    && ((GenericPayload)m.Payload).Body.Contains("Il PDF di Catan non si carica.")),
                It.IsAny<CancellationToken>()), Times.Once);
        }

        _dispatcher.Verify(d => d.DispatchAsync(
            It.Is<NotificationMessage>(m => m.RecipientUserId == _suspendedAdminId),
            It.IsAny<CancellationToken>()), Times.Never, "a suspended admin cannot sign in to read it");
    }

    [Fact]
    public async Task QuotesOnlyAnExcerptOfALongMessage()
    {
        var text = new string('x', ContactMessageReceivedAdminNotificationHandler.ExcerptLength + 50);
        var message = Stored(text);

        await _sut.Handle(new ContactMessageReceivedEvent(message.Id), TestContext.Current.CancellationToken);

        _dispatcher.Verify(d => d.DispatchAsync(
            It.Is<NotificationMessage>(m =>
                ((GenericPayload)m.Payload).Body.Contains(new string('x', ContactMessageReceivedAdminNotificationHandler.ExcerptLength) + "…")
                && !((GenericPayload)m.Payload).Body.Contains(text)),
            It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task AMessageAlreadyDeleted_NotifiesNobody()
    {
        _messages.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ContactMessage?)null);

        await _sut.Handle(new ContactMessageReceivedEvent(Guid.NewGuid()), TestContext.Current.CancellationToken);

        _dispatcher.Verify(d => d.DispatchAsync(It.IsAny<NotificationMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void TheTypeRoundTripsThroughItsString()
    {
        NotificationType.FromString("admin_contact_message_received")
            .Should().Be(NotificationType.AdminContactMessageReceived);
    }
}
