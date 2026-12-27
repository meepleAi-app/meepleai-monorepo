using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5515, gruppo H: il gioco del catalogo resta quando chi l'ha creato o proposto cancella l'account.
    /// shared_games.created_by diventa nullable e riceve una chiave SET NULL verso users. NULL vuol dire il sistema (il
    /// seed senza un admin, l'import da BGG in coda di un admin che non c'è più) o l'utente che non c'è più.
    /// </summary>
    /// <remarks>
    /// <para>
    /// L'ordine conta. Prima la colonna ammette NULL, poi l'indice che la chiave usa; poi l'id di un utente che non c'è
    /// più, la costante del sistema (00000000-…-001) e l'id vuoto diventano NULL, come farà la chiave. Il seed del catalogo
    /// scriveva l'id vuoto quando non trovava un admin. La chiave viene per ultima, perché su una sola riga orfana
    /// fallirebbe con 23503 e la migrazione si fermerebbe.
    /// </para>
    /// <para>
    /// Il <c>Down</c> toglie la chiave e l'indice, e lascia la colonna nullable: rimettere NOT NULL fallirebbe su ogni
    /// gioco rimasto senza autore. I NULL scritti qui, o dalla chiave dopo, restano NULL.
    /// </para>
    /// </remarks>
    public partial class SharedGameCreatorSetNull : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "shared_games",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.CreateIndex(
                name: "IX_shared_games_created_by",
                table: "shared_games",
                column: "created_by");

            // #5515: l'id di un utente che non c'è più, la costante del sistema e l'id vuoto diventano NULL, come farà la
            // chiave. I giochi restano.
            migrationBuilder.Sql("""
                UPDATE "shared_games" AS t SET "created_by" = NULL
                WHERE t."created_by" IS NOT NULL
                  AND (t."created_by" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by"));
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_shared_games_users_created_by",
                table: "shared_games",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_shared_games_users_created_by",
                table: "shared_games");

            migrationBuilder.DropIndex(
                name: "IX_shared_games_created_by",
                table: "shared_games");

            // La colonna resta nullable: i giochi senza autore restano senza autore.
        }
    }
}
