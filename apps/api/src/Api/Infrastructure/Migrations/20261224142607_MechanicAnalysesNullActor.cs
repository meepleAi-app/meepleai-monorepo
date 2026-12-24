using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5515, gruppo B2: le analisi delle meccaniche. mechanic_analyses.created_by, mechanic_analyses.reviewed_by e
    /// mechanic_status_audit.actor_id ricevono una chiave SET NULL verso users, e le due colonne che erano NOT NULL
    /// diventano nullable: il creatore che cancella l'account lascia l'analisi senza creatore, e una transizione fatta dal
    /// sistema non ha attore (decisione D3).
    /// </summary>
    /// <remarks>
    /// <para>
    /// L'ordine conta. Prima le colonne diventano nullable; poi la costante del sistema (00000000-…-001), l'id vuoto e gli
    /// id di utenti che non ci sono più diventano NULL, come farà la chiave; le chiavi vengono per ultime, perché su una
    /// riga orfana fallirebbero. Nessun check constraint nomina queste colonne, quindi non c'è un vincolo da allentare.
    /// </para>
    /// <para>
    /// Le righe vecchie in cui una transizione automatica aveva copiato created_by in reviewed_by restano com'erano: per le
    /// metriche sono già «non umane», perché il revisore coincide col creatore.
    /// </para>
    /// <para>
    /// Il <c>Down</c> toglie le chiavi e rimette NOT NULL con il default dello scaffolder: le righe rimaste senza creatore
    /// o senza attore ricevono l'id vuoto. reviewed_by era nullable già prima.
    /// </para>
    /// </remarks>
    public partial class MechanicAnalysesNullActor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "actor_id",
                table: "mechanic_status_audit",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "mechanic_analyses",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.CreateIndex(
                name: "IX_mechanic_status_audit_actor_id",
                table: "mechanic_status_audit",
                column: "actor_id");

            migrationBuilder.CreateIndex(
                name: "IX_mechanic_analyses_reviewed_by",
                table: "mechanic_analyses",
                column: "reviewed_by");

            // #5515: la costante del sistema, l'id vuoto e l'id di un utente che non c'è più diventano NULL, come farà la
            // chiave.
            migrationBuilder.Sql("""
                UPDATE "mechanic_analyses" AS t SET "created_by" = NULL
                WHERE t."created_by" IS NOT NULL
                  AND (t."created_by" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by"));
                """);
            migrationBuilder.Sql("""
                UPDATE "mechanic_analyses" AS t SET "reviewed_by" = NULL
                WHERE t."reviewed_by" IS NOT NULL
                  AND (t."reviewed_by" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."reviewed_by"));
                """);
            migrationBuilder.Sql("""
                UPDATE "mechanic_status_audit" AS t SET "actor_id" = NULL
                WHERE t."actor_id" IS NOT NULL
                  AND (t."actor_id" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."actor_id"));
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_analyses_users_created_by",
                table: "mechanic_analyses",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_analyses_users_reviewed_by",
                table: "mechanic_analyses",
                column: "reviewed_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_status_audit_users_actor_id",
                table: "mechanic_status_audit",
                column: "actor_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_analyses_users_created_by",
                table: "mechanic_analyses");

            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_analyses_users_reviewed_by",
                table: "mechanic_analyses");

            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_status_audit_users_actor_id",
                table: "mechanic_status_audit");

            migrationBuilder.DropIndex(
                name: "IX_mechanic_status_audit_actor_id",
                table: "mechanic_status_audit");

            migrationBuilder.DropIndex(
                name: "IX_mechanic_analyses_reviewed_by",
                table: "mechanic_analyses");

            migrationBuilder.AlterColumn<Guid>(
                name: "actor_id",
                table: "mechanic_status_audit",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "mechanic_analyses",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
