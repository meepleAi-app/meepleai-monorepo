using Api.BoundedContexts.UserNotifications.Infrastructure.Persistence;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Api.Tests.BoundedContexts.UserNotifications.Infrastructure.Persistence;

/// <summary>
/// #5515: quale rifiuto del database è un destinatario saltato. Solo un 23503 su una delle due chiavi delle notifiche: un
/// altro vincolo, o un altro codice, resta un errore. I nomi delle chiavi sono quelli che la migrazione crea:
/// <c>AccountDeletionNotificationsMigrationTests</c> li legge da <c>pg_constraint</c>.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "UserNotifications")]
public sealed class NotificationRecipientsTests
{
    [Theory]
    [InlineData("FK_notifications_users_user_id")]
    [InlineData("FK_notification_queue_items_users_recipient_user_id")]
    public void A23503OnAKeyOfTheNotifications_IsARecipientGone(string constraint) =>
        NotificationRecipients.IsRecipientGone(Refused(PostgresErrorCodes.ForeignKeyViolation, constraint))
            .Should().BeTrue();

    [Theory]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation, "FK_slack_connections_users_user_id")]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation, null)]
    [InlineData(PostgresErrorCodes.UniqueViolation, "FK_notifications_users_user_id")]
    [InlineData(PostgresErrorCodes.CheckViolation, "FK_notification_queue_items_users_recipient_user_id")]
    public void AnythingElse_IsNot(string sqlState, string? constraint) =>
        NotificationRecipients.IsRecipientGone(Refused(sqlState, constraint)).Should().BeFalse();

    [Fact]
    public void AFailureThatDoesNotComeFromPostgres_IsNot() =>
        NotificationRecipients.IsRecipientGone(new DbUpdateException("timeout", new TimeoutException()))
            .Should().BeFalse();

    private static DbUpdateException Refused(string sqlState, string? constraint) =>
        new("refused", new PostgresException("refused", "ERROR", "ERROR", sqlState, constraintName: constraint));
}
