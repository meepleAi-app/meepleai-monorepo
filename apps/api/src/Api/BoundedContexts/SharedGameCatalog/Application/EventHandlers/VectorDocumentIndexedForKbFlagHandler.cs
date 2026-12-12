using Api.BoundedContexts.KnowledgeBase.Domain.Events;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using MediatR;

namespace Api.BoundedContexts.SharedGameCatalog.Application.EventHandlers;

/// <summary>
/// Listens to VectorDocumentIndexedEvent and maintains the denormalized <c>has_knowledge_base</c> column on
/// <c>shared_games</c>: a pure async projection inside the SharedGameCatalog bounded context. The event carries the
/// SharedGameId (S2 epic tech-debt revision, CR-I1).
/// </summary>
/// <remarks>
/// #5280: the handler set the flag to <c>true</c> for any indexed document and never back, so a user's private upload
/// on a catalog game made it «AI ready» for everyone. It now recomputes the flag from its source, in both directions,
/// through <see cref="ICatalogKbFlagProjection"/>, which also evicts the catalog caches that carry the flag (list,
/// rails, detail — ADR-062) when it changed, or when it stays up: the KB counts those caches show read the same rule
/// (#5288). Idempotent: an event that changes nothing writes nothing, and on a game with no public KB evicts nothing.
/// </remarks>
internal sealed class VectorDocumentIndexedForKbFlagHandler
    : INotificationHandler<VectorDocumentIndexedEvent>
{
    private readonly ICatalogKbFlagProjection _kbFlag;
    private readonly ILogger<VectorDocumentIndexedForKbFlagHandler> _logger;

    public VectorDocumentIndexedForKbFlagHandler(
        ICatalogKbFlagProjection kbFlag,
        ILogger<VectorDocumentIndexedForKbFlagHandler> logger)
    {
        _kbFlag = kbFlag ?? throw new ArgumentNullException(nameof(kbFlag));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task Handle(VectorDocumentIndexedEvent notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var sharedGameId = notification.SharedGameId;
        if (sharedGameId is null || sharedGameId == Guid.Empty)
        {
            _logger.LogDebug(
                "VectorDocumentIndexedEvent {DocumentId} has no SharedGameId, skipping KB flag update",
                notification.DocumentId);
            return;
        }

        var hasKnowledgeBase = await _kbFlag.RecomputeAsync(sharedGameId.Value, cancellationToken).ConfigureAwait(false);
        if (hasKnowledgeBase is { } value)
        {
            _logger.LogInformation(
                "HasKnowledgeBase of SharedGame {SharedGameId} recomputed to {HasKnowledgeBase} after VectorDocument {DocumentId} was indexed",
                sharedGameId.Value,
                value,
                notification.DocumentId);
        }
    }
}
