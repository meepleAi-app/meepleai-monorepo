using Api.SharedKernel.Domain.Events;

namespace Api.BoundedContexts.GameManagement.Domain.Events;

/// <summary>
/// #5368: l'account a cui era stato proposto un posto ha accettato. Il posto ora è suo, col nome del suo profilo.
/// </summary>
internal sealed class LiveSessionSeatLinkedEvent : DomainEventBase
{
    public Guid SessionId { get; }
    public Guid PlayerId { get; }
    public Guid UserId { get; }
    public string DisplayName { get; }

    public LiveSessionSeatLinkedEvent(Guid sessionId, Guid playerId, Guid userId, string displayName)
    {
        SessionId = sessionId;
        PlayerId = playerId;
        UserId = userId;
        DisplayName = displayName;
    }
}
