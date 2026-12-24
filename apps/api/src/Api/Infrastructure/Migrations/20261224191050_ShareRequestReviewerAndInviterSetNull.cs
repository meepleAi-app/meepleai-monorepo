using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5515, gruppo E: share_requests.reviewing_admin_id (l'admin che revisiona) e users."InvitedByUserId" (l'admin che ha
    /// invitato) ricevono una chiave SET NULL verso users. Erano già nullable: NULL vuol dire «il sistema» o «l'utente non
    /// c'è più».
    /// </summary>
    /// <remarks>
    /// <para>
    /// L'ordine conta. Prima le richieste ancora in revisione da un revisore che non c'è più tornano allo stato di prima,
    /// come fanno ExpireLock e la cancellazione dell'account (decisione D2): lasciate in revisione senza revisore, quelle
    /// con un lock senza scadenza non le rilascerebbe nessuno, perché il job dei lock scaduti le salta. Poi la costante del
    /// sistema (00000000-…-001), l'id vuoto e gli id di utenti che non ci sono più diventano NULL nelle due colonne, come
    /// farà la chiave; le chiavi vengono per ultime, perché su una riga orfana fallirebbero.
    /// </para>
    /// <para>
    /// Nessun check constraint nomina queste colonne, e l'indice parziale ix_share_requests_reviewing_admin_id filtra su
    /// «reviewing_admin_id IS NOT NULL», non sullo stato: non c'è un vincolo da allentare. La chiave di reviewing_admin_id
    /// usa quell'indice; quella di "InvitedByUserId" ne riceve uno.
    /// </para>
    /// <para>
    /// Il <c>Down</c> toglie le chiavi e l'indice. Le colonne erano nullable anche prima, quindi i NULL restano NULL, e le
    /// richieste rilasciate restano rilasciate.
    /// </para>
    /// </remarks>
    public partial class ShareRequestReviewerAndInviterSetNull : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_users_InvitedByUserId",
                table: "users",
                column: "InvitedByUserId");

            // #5515 (D2): una richiesta in revisione (status 1) da un revisore che non c'è più torna allo stato di prima
            // (Pending, 0, se non è segnato), con i campi della revisione azzerati, come in ShareRequest.ExpireLock.
            migrationBuilder.Sql("""
                UPDATE "share_requests" AS t
                SET "status" = COALESCE(t."status_before_review", 0),
                    "status_before_review" = NULL,
                    "reviewing_admin_id" = NULL,
                    "review_started_at" = NULL,
                    "review_lock_expires_at" = NULL,
                    "modified_at" = now()
                WHERE t."status" = 1
                  AND t."reviewing_admin_id" IS NOT NULL
                  AND (t."reviewing_admin_id" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."reviewing_admin_id"));
                """);

            // #5515: la costante del sistema, l'id vuoto e l'id di un utente che non c'è più diventano NULL, come farà la
            // chiave. Restano le richieste già chiuse, che tengono lo stato.
            migrationBuilder.Sql("""
                UPDATE "share_requests" AS t SET "reviewing_admin_id" = NULL
                WHERE t."reviewing_admin_id" IS NOT NULL
                  AND (t."reviewing_admin_id" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."reviewing_admin_id"));
                """);
            migrationBuilder.Sql("""
                UPDATE "users" AS t SET "InvitedByUserId" = NULL
                WHERE t."InvitedByUserId" IS NOT NULL
                  AND (t."InvitedByUserId" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."InvitedByUserId"));
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_share_requests_users_reviewing_admin_id",
                table: "share_requests",
                column: "reviewing_admin_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_users_users_InvitedByUserId",
                table: "users",
                column: "InvitedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_share_requests_users_reviewing_admin_id",
                table: "share_requests");

            migrationBuilder.DropForeignKey(
                name: "FK_users_users_InvitedByUserId",
                table: "users");

            migrationBuilder.DropIndex(
                name: "IX_users_InvitedByUserId",
                table: "users");
        }
    }
}
