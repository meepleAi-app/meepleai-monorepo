using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5515, gruppo G: la serata resta quando chi l'ha organizzata cancella l'account. game_night_events.organizer_id
    /// diventa nullable e riceve una chiave SET NULL verso users. NULL vuol dire l'organizzatore che non c'è più: la
    /// cancellazione dell'account chiude prima le sue partite live, conclude le sue serate in corso e annulla quelle ancora
    /// da fare, poi la chiave lascia senza organizzatore le serate che restano (fatte, annullate).
    /// </summary>
    /// <remarks>
    /// <para>
    /// L'ordine conta. Prima la colonna ammette NULL; l'indice che la chiave usa c'è già
    /// (<c>IX_game_night_events_organizer_scheduled</c>, con organizer_id in testa). Poi l'id di un utente che non c'è
    /// più, la costante del sistema (00000000-…-001) e l'id vuoto diventano NULL, come farà la chiave. La chiave viene per
    /// ultima, perché su una sola riga orfana fallirebbe con 23503 e la migrazione si fermerebbe.
    /// </para>
    /// <para>
    /// Una serata orfana ancora da fare (Draft, Published) resta com'è, senza organizzatore: nessuno la annulla qui, perché
    /// la migrazione non manda avvisi. Ambienti con dati veri non ce ne sono (#5515).
    /// </para>
    /// <para>
    /// Il <c>Down</c> toglie la chiave e lascia la colonna nullable: rimettere NOT NULL fallirebbe su ogni serata rimasta
    /// senza organizzatore. I NULL scritti qui, o dalla chiave dopo, restano NULL.
    /// </para>
    /// </remarks>
    public partial class GameNightOrganizerSetNull : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "organizer_id",
                table: "game_night_events",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            // #5515: l'id di un utente che non c'è più, la costante del sistema e l'id vuoto diventano NULL, come farà la
            // chiave. Le serate restano.
            migrationBuilder.Sql("""
                UPDATE "game_night_events" AS t SET "organizer_id" = NULL
                WHERE t."organizer_id" IS NOT NULL
                  AND (t."organizer_id" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."organizer_id"));
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_game_night_events_users_organizer_id",
                table: "game_night_events",
                column: "organizer_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_game_night_events_users_organizer_id",
                table: "game_night_events");

            // La colonna resta nullable: le serate senza organizzatore restano senza organizzatore.
        }
    }
}
