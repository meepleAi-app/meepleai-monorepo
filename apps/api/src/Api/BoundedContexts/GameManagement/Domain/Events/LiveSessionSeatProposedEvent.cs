using Api.SharedKernel.Domain.Events;

namespace Api.BoundedContexts.GameManagement.Domain.Events;

/// <summary>
/// #5368: chi ha creato la partita ha proposto un posto a un account. Il posto resta un ospite finché l'account non
/// accetta; l'evento serve a dirglielo (<c>LiveSessionSeatProposedNotificationHandler</c>).
/// </summary>
internal sealed class LiveSessionSeatProposedEvent : DomainEventBase
{
    public Guid SessionId { get; }
    public Guid PlayerId { get; }
    public Guid ProposedUserId { get; }

    /// <summary>Il creatore della partita, che propone; <c>null</c> se il suo account è stato cancellato.</summary>
    public Guid? ProposedByUserId { get; }

    public string GameName { get; }

    public LiveSessionSeatProposedEvent(
        Guid sessionId,
        Guid playerId,
        Guid proposedUserId,
        Guid? proposedByUserId,
        string gameName)
    {
        SessionId = sessionId;
        PlayerId = playerId;
        ProposedUserId = proposedUserId;
        ProposedByUserId = proposedByUserId;
        GameName = gameName;
    }
}
