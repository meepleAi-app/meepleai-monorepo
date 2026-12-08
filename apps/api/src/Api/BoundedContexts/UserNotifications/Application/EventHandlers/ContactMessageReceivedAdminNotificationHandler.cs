using Api.BoundedContexts.Administration.Domain.Events;
using Api.BoundedContexts.Administration.Domain.Repositories;
using Api.BoundedContexts.Administration.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.UserNotifications.Application.Constants;
using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.BoundedContexts.UserNotifications.Domain.ValueObjects;
using Api.Infrastructure;
using Api.SharedKernel.Application.EventHandlers;

using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.UserNotifications.Application.EventHandlers;

/// <summary>
/// #5266: tells every admin who can sign in that a message arrived from the public contact form, in-app
/// and by email, with a link to the read-only list.
/// </summary>
/// <remarks>
/// <para>
/// The notification carries the subject and nothing the sender wrote: no name, no address, no text. Its copies
/// live outside <c>contact_messages</c> (the <c>notifications</c> row, which is never deleted while unread, the
/// email queue, the admins' inboxes), so the 90 days the privacy notice promises would not hold for them; and
/// an anonymous sender could not put a message of their choice in front of every admin. The admin reads the
/// message in the list.
/// </para>
/// <para>
/// Not <c>IAlertingService</c>, the channel of the access requests: it drops every alert of the same kind
/// for an hour, and a second message in that hour would reach nobody. The dispatcher deduplicates by
/// (recipient, <see cref="SharedKernel.Domain.Events.DomainEventBase.EventId"/>), which survives the outbox
/// (#4841), so a second delivery of the same event notifies nobody twice.
/// </para>
/// </remarks>
internal sealed class ContactMessageReceivedAdminNotificationHandler
    : DomainEventHandlerBase<ContactMessageReceivedEvent>
{
    private static readonly Dictionary<string, string> SubjectLabels = new(StringComparer.Ordinal)
    {
        [ContactSubject.General] = "Domanda generale",
        [ContactSubject.Support] = "Supporto tecnico",
        [ContactSubject.Feedback] = "Feedback e suggerimenti",
        [ContactSubject.Partnership] = "Partnership e collaborazioni",
        [ContactSubject.Press] = "Stampa e media",
        [ContactSubject.Other] = "Altro",
    };

    private readonly INotificationDispatcher _dispatcher;
    private readonly IUserRepository _userRepository;
    private readonly IContactMessageRepository _contactMessages;

    public ContactMessageReceivedAdminNotificationHandler(
        MeepleAiDbContext dbContext,
        INotificationDispatcher dispatcher,
        IUserRepository userRepository,
        IContactMessageRepository contactMessages,
        ILogger<ContactMessageReceivedAdminNotificationHandler> logger)
        : base(dbContext, logger)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _contactMessages = contactMessages ?? throw new ArgumentNullException(nameof(contactMessages));
    }

    protected override async Task HandleEventAsync(
        ContactMessageReceivedEvent domainEvent, CancellationToken cancellationToken)
    {
        var message = await _contactMessages
            .GetByIdAsync(domainEvent.ContactMessageId, cancellationToken)
            .ConfigureAwait(false);
        if (message is null)
        {
            // Deleted before the event was delivered (retention): there is nothing left to point to.
            Logger.LogWarning(
                "Contact message {MessageId} not found: no admin notification", domainEvent.ContactMessageId);
            return;
        }

        // GetAdminUsersAsync scopes by role (admin and superadmin) only: an admin who cannot sign in would
        // get a notification no one reads.
        var admins = (await _userRepository.GetAdminUsersAsync(cancellationToken).ConfigureAwait(false))
            .Where(admin => admin.CanAuthenticate())
            .ToList();
        if (admins.Count == 0)
        {
            Logger.LogWarning(
                "No admin who can sign in to notify of contact message {MessageId}", message.Id);
            return;
        }

        var subject = SubjectLabels.GetValueOrDefault(message.Subject, message.Subject);
        var payload = new GenericPayload(
            "[Admin] Nuovo messaggio dal modulo contatti",
            $"È arrivato un messaggio dal modulo contatti, oggetto «{subject}». Lo trovi nella lista dei messaggi.");

        foreach (var admin in admins)
        {
            await _dispatcher.DispatchAsync(new NotificationMessage
            {
                Type = NotificationType.AdminContactMessageReceived,
                RecipientUserId = admin.Id,
                Payload = payload,
                DeepLinkPath = NotificationRoutes.AdminContactMessages,
                SourceEventId = domainEvent.EventId,
            }, cancellationToken).ConfigureAwait(false);
        }
    }
}
