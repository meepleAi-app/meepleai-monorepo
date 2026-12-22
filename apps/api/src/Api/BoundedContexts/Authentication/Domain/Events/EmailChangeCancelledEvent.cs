using Api.SharedKernel.Domain.Events;

namespace Api.BoundedContexts.Authentication.Domain.Events;

/// <summary>
/// #5449: the owner of <see cref="CurrentEmail"/> stopped a change that was still waiting, from the link of the notice.
/// One per request stopped. A request voided by a later one of the same user raises nothing: that is the user asking
/// again, not the owner of the address saying no.
/// </summary>
internal sealed class EmailChangeCancelledEvent : DomainEventBase
{
    public Guid RequestId { get; }

    public Guid UserId { get; }

    /// <summary>The address the account stays on.</summary>
    public string CurrentEmail { get; }

    /// <summary>The address that was asked for, and is not taken.</summary>
    public string NewEmail { get; }

    public EmailChangeCancelledEvent(Guid requestId, Guid userId, string currentEmail, string newEmail)
    {
        RequestId = requestId;
        UserId = userId;
        CurrentEmail = currentEmail;
        NewEmail = newEmail;
    }
}
