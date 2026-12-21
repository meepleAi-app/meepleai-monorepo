using Api.BoundedContexts.UserNotifications.Application.Constants;
using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.BoundedContexts.UserNotifications.Domain.ValueObjects;
using Api.SharedKernel.Application.IntegrationEvents;
using MediatR;

namespace Api.BoundedContexts.UserNotifications.Application.EventHandlers;

/// <summary>
/// Handles VectorDocumentReadyIntegrationEvent to send multi-channel notifications
/// when a user's PDF knowledge base is indexed and ready.
/// Issue #5237: Decoupled from KnowledgeBase - notifications handled via NotificationDispatcher.
/// </summary>
internal sealed class VectorDocumentReadyNotificationHandler
    : INotificationHandler<VectorDocumentReadyIntegrationEvent>
{
    private readonly INotificationDispatcher _dispatcher;
    private readonly ILogger<VectorDocumentReadyNotificationHandler> _logger;

    public VectorDocumentReadyNotificationHandler(
        INotificationDispatcher dispatcher,
        ILogger<VectorDocumentReadyNotificationHandler> logger)
    {
        _dispatcher = dispatcher;
        _logger = logger;
    }

    public async Task Handle(
        VectorDocumentReadyIntegrationEvent evt,
        CancellationToken cancellationToken)
    {
        // #5369: l'account di chi l'ha caricato è stato cancellato e il PDF è rimasto agli altri: nessuno da avvisare.
        if (evt.UploadedByUserId is not { } userId)
        {
            return;
        }

        var fileName = evt.FileName;
        // #4244: a private game has its own page; `/library/{id}` resolves catalogue games only.
        var agentLink = evt.PrivateGameId is { } privateGameId
            ? NotificationRoutes.PrivateGame(privateGameId)
            : NotificationRoutes.LibraryGameChat(evt.GameId);
        var chunkCount = evt.ChunkCount;

        await _dispatcher.DispatchAsync(new NotificationMessage
        {
            Type = NotificationType.DocumentReady,
            RecipientUserId = userId,
            Payload = new PdfProcessingPayload(
                Guid.Empty,
                fileName,
                $"Indexed ({chunkCount} chunks)"),
            DeepLinkPath = agentLink,
            // Issue #1937 / CF-1: propagate event id for dispatcher dedup
            SourceEventId = evt.EventId
        }, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Dispatched KB ready notification for user {UserId}, game {GameId}, chunks: {ChunkCount}",
            userId,
            evt.GameId,
            chunkCount);
    }
}
