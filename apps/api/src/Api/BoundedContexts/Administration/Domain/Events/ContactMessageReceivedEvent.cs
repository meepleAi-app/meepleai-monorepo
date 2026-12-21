using Api.SharedKernel.Domain.Events;

namespace Api.BoundedContexts.Administration.Domain.Events;

/// <summary>
/// A message from the contact form was saved (#5266). The admins are notified from it.
/// </summary>
internal sealed class ContactMessageReceivedEvent : DomainEventBase
{
    public Guid ContactMessageId { get; }

    public ContactMessageReceivedEvent(Guid contactMessageId)
    {
        ContactMessageId = contactMessageId;
    }
}
