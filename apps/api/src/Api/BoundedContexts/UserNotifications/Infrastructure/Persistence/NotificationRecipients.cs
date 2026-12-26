using Api.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Api.BoundedContexts.UserNotifications.Infrastructure.Persistence;

/// <summary>
/// #5515: <c>notifications.user_id</c> e <c>notification_queue_items.recipient_user_id</c> hanno una chiave
/// <c>CASCADE</c> verso <c>users</c>. Molti scrittori prendono il destinatario da un id salvato altrove (un evento in
/// outbox, un job, gli invitati di una serata, gli admin di un avviso), e quell'account può non esserci più. La regola,
/// decisa per tutti: chi scrive salta il destinatario che in <c>users</c> non c'è, e lo scrive nel log.
/// </summary>
/// <remarks>
/// <para>
/// Il controllo viene prima del salvataggio, quindi resta una finestra: l'account può andarsene fra il controllo e il
/// salvataggio. Allora la chiave rifiuta la riga con 23503, e <see cref="IsRecipientGone"/> lo riconosce dal nome del
/// vincolo. Conta come «destinatario saltato», non come errore: la cascata avrebbe tolto la riga comunque. Un 23503 su
/// un altro vincolo resta un errore.
/// </para>
/// <para>
/// Gli utenti si cancellano davvero (<c>DeleteOwnAccountCommandHandler</c>, <c>DeleteUserCommandHandler</c>): non c'è
/// una cancellazione logica da leggere prima, e <c>users</c> non ha filtri di query.
/// </para>
/// </remarks>
internal static class NotificationRecipients
{
    /// <summary>La chiave di <c>notifications.user_id</c>.</summary>
    internal const string NotificationUserForeignKey = "FK_notifications_users_user_id";

    /// <summary>La chiave di <c>notification_queue_items.recipient_user_id</c>.</summary>
    internal const string QueueItemRecipientForeignKey = "FK_notification_queue_items_users_recipient_user_id";

    /// <summary>Gli id di <paramref name="recipients"/> che sono righe di <c>users</c>.</summary>
    public static async Task<HashSet<Guid>> WhichAreUsersAsync(
        DbContext db, IEnumerable<Guid> recipients, CancellationToken cancellationToken)
    {
        var ids = recipients.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var found = await db.Set<UserEntity>()
            .AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => u.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return [.. found];
    }

    /// <summary>
    /// Il salvataggio è stato rifiutato perché l'account di un destinatario se n'è andato dopo il controllo: un 23503 su
    /// una delle due chiavi delle notifiche, non su un'altra.
    /// </summary>
    public static bool IsRecipientGone(DbUpdateException ex) =>
        ex.InnerException is PostgresException pg
        && string.Equals(pg.SqlState, PostgresErrorCodes.ForeignKeyViolation, StringComparison.Ordinal)
        && (string.Equals(pg.ConstraintName, NotificationUserForeignKey, StringComparison.Ordinal)
            || string.Equals(pg.ConstraintName, QueueItemRecipientForeignKey, StringComparison.Ordinal));
}
