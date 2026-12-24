using Api.SharedKernel.Domain.Events;

namespace Api.BoundedContexts.GameManagement.Domain.Events;

/// <summary>
/// Domain event raised when a score cell of a live game session is emptied: the undo of a write that had
/// filled an empty cell (#4728). It names the cell and carries no value, because the cell has none.
/// </summary>
internal sealed class LiveSessionScoreRemovedEvent : DomainEventBase
{
    public Guid SessionId { get; }
    public Guid PlayerId { get; }
    public int Round { get; }
    public string Dimension { get; }

    public LiveSessionScoreRemovedEvent(
        Guid sessionId,
        Guid playerId,
        int round,
        string dimension)
    {
        SessionId = sessionId;
        PlayerId = playerId;
        Round = round;
        Dimension = dimension;
    }
}
