using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.BoundedContexts.UserNotifications.Domain.Aggregates;
using Api.BoundedContexts.UserNotifications.Domain.Repositories;
using Api.BoundedContexts.UserNotifications.Domain.ValueObjects;
using Api.BoundedContexts.UserNotifications.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Api.BoundedContexts.UserNotifications.Infrastructure.Services;

/// <summary>
/// Dispatches notifications to multiple channels: in-app, email queue, Slack DM, Slack team.
/// Creates in-app notification synchronously and enqueues async channel deliveries.
/// Best-effort: channel failures are logged but do not propagate.
/// </summary>
internal sealed class NotificationDispatcher : INotificationDispatcher
{
    private readonly INotificationRepository _notificationRepository;
    private readonly INotificationQueueRepository _notificationQueueRepository;
    private readonly INotificationPreferencesRepository _preferencesRepository;
    private readonly ISlackConnectionRepository _slackConnectionRepository;
    private readonly SlackNotificationConfiguration _slackConfig;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<NotificationDispatcher> _logger;

    public NotificationDispatcher(
        INotificationRepository notificationRepository,
        INotificationQueueRepository notificationQueueRepository,
        INotificationPreferencesRepository preferencesRepository,
        ISlackConnectionRepository slackConnectionRepository,
        IOptions<SlackNotificationConfiguration> slackConfig,
        TimeProvider timeProvider,
        ILogger<NotificationDispatcher> logger)
    {
        _notificationRepository = notificationRepository ?? throw new ArgumentNullException(nameof(notificationRepository));
        _notificationQueueRepository = notificationQueueRepository ?? throw new ArgumentNullException(nameof(notificationQueueRepository));
        _preferencesRepository = preferencesRepository ?? throw new ArgumentNullException(nameof(preferencesRepository));
        _slackConnectionRepository = slackConnectionRepository ?? throw new ArgumentNullException(nameof(slackConnectionRepository));
        _slackConfig = slackConfig?.Value ?? throw new ArgumentNullException(nameof(slackConfig));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task DispatchAsync(NotificationMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        // #5515: notifications.user_id e notification_queue_items.recipient_user_id hanno una chiave CASCADE verso
        // users, e i gestori che chiamano qui prendono il destinatario da un evento salvato prima: l'account può non
        // esserci più. Lo si salta prima di leggere preferenze e collegamenti Slack, e prima di mettere in coda una
        // consegna. Se se ne va dopo questo controllo, AddAndCommitAsync lo riconosce dal 23503 e risponde false.
        if (await _notificationRepository.IsRecipientGoneAsync(message.RecipientUserId, ct).ConfigureAwait(false))
        {
            _logger.LogInformation(
                "Skipping notification dispatch: recipient {UserId} is not a user, type={Type}, sourceEventId={SourceEventId} (#5515)",
                message.RecipientUserId, message.Type, message.SourceEventId);
            return;
        }

        // Issue #1937 / CF-1: short-circuit if a Notification already exists for the same
        // (recipient, source domain event) pair. Guards against duplicate notifications when the
        // calling event handler is re-dispatched (rolled-back outer tx in #1535, MediatR transient
        // retry, hand-replay). Per-user scoping preserves legitimate fan-out from a single event
        // (e.g. notify-all-admins): each admin gets their own Notification row, all sharing the
        // same SourceEventId but distinct (user_id, source_event_id) UNIQUE pairs. When SourceEventId
        // is null the dispatcher falls back to legacy behavior (no dedup) — used by hand-triggered
        // admin notifications without an originating domain event.
        if (message.SourceEventId is Guid sourceEventId)
        {
            if (await _notificationRepository.ExistsBySourceEventIdAsync(message.RecipientUserId, sourceEventId, ct).ConfigureAwait(false))
            {
                _logger.LogInformation(
                    "Skipping duplicate notification dispatch: user={UserId}, type={Type}, sourceEventId={SourceEventId} (already dispatched)",
                    message.RecipientUserId, message.Type, sourceEventId);
                return;
            }
        }

        var correlationId = Guid.NewGuid();

        // 1. Always create in-app notification
        var metadataJson = message.Metadata is not null
            ? System.Text.Json.JsonSerializer.Serialize(message.Metadata)
            : null;

        var notification = new Notification(
            id: Guid.NewGuid(),
            userId: message.RecipientUserId,
            type: message.Type,
            severity: ResolveSeverity(message.Type),
            title: ResolveTitle(message.Type),
            message: NotificationPayloadText.Of(message.Payload),
            link: message.DeepLinkPath,
            metadata: metadataJson,
            correlationId: correlationId,
            sourceEventId: message.SourceEventId);

        // 2. Resolve user preferences (default if none configured)
        var queueItems = new List<NotificationQueueItem>();

        NotificationPreferences? preferences = null;
        try
        {
            preferences = await _preferencesRepository.GetByUserIdAsync(message.RecipientUserId, ct).ConfigureAwait(false);
        }
#pragma warning disable CA1031
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load notification preferences for user {UserId}, skipping channel dispatch", message.RecipientUserId);
        }
#pragma warning restore CA1031

        // ADR-076 / #2995 quiet hours: when the user is inside their configured window, suppress the
        // time-sensitive channels (email + Slack DM). The in-app notification row is always created
        // above; the config-driven Slack TEAM broadcast (step 5) is not user-scoped so it is not gated;
        // push is delegated to device DND. MVP is suppression-only (not deferral) per ADR-076.
        var inQuietHours = preferences?.IsQuietHoursActive(_timeProvider.GetUtcNow()) ?? false;
        if (inQuietHours)
        {
            _logger.LogDebug(
                "Quiet hours active for user {UserId}; suppressing email + Slack DM channels (in-app preserved)",
                message.RecipientUserId);
        }

        // 3. Check Email channel
        try
        {
            if (!inQuietHours && !IsInAppOnly(message.Type)
                && (preferences == null || IsEmailEnabledForType(preferences, message.Type)))
            {
                var emailItem = NotificationQueueItem.Create(
                    channelType: NotificationChannelType.Email,
                    recipientUserId: message.RecipientUserId,
                    notificationType: message.Type,
                    payload: message.Payload,
                    correlationId: correlationId,
                    deepLinkPath: message.DeepLinkPath,
                    sourceEventId: message.SourceEventId);

                queueItems.Add(emailItem);

                _logger.LogDebug("Enqueuing email notification for user {UserId}, type={Type}", message.RecipientUserId, message.Type);
            }
        }
#pragma warning disable CA1031
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve email channel for user {UserId}", message.RecipientUserId);
        }
#pragma warning restore CA1031

        // 4. Check Slack DM channel
        try
        {
            if (!inQuietHours && !IsInAppOnly(message.Type)
                && preferences is { SlackEnabled: true } && IsSlackEnabledForType(preferences, message.Type))
            {
                var slackConnection = await _slackConnectionRepository.GetActiveByUserIdAsync(message.RecipientUserId, ct).ConfigureAwait(false);
                if (slackConnection is { IsActive: true })
                {
                    var slackItem = NotificationQueueItem.Create(
                        channelType: NotificationChannelType.SlackUser,
                        recipientUserId: message.RecipientUserId,
                        notificationType: message.Type,
                        payload: message.Payload,
                        slackChannelTarget: slackConnection.DmChannelId,
                        slackTeamId: slackConnection.SlackTeamId,
                        correlationId: correlationId,
                        deepLinkPath: message.DeepLinkPath,
                        sourceEventId: message.SourceEventId);

                    queueItems.Add(slackItem);

                    _logger.LogDebug(
                        "Enqueuing Slack DM notification for user {UserId}, team={TeamId}, channel={ChannelId}",
                        message.RecipientUserId, slackConnection.SlackTeamId, slackConnection.DmChannelId);
                }
            }
        }
#pragma warning disable CA1031
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve Slack DM channel for user {UserId}", message.RecipientUserId);
        }
#pragma warning restore CA1031

        // 5. Check Slack team channels from configuration
        try
        {
            var notificationTypeValue = message.Type.ToString();
            foreach (var (teamId, settings) in _slackConfig.TeamChannels)
            {
                if (settings.Types.Contains(notificationTypeValue, StringComparer.OrdinalIgnoreCase))
                {
                    var teamItem = NotificationQueueItem.Create(
                        channelType: NotificationChannelType.SlackTeam,
                        recipientUserId: null,
                        notificationType: message.Type,
                        payload: message.Payload,
                        slackChannelTarget: settings.WebhookUrl,
                        slackTeamId: teamId,
                        correlationId: correlationId,
                        deepLinkPath: message.DeepLinkPath,
                        sourceEventId: message.SourceEventId);

                    queueItems.Add(teamItem);

                    _logger.LogDebug(
                        "Enqueuing Slack team notification for team={TeamId}, channel={Channel}, type={Type}",
                        teamId, settings.Channel, message.Type);
                }
            }
        }
#pragma warning disable CA1031
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve Slack team channels for notification type {Type}", message.Type);
        }
#pragma warning restore CA1031

        // 6. Stage the channel deliveries BEFORE committing the in-app row, so that one SaveChangesAsync
        // persists the row that carries SourceEventId (the dedup marker) together with its deliveries.
        // #4841: they used to be staged after the commit, and no caller saves afterwards, so a redelivery
        // of the same event (Hybrid: inline first, then the outbox) found the marker and skipped, while
        // the deliveries were still unsaved on the first caller's context.
        if (queueItems.Count > 0)
        {
            await _notificationQueueRepository.AddRangeAsync(queueItems, ct).ConfigureAwait(false);
        }

        // Issue #2383 / ADR-068/072 follow-up: route the in-app insert through
        // an atomic add-and-commit so the Postgres 23505 unique_violation that
        // surfaces when ExistsBySourceEventIdAsync false-negatives under
        // concurrent dispatch is caught at the repository boundary (mirrors
        // LedgerEntryRepository.AddAndCommitAsync, CF-2 #1938). 10 of 25
        // INotificationHandler implementations have no catch-all, so a
        // bubbling DbUpdateException would surface as an unhandled exception
        // in the MediatR pipeline.
        bool committed;
        try
        {
            committed = await _notificationRepository.AddAndCommitAsync(notification, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The failed save took the staged deliveries down with the in-app row (the repository detaches
            // the row itself): drop them too, so a later save of this context does not persist deliveries
            // for a notification that does not exist.
            _notificationQueueRepository.DiscardUnsavedAdditions();
            throw;
        }

        if (!committed)
        {
            // The refused save took the staged deliveries down with the in-app row; they must not be
            // picked up by a later save of this context. Either the notification belongs to a concurrent
            // caller (race-window dedup), or the recipient's account went after the check above (#5515):
            // the repository has logged which one.
            _notificationQueueRepository.DiscardUnsavedAdditions();

            _logger.LogInformation(
                "Skipping channel dispatch: in-app row not saved (race-window dedup or recipient deleted meanwhile), user={UserId}, type={Type}, sourceEventId={SourceEventId}",
                message.RecipientUserId, message.Type, message.SourceEventId);
            return;
        }

        _logger.LogInformation(
            "Created in-app notification {NotificationId} for user {UserId}, type={Type}, correlationId={CorrelationId}",
            notification.Id, message.RecipientUserId, message.Type, correlationId);

        if (queueItems.Count > 0)
        {
            _logger.LogInformation(
                "Enqueued {Count} channel notification(s) for user {UserId}, correlationId={CorrelationId}",
                queueItems.Count, message.RecipientUserId, correlationId);
        }
    }

    /// <summary>
    /// Maps notification type to display severity.
    /// </summary>
    private static NotificationSeverity ResolveSeverity(NotificationType type)
    {
        if (type == NotificationType.DocumentProcessingFailed
            || type == NotificationType.AdminSystemHealthAlert
            || type == NotificationType.AdminOpenRouterThresholdAlert)
            return NotificationSeverity.Error;

        if (type == NotificationType.SessionTerminated
            || type == NotificationType.AdminReviewLockExpiring
            || type == NotificationType.AdminStaleShareRequests
            || type == NotificationType.RateLimitReached
            || type == NotificationType.SlackConnectionRevoked
            || type == NotificationType.MechanicAnalysisRejected
            || type == NotificationType.AdminMechanicCardSuppressed
            || type == NotificationType.AgentCreationFailed)
            return NotificationSeverity.Warning;

        if (type == NotificationType.DocumentReady
            || type == NotificationType.RuleSpecGenerated
            || type == NotificationType.BadgeEarned
            || type == NotificationType.AgentReady
            || type == NotificationType.GdprDataExportReady
            || type == NotificationType.MechanicAnalysisReady)
            return NotificationSeverity.Success;

        return NotificationSeverity.Info;
    }

    /// <summary>
    /// Returns a human-readable title for the notification type.
    /// </summary>
    private static string ResolveTitle(NotificationType type)
    {
        if (type == NotificationType.DocumentReady) return "Documento pronto";
        if (type == NotificationType.RuleSpecGenerated) return "Specifiche generate";
        if (type == NotificationType.DocumentProcessingFailed) return "Elaborazione fallita";
        if (type == NotificationType.ShareRequestCreated) return "Nuova Share Request";
        if (type == NotificationType.ShareRequestApproved) return "Share Request approvata";
        if (type == NotificationType.ShareRequestRejected) return "Share Request rifiutata";
        if (type == NotificationType.ShareRequestChangesRequested) return "Modifiche richieste";
        if (type == NotificationType.BadgeEarned) return "Badge ottenuto";
        if (type == NotificationType.GameNightInvitation) return "Invito Serata";
        if (type == NotificationType.GameNightRsvpReceived) return "RSVP ricevuto";
        if (type == NotificationType.GameNightReminder) return "Promemoria Serata";
        if (type == NotificationType.GameNightCancelled) return "Serata annullata";
        if (type == NotificationType.LiveSessionSeatProposed) return "Ti hanno proposto un posto";
        if (type == NotificationType.AgentReady) return "Agente pronto";
        if (type == NotificationType.AgentCreationFailed) return "Creazione agent fallita";
        if (type == NotificationType.LoanReminder) return "Promemoria prestito";
        if (type == NotificationType.RateLimitApproaching) return "Quota in avvicinamento";
        if (type == NotificationType.RateLimitReached) return "Quota raggiunta";
        if (type == NotificationType.SessionTerminated) return "Sessione terminata";
        if (type == NotificationType.GdprDataExportReady) return "Export dati pronto";
        if (type == NotificationType.GdprAccountDeleted) return "Account eliminato";
        if (type == NotificationType.GdprAiConsentUpdated) return "Consenso AI aggiornato";
        if (type == NotificationType.SlackConnectionRevoked) return "Slack disconnesso";
        if (type == NotificationType.MechanicAnalysisReady) return "Analisi meccaniche pronta";
        if (type == NotificationType.MechanicAnalysisRejected) return "Analisi meccaniche rifiutata";

        // Admin types
        if (type == NotificationType.AdminNewShareRequest) return "[Admin] Nuova Share Request";
        if (type == NotificationType.AdminStaleShareRequests) return "[Admin] Share Request in attesa";
        if (type == NotificationType.AdminReviewLockExpiring) return "[Admin] Lock revisione in scadenza";
        if (type == NotificationType.AdminSharedGameSubmitted) return "[Admin] Gioco condiviso inviato";
        if (type == NotificationType.AdminOpenRouterThresholdAlert) return "[Admin] Soglia OpenRouter";
        if (type == NotificationType.AdminOpenRouterDailySummary) return "[Admin] Digest giornaliero";
        if (type == NotificationType.AdminSystemHealthAlert) return "[Admin] Alerta sistema";
        if (type == NotificationType.AdminModelStatusChanged) return "[Admin] Stato modello cambiato";
        if (type == NotificationType.AdminAccessRequestCreated) return "[Admin] Nuova richiesta accesso";
        if (type == NotificationType.AdminManualNotification) return "[Admin] Notifica manuale";
        if (type == NotificationType.AdminPdfProcessingStarted) return "[Admin] Elaborazione PDF avviata";
        if (type == NotificationType.AdminMechanicCardSuppressed) return "[Admin] Scheda Meccanica Soppressa";
        if (type == NotificationType.AdminContactMessageReceived) return "[Admin] Nuovo messaggio dal modulo contatti";

        return "Notifica MeepleAI";
    }

    /// <summary>
    /// #5368: types that never leave the app, whatever the preferences, also when the recipient has none. A seat proposal
    /// carries the name of a live game, which is free text of whoever proposes, and until #5447 anyone can propose a seat to
    /// any account: by email or Slack it would be a channel to write to strangers. In-app, the recipient reads it where
    /// they answer it.
    /// </summary>
    private static bool IsInAppOnly(NotificationType type) => type == NotificationType.LiveSessionSeatProposed;

    /// <summary>
    /// Checks if email delivery is enabled for a given notification type based on user preferences.
    /// </summary>
    private static bool IsEmailEnabledForType(NotificationPreferences prefs, NotificationType type)
    {
        if (type == NotificationType.DocumentReady || type == NotificationType.RuleSpecGenerated)
            return prefs.EmailOnDocumentReady;
        if (type == NotificationType.DocumentProcessingFailed)
            return prefs.EmailOnDocumentFailed;
        if (type == NotificationType.GameNightInvitation || type == NotificationType.GameNightRsvpReceived)
            return prefs.EmailOnGameNightInvitation;
        if (type == NotificationType.GameNightReminder)
            return prefs.EmailOnGameNightReminder;
        if (type == NotificationType.AdminMechanicCardSuppressed)
            return prefs.EmailOnCardSuppressed; // #535: opt-in (default off)

        // Default: send email for types not explicitly configured
        return true;
    }

    /// <summary>
    /// Checks if Slack DM delivery is enabled for a given notification type based on user preferences.
    /// Admin types are never delivered to individual users via Slack DM.
    /// </summary>
    private static bool IsSlackEnabledForType(NotificationPreferences prefs, NotificationType type)
    {
        // Admin types are never sent to individual users via DM
        if (type == NotificationType.AdminNewShareRequest
            || type == NotificationType.AdminStaleShareRequests
            || type == NotificationType.AdminReviewLockExpiring
            || type == NotificationType.AdminSharedGameSubmitted
            || type == NotificationType.AdminOpenRouterThresholdAlert
            || type == NotificationType.AdminOpenRouterDailySummary
            || type == NotificationType.AdminSystemHealthAlert
            || type == NotificationType.AdminModelStatusChanged
            || type == NotificationType.AdminAccessRequestCreated
            || type == NotificationType.AdminManualNotification
            || type == NotificationType.AdminPdfProcessingStarted
            || type == NotificationType.AdminMechanicCardSuppressed
            || type == NotificationType.AdminContactMessageReceived)
            return false;

        if (type == NotificationType.DocumentReady || type == NotificationType.RuleSpecGenerated)
            return prefs.SlackOnDocumentReady;
        if (type == NotificationType.DocumentProcessingFailed)
            return prefs.SlackOnDocumentFailed;
        if (type == NotificationType.ShareRequestCreated)
            return prefs.SlackOnShareRequestCreated;
        if (type == NotificationType.ShareRequestApproved)
            return prefs.SlackOnShareRequestApproved;
        if (type == NotificationType.BadgeEarned)
            return prefs.SlackOnBadgeEarned;
        if (type == NotificationType.GameNightInvitation || type == NotificationType.GameNightRsvpReceived)
            return prefs.SlackOnGameNightInvitation;
        if (type == NotificationType.GameNightReminder)
            return prefs.SlackOnGameNightReminder;

        // Default: send Slack for types not explicitly configured
        return true;
    }
}
