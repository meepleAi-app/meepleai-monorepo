using Api.SharedKernel.Domain.Events;

namespace Api.BoundedContexts.Authentication.Domain.Events;

/// <summary>
/// #5449: the owner of the old address brought the account back to it, from the link of the notice, after the change
/// had been confirmed. The account itself raises <see cref="EmailChangedEvent"/> for the move; this one says why it
/// moved, and that every session was closed and every reset link voided with it.
/// </summary>
internal sealed class EmailChangeRevertedEvent : DomainEventBase
{
    public Guid RequestId { get; }

    public Guid UserId { get; }

    /// <summary>The address the account is back on.</summary>
    public string RestoredEmail { get; }

    /// <summary>The address the confirmed change had moved it to.</summary>
    public string AbandonedEmail { get; }

    public EmailChangeRevertedEvent(Guid requestId, Guid userId, string restoredEmail, string abandonedEmail)
    {
        RequestId = requestId;
        UserId = userId;
        RestoredEmail = restoredEmail;
        AbandonedEmail = abandonedEmail;
    }
}
