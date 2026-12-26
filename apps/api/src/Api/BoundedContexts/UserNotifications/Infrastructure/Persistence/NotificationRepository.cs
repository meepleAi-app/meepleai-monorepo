using Api.BoundedContexts.UserNotifications.Application.DTOs;
using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.BoundedContexts.UserNotifications.Domain.Aggregates;
using Api.BoundedContexts.UserNotifications.Domain.Repositories;
using Api.BoundedContexts.UserNotifications.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Infrastructure.Entities.UserNotifications;
using Api.Observability;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Infrastructure;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.UserNotifications.Infrastructure.Persistence;

/// <summary>
/// EF Core implementation of Notification repository.
/// Maps between domain Notification aggregate and NotificationEntity persistence model.
/// </summary>
/// <remarks>
/// #5515: <c>notifications.user_id</c> ha una chiave <c>CASCADE</c> verso <c>users</c>. Le tre scritture saltano un
/// destinatario che non è un utente, e lo scrivono nel log (<see cref="NotificationRecipients"/>). Le due che salvano
/// trattano come saltato anche il destinatario cancellato fra il controllo e il salvataggio.
/// </remarks>
internal class NotificationRepository : RepositoryBase, INotificationRepository
{
    private readonly IUserNotificationBroadcaster _broadcaster;
    private readonly ILogger<NotificationRepository> _logger;

    public NotificationRepository(
        MeepleAiDbContext dbContext,
        IDomainEventCollector eventCollector,
        IUserNotificationBroadcaster broadcaster,
        ILogger<NotificationRepository> logger)
        : base(dbContext, eventCollector)
    {
        _broadcaster = broadcaster;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<bool> IsRecipientGoneAsync(Guid userId, CancellationToken cancellationToken = default) =>
        !await IsAUserAsync(userId, cancellationToken).ConfigureAwait(false);

    private async Task<bool> IsAUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        var users = await NotificationRecipients.WhichAreUsersAsync(DbContext, [userId], cancellationToken)
            .ConfigureAwait(false);
        return users.Contains(userId);
    }

    public async Task<Notification?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var notificationEntity = await DbContext.Set<NotificationEntity>()
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == id, cancellationToken).ConfigureAwait(false);

        return notificationEntity != null ? MapToDomain(notificationEntity) : null;
    }

    public async Task<IReadOnlyList<Notification>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var notificationEntities = await DbContext.Set<NotificationEntity>()
            .AsNoTracking()
            .OrderByDescending(n => n.CreatedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return notificationEntities.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<Notification>> GetByUserIdAsync(
        Guid userId,
        bool unreadOnly = false,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var query = DbContext.Set<NotificationEntity>()
            .AsNoTracking()
            .Where(n => n.UserId == userId);

        if (unreadOnly)
        {
            query = query.Where(n => !n.IsRead);
        }

        var notificationEntities = await query
            .OrderByDescending(n => n.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return notificationEntities.Select(MapToDomain).ToList();
    }

    public async Task<int> GetUnreadCountAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await DbContext.Set<NotificationEntity>()
            .AsNoTracking()
            .CountAsync(n => n.UserId == userId && !n.IsRead, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> MarkAllAsReadAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await DbContext.Set<NotificationEntity>()
            .Where(n => n.UserId == userId && !n.IsRead)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(n => n.IsRead, true)
                    .SetProperty(n => n.ReadAt, DateTime.UtcNow),
                cancellationToken).ConfigureAwait(false);
    }

    public async Task AddAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);

        // #5515: un destinatario che non è un utente non si mette nemmeno in attesa. Questo metodo non salva: se l'account
        // se ne va dopo il controllo, la chiave fa fallire il salvataggio di chi chiama, come prima. Chi può, usa
        // AddAndCommitAsync o AddBatchAndCommitAsync, che quel caso lo saltano.
        if (!await IsAUserAsync(notification.UserId, cancellationToken).ConfigureAwait(false))
        {
            LogNotAUser(notification);
            return;
        }

        // Collect domain events BEFORE mapping to persistence entity
        CollectDomainEvents(notification);

        var notificationEntity = MapToPersistence(notification);
        await DbContext.Set<NotificationEntity>().AddAsync(notificationEntity, cancellationToken).ConfigureAwait(false);

        // Record metric for notification creation
        MeepleAiMetrics.RecordNotificationCreated(notification.Type.Value, notification.Severity.Value);

        // Broadcast to connected SSE clients (Issue #5005).
        // Fires before UnitOfWork.SaveChangesAsync — matches metric recording pattern.
        //
        // Phantom-broadcast risk (acknowledged): if the caller's external
        // SaveChangesAsync subsequently throws (FK violation on a sibling entity,
        // deadlock, late constraint check), the metric is already counted and
        // the SSE frame has already shipped for a notification that was never
        // durably stored. Issue #2392 migrated 9 of 10 callers to
        // <see cref="AddAndCommitAsync"/> (single-row) / <see cref="AddBatchAndCommitAsync"/>
        // (fan-out batch). The one remaining call site —
        // <c>SlackNotificationProcessorJob.HandleTokenRevocationAsync</c> — keeps
        // <c>AddAsync</c> on purpose: its outer save deactivates the Slack
        // connection AND inserts the notification atomically, and splitting
        // them would create a worse failure mode (deactivated connection with
        // no user notification) than the residual phantom risk. New callers
        // SHOULD prefer the AddAndCommit variants.
        _broadcaster.Publish(notification.UserId, MapToDto(notification));
    }

    /// <inheritdoc />
    public async Task<int> AddBatchAndCommitAsync(IEnumerable<Notification> notifications, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notifications);

        var list = notifications.ToList();
        if (list.Count == 0)
        {
            return 0;
        }

        // #5515: i destinatari che non sono utenti restano fuori dal lotto.
        var users = await NotificationRecipients
            .WhichAreUsersAsync(DbContext, list.Select(n => n.UserId), cancellationToken)
            .ConfigureAwait(false);

        var staged = new List<(Notification Notification, NotificationEntity Entity)>(list.Count);
        foreach (var n in list)
        {
            if (!users.Contains(n.UserId))
            {
                LogNotAUser(n);
                continue;
            }

            CollectDomainEvents(n);
            var entity = MapToPersistence(n);
            await DbContext.Set<NotificationEntity>().AddAsync(entity, cancellationToken).ConfigureAwait(false);
            staged.Add((n, entity));
        }

        if (staged.Count == 0)
        {
            return 0;
        }

        // One SaveChangesAsync for the whole batch — preserves atomicity
        // (all rows persist together or none do via Postgres transaction).
        // It is repeated only without the rows of a recipient deleted in the
        // meantime (#5515). Any other DbUpdateException bubbles up unchanged;
        // side-effects below are skipped, so no phantom broadcast / metric fires.
        while (true)
        {
            try
            {
                await DbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                break;
            }
            catch (DbUpdateException ex) when (NotificationRecipients.IsRecipientGone(ex))
            {
                // #5515: l'account di un destinatario se n'è andato dopo il controllo, e la chiave ha rifiutato tutto il
                // lotto. Si staccano le righe dei destinatari che non ci sono più e si salvano le altre. In una
                // transazione di chi chiama il salvataggio fallito torna al suo savepoint, e la transazione resta usabile.
                var stillUsers = await NotificationRecipients
                    .WhichAreUsersAsync(DbContext, staged.Select(s => s.Notification.UserId), cancellationToken)
                    .ConfigureAwait(false);
                var gone = staged.Where(s => !stillUsers.Contains(s.Notification.UserId)).ToList();
                if (gone.Count == 0)
                {
                    // Nessun destinatario del lotto manca: la chiave ha rifiutato una riga che non è di questo lotto.
                    throw;
                }

                foreach (var (notification, entity) in gone)
                {
                    DbContext.Entry(entity).State = EntityState.Detached;
                    LogGoneDuringTheSave(notification, ex);
                }

                staged.RemoveAll(s => !stillUsers.Contains(s.Notification.UserId));
                if (staged.Count == 0)
                {
                    return 0;
                }
            }
        }

        // POST-save side-effects (issue #2392): once persisted, fire the
        // metric counter and SSE frame for each row. Iteration order matches
        // the input list so callers can reason about per-row notification.
        foreach (var (n, _) in staged)
        {
            MeepleAiMetrics.RecordNotificationCreated(n.Type.Value, n.Severity.Value);
            _broadcaster.Publish(n.UserId, MapToDto(n));
        }

        return staged.Count;
    }

    /// <inheritdoc />
    public async Task<bool> AddAndCommitAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);

        // #5515: un destinatario che non è un utente si salta prima di salvare.
        if (!await IsAUserAsync(notification.UserId, cancellationToken).ConfigureAwait(false))
        {
            LogNotAUser(notification);
            return false;
        }

        CollectDomainEvents(notification);

        var notificationEntity = MapToPersistence(notification);
        await DbContext.Set<NotificationEntity>().AddAsync(notificationEntity, cancellationToken).ConfigureAwait(false);

        try
        {
            await DbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (CounterTableIdempotency.IsUniqueViolation(ex))
        {
            // Race-window: concurrent caller already inserted a row with the same
            // (user_id, source_event_id) UNIQUE pair (issue #2383). Detach the
            // unsaved entity so it isn't retried on a later SaveChangesAsync,
            // and signal the caller (dispatcher) to skip channel queue items —
            // the in-app row exists already, just under the other caller's CorrelationId.
            DbContext.Entry(notificationEntity).State = EntityState.Detached;
            return false;
        }
        catch (DbUpdateException ex) when (NotificationRecipients.IsRecipientGone(ex))
        {
            // #5515: l'account del destinatario (o di quello di una consegna in coda nello stesso salvataggio, che il
            // dispatcher scrive per lo stesso destinatario) se n'è andato dopo il controllo. La cascata avrebbe tolto la
            // riga comunque: è un destinatario saltato, non un errore. Non si rilancia, quindi non riparte né un
            // ritentativo dell'outbox né un gestore fratello dello stesso evento. Il dispatcher scarta le consegne in
            // attesa, come per un false della deduplica.
            DbContext.Entry(notificationEntity).State = EntityState.Detached;
            LogGoneDuringTheSave(notification, ex);
            return false;
        }
        catch (Exception)
        {
            // Any other failure took the whole save down. Leaving the row staged would have the next
            // SaveChangesAsync of this context re-send it: the outbox processor shares the context with
            // its handlers and saves once more outside its per-row try/catch (#4841, same wedge as #4848).
            DbContext.Entry(notificationEntity).State = EntityState.Detached;
            throw;
        }

        // Side-effects fire only after the row is durably persisted so a lost
        // race doesn't leave a phantom metric/SSE broadcast for a notification
        // that was never committed.
        MeepleAiMetrics.RecordNotificationCreated(notification.Type.Value, notification.Severity.Value);
        _broadcaster.Publish(notification.UserId, MapToDto(notification));

        return true;
    }

    public async Task UpdateAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        // Collect domain events BEFORE updating
        CollectDomainEvents(notification);

        var notificationEntity = MapToPersistence(notification);
        DbContext.Set<NotificationEntity>().Update(notificationEntity);
        await Task.CompletedTask.ConfigureAwait(false);
    }

    public async Task DeleteAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);


        await DbContext.Set<NotificationEntity>()
            .Where(n => n.Id == notification.Id)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await DbContext.Set<NotificationEntity>()
            .AsNoTracking()
            .AnyAsync(n => n.Id == id, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> ExistsBySourceEventIdAsync(Guid userId, Guid sourceEventId, CancellationToken cancellationToken = default)
    {
        return await DbContext.Set<NotificationEntity>()
            .AsNoTracking()
            .AnyAsync(n => n.UserId == userId && n.SourceEventId == sourceEventId, cancellationToken).ConfigureAwait(false);
    }

    private void LogNotAUser(Notification notification) =>
        _logger.LogInformation(
            "Notification of type {Type} skipped: recipient {UserId} is not a user (#5515)",
            notification.Type.Value, notification.UserId);

    private void LogGoneDuringTheSave(Notification notification, DbUpdateException ex) =>
        _logger.LogInformation(
            ex,
            "Notification of type {Type} skipped: recipient {UserId} was deleted while it was being saved (#5515)",
            notification.Type.Value, notification.UserId);

    // Domain → Persistence mapping
    private static NotificationEntity MapToPersistence(Notification notification)
    {
        return new NotificationEntity
        {
            Id = notification.Id,
            UserId = notification.UserId,
            Type = notification.Type.Value,
            Severity = notification.Severity.Value,
            Title = notification.Title,
            Message = notification.Message,
            Link = notification.Link,
            Metadata = notification.Metadata,
            IsRead = notification.IsRead,
            CreatedAt = notification.CreatedAt,
            ReadAt = notification.ReadAt,
            CorrelationId = notification.CorrelationId,
            SourceEventId = notification.SourceEventId
        };
    }

    // Domain → DTO mapping (used for SSE broadcasting)
    private static NotificationDto MapToDto(Notification notification) =>
        new(
            notification.Id,
            notification.UserId,
            notification.Type.Value,
            notification.Severity.Value,
            notification.Title,
            notification.Message,
            notification.Link,
            notification.Metadata,
            notification.IsRead,
            notification.CreatedAt,
            notification.ReadAt,
            notification.CorrelationId
        );

    // Persistence → Domain mapping
    private static Notification MapToDomain(NotificationEntity entity)
    {
        var notification = new Notification(
            id: entity.Id,
            userId: entity.UserId,
            type: NotificationType.FromString(entity.Type),
            severity: NotificationSeverity.FromString(entity.Severity),
            title: entity.Title,
            message: entity.Message,
            link: entity.Link,
            metadata: entity.Metadata,
            correlationId: entity.CorrelationId,
            sourceEventId: entity.SourceEventId
        );

        // Restore read status with original timestamp (not MarkAsRead which overwrites)
        if (entity.IsRead && entity.ReadAt.HasValue)
        {
            notification.RestoreReadStatus(entity.ReadAt.Value);
        }

        return notification;
    }
}
