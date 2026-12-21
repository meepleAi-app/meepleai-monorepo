using Api.BoundedContexts.DocumentProcessing.Domain.Events;
using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.UserNotifications.Application.Constants;
using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.BoundedContexts.UserNotifications.Domain.ValueObjects;
using MediatR;

namespace Api.BoundedContexts.UserNotifications.Application.EventHandlers;

/// <summary>
/// Handles PDF document events to send multi-channel notifications via NotificationDispatcher.
/// Issue #4220: Multi-channel notification system for PDF pipeline.
/// </summary>
internal class PdfNotificationEventHandler :
    INotificationHandler<PdfStateChangedEvent>,
    INotificationHandler<PdfFailedEvent>,
    INotificationHandler<PdfRetryInitiatedEvent>
{
    private readonly INotificationDispatcher _dispatcher;
    private readonly IPdfDocumentRepository _pdfRepo;
    private readonly ILogger<PdfNotificationEventHandler> _logger;

    public PdfNotificationEventHandler(
        INotificationDispatcher dispatcher,
        IPdfDocumentRepository pdfRepo,
        ILogger<PdfNotificationEventHandler> logger)
    {
        _dispatcher = dispatcher;
        _pdfRepo = pdfRepo;
        _logger = logger;
    }

    public async Task Handle(PdfStateChangedEvent evt, CancellationToken cancellationToken)
    {
        if (evt.NewState != PdfProcessingState.Ready) return;
        // #5369: l'account di chi l'ha caricato è stato cancellato e il PDF è rimasto agli altri: nessuno da avvisare.
        if (evt.UploadedByUserId is not { } recipient) return;

        var pdfDoc = await _pdfRepo.GetByIdAsync(evt.PdfDocumentId, cancellationToken).ConfigureAwait(false);
        if (pdfDoc == null)
        {
            _logger.LogWarning("PDF {PdfId} not found for ready notification", evt.PdfDocumentId);
            return;
        }

        await _dispatcher.DispatchAsync(new NotificationMessage
        {
            Type = NotificationType.DocumentReady,
            RecipientUserId = recipient,
            Payload = new PdfProcessingPayload(
                evt.PdfDocumentId,
                pdfDoc.FileName.Value,
                "Ready"),
            DeepLinkPath = NotificationRoutes.Document(evt.PdfDocumentId),
            // Issue #1937 / CF-1: propagate event id for dispatcher dedup
            SourceEventId = evt.EventId
        }, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Dispatched PDF ready notification for user {UserId}", evt.UploadedByUserId);
    }

    public async Task Handle(PdfFailedEvent evt, CancellationToken cancellationToken)
    {
        // #4610: the user pressed «cancel», so they know. The event still happens (the aggregate raises it for
        // every transition to Failed, and other subscribers may want it); it is this notification that is skipped.
        if (evt.ErrorCategory == ErrorCategory.Cancelled)
        {
            _logger.LogDebug("PDF {PdfId} was cancelled by the user: no failure notification", evt.PdfDocumentId);
            return;
        }

        // #5369: l'account di chi l'ha caricato è stato cancellato e il PDF è rimasto agli altri: nessuno da avvisare.
        if (evt.UploadedByUserId is not { } recipient) return;

        var pdfDoc = await _pdfRepo.GetByIdAsync(evt.PdfDocumentId, cancellationToken).ConfigureAwait(false);
        if (pdfDoc == null)
        {
            _logger.LogWarning("PDF {PdfId} not found for failure notification", evt.PdfDocumentId);
            return;
        }

        await _dispatcher.DispatchAsync(new NotificationMessage
        {
            Type = NotificationType.DocumentProcessingFailed,
            RecipientUserId = recipient,
            Payload = new PdfProcessingPayload(
                evt.PdfDocumentId,
                pdfDoc.FileName.Value,
                $"Failed: {evt.ErrorMessage}"),
            DeepLinkPath = NotificationRoutes.Document(evt.PdfDocumentId),
            // Issue #1937 / CF-1: propagate event id for dispatcher dedup
            SourceEventId = evt.EventId
        }, cancellationToken).ConfigureAwait(false);

        _logger.LogWarning("Dispatched PDF failure notification for user {UserId}", evt.UploadedByUserId);
    }

    public async Task Handle(PdfRetryInitiatedEvent evt, CancellationToken cancellationToken)
    {
        // #5369: l'account di chi l'ha caricato è stato cancellato e il PDF è rimasto agli altri: nessuno da avvisare.
        if (evt.UploadedByUserId is not { } recipient) return;

        var pdfDoc = await _pdfRepo.GetByIdAsync(evt.PdfDocumentId, cancellationToken).ConfigureAwait(false);
        if (pdfDoc == null)
        {
            _logger.LogWarning("PDF {PdfId} not found for retry notification", evt.PdfDocumentId);
            return;
        }

        await _dispatcher.DispatchAsync(new NotificationMessage
        {
            Type = NotificationType.DocumentReady,
            RecipientUserId = recipient,
            Payload = new PdfProcessingPayload(
                evt.PdfDocumentId,
                pdfDoc.FileName.Value,
                $"Retry #{evt.RetryCount}"),
            DeepLinkPath = NotificationRoutes.Document(evt.PdfDocumentId),
            // Issue #1937 / CF-1: propagate event id for dispatcher dedup
            SourceEventId = evt.EventId
        }, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Dispatched PDF retry notification for user {UserId}", evt.UploadedByUserId);
    }
}
