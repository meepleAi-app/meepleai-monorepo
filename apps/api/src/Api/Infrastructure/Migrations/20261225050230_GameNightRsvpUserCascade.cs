using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5515, gruppo F1: game_night_rsvps.user_id (la risposta di un invitato a una serata) riceve una chiave CASCADE verso
    /// users. La risposta se ne va con l'account; la serata resta all'organizzatore e agli altri invitati.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Prima della chiave si cancellano le risposte della costante del sistema (00000000-…-001), dell'id vuoto e degli
    /// utenti che non ci sono più, come farà la chiave: su una sola riga orfana fallirebbe, e la migrazione si fermerebbe
    /// con 23503. Sono risposte che nessuno può più dare né leggere a nome di qualcuno. La chiave usa l'indice
    /// IX_game_night_rsvps_user_id, che c'è già. Nessun check constraint nomina la colonna.
    /// </para>
    /// <para>
    /// Un id inventato in InvitedUserIds lo rifiutano prima i validatori di CreateGameNight e InviteToGameNight, con 422:
    /// con la chiave sarebbe un 23503, cioè un 500.
    /// </para>
    /// <para>
    /// Il <c>Down</c> toglie la chiave. Le righe cancellate restano cancellate.
    /// </para>
    /// </remarks>
    public partial class GameNightRsvpUserCascade : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "game_night_rsvps" AS t
                WHERE t."user_id" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                   OR NOT EXISTS (SELECT 1 FROM "users" AS u WHERE u."Id" = t."user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_game_night_rsvps_users_user_id",
                table: "game_night_rsvps",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_game_night_rsvps_users_user_id",
                table: "game_night_rsvps");
        }
    }
}
