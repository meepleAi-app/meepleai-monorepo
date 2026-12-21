using Api.SharedKernel.Domain.Events;

namespace Api.BoundedContexts.Authentication.Domain.Events;

/// <summary>
/// #5449: someone with a session on the account asked to move it to <see cref="NewEmail"/>. Raised also when that
/// address belongs to another account and no confirmation is sent: the security log must see the attempt, the answer
/// to the user must not tell the two apart.
/// </summary>
/// <remarks>
/// It carries no token: the security log is read by people, and a link in it would work for whoever reads it. Like
/// every domain event, it reaches the log through <c>DomainEventAuditHandler</c> (as <see cref="EmailChangedEvent"/>
/// does for the confirmation).
/// </remarks>
internal sealed class EmailChangeRequestedEvent : DomainEventBase
{
    public Guid RequestId { get; }

    public Guid UserId { get; }

    /// <summary>The address the account was on, where the notice went.</summary>
    public string CurrentEmail { get; }

    /// <summary>The address asked for.</summary>
    public string NewEmail { get; }

    public EmailChangeRequestedEvent(Guid requestId, Guid userId, string currentEmail, string newEmail)
    {
        RequestId = requestId;
        UserId = userId;
        CurrentEmail = currentEmail;
        NewEmail = newEmail;
    }
}
