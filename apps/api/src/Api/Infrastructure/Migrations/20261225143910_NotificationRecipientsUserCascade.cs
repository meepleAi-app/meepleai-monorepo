using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5515, gruppo F2: notifications.user_id (le notifiche in-app) e notification_queue_items.recipient_user_id (le
    /// consegne in coda, email e DM Slack) ricevono una chiave CASCADE verso users. Se ne vanno con l'account.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Prima di ogni chiave si cancellano le righe della costante del sistema (00000000-…-001), dell'id vuoto e degli
    /// utenti che non ci sono più, come farà la chiave: su una sola riga orfana fallirebbe, e la migrazione si fermerebbe
    /// con 23503. Sono notifiche e consegne per nessuno. Una consegna al canale di un team Slack non ha destinatario
    /// (recipient_user_id NULL): la pulizia e la chiave non la toccano.
    /// </para>
    /// <para>
    /// Le chiavi usano gli indici che ci sono già, con l'utente in testa (IX_notifications_user_id_created_at,
    /// IX_notification_queue_items_recipient_user_id_created_at). Nessun check constraint nomina le colonne. Chi scrive una
    /// notifica salta un destinatario che non è un utente (NotificationRecipients): con la chiave sarebbe un 23503.
    /// </para>
    /// <para>
    /// Il <c>Down</c> toglie le chiavi. Le righe cancellate restano cancellate.
    /// </para>
    /// </remarks>
    public partial class NotificationRecipientsUserCascade : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "notification_queue_items" AS t
                WHERE t."recipient_user_id" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                   OR (t."recipient_user_id" IS NOT NULL
                       AND NOT EXISTS (SELECT 1 FROM "users" AS u WHERE u."Id" = t."recipient_user_id"));
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_notification_queue_items_users_recipient_user_id",
                table: "notification_queue_items",
                column: "recipient_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.Sql("""
                DELETE FROM "notifications" AS t
                WHERE t."user_id" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                   OR NOT EXISTS (SELECT 1 FROM "users" AS u WHERE u."Id" = t."user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_notifications_users_user_id",
                table: "notifications",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_notification_queue_items_users_recipient_user_id",
                table: "notification_queue_items");

            migrationBuilder.DropForeignKey(
                name: "FK_notifications_users_user_id",
                table: "notifications");
        }
    }
}
