using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5515, gruppo B1: dove il sistema scriveva come autore un utente che non c'è (00000000-…-001), l'autore è NULL, e
    /// le tre colonne ricevono una chiave SET NULL verso users: mechanic_cards.suppressed_by,
    /// mechanic_card_audit_log.actor_id e pause_snapshots.saved_by_user_id.
    /// </summary>
    /// <remarks>
    /// <para>
    /// L'ordine conta. Prima ck_mechanic_cards_suppression_completeness smette di chiedere suppressed_by: lo stato si legge
    /// dall'ora e dal motivo. Poi la costante e gli id di utenti che non ci sono più diventano NULL, come farà la chiave.
    /// Le chiavi vengono per ultime: su una riga orfana fallirebbero.
    /// </para>
    /// <para>
    /// Il <c>Down</c> toglie le chiavi, rimette il vincolo stretto con NOT VALID, perché una carta soppressa rimasta senza
    /// autore non lo ritrova, e rimette NOT NULL con il default dello scaffolder: le righe senza autore ricevono l'id
    /// vuoto.
    /// </para>
    /// </remarks>
    public partial class SystemActorNullCardsAndPauseSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_mechanic_cards_suppression_completeness",
                table: "mechanic_cards");

            migrationBuilder.AlterColumn<Guid>(
                name: "saved_by_user_id",
                table: "pause_snapshots",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "actor_id",
                table: "mechanic_card_audit_log",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.CreateIndex(
                name: "IX_pause_snapshots_saved_by_user_id",
                table: "pause_snapshots",
                column: "saved_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_mechanic_cards_suppressed_by",
                table: "mechanic_cards",
                column: "suppressed_by");

            // #5515: lo stato della soppressione si legge dall'ora e dal motivo, non da chi. Prima delle UPDATE che seguono,
            // che lasciano senza autore le carte soppresse dal sistema.
            migrationBuilder.AddCheckConstraint(
                name: "ck_mechanic_cards_suppression_completeness",
                table: "mechanic_cards",
                sql: "(is_suppressed = false AND suppressed_at IS NULL AND suppressed_by IS NULL AND suppressed_reason IS NULL) OR (is_suppressed = true AND suppressed_at IS NOT NULL AND suppressed_reason IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_mechanic_card_audit_log_actor_id",
                table: "mechanic_card_audit_log",
                column: "actor_id");

            // #5515: la costante del sistema e l'id di un utente che non c'è più diventano NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "mechanic_card_audit_log" AS t SET "actor_id" = NULL
                WHERE t."actor_id" IS NOT NULL
                  AND (t."actor_id" = '00000000-0000-0000-0000-000000000001'
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."actor_id"));
                """);
            migrationBuilder.Sql("""
                UPDATE "mechanic_cards" AS t SET "suppressed_by" = NULL
                WHERE t."suppressed_by" IS NOT NULL
                  AND (t."suppressed_by" = '00000000-0000-0000-0000-000000000001'
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."suppressed_by"));
                """);
            migrationBuilder.Sql("""
                UPDATE "pause_snapshots" AS t SET "saved_by_user_id" = NULL
                WHERE t."saved_by_user_id" IS NOT NULL
                  AND (t."saved_by_user_id" = '00000000-0000-0000-0000-000000000001'
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."saved_by_user_id"));
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_card_audit_log_users_actor_id",
                table: "mechanic_card_audit_log",
                column: "actor_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_cards_users_suppressed_by",
                table: "mechanic_cards",
                column: "suppressed_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_pause_snapshots_users_saved_by_user_id",
                table: "pause_snapshots",
                column: "saved_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_card_audit_log_users_actor_id",
                table: "mechanic_card_audit_log");

            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_cards_users_suppressed_by",
                table: "mechanic_cards");

            migrationBuilder.DropForeignKey(
                name: "FK_pause_snapshots_users_saved_by_user_id",
                table: "pause_snapshots");

            migrationBuilder.DropIndex(
                name: "IX_pause_snapshots_saved_by_user_id",
                table: "pause_snapshots");

            migrationBuilder.DropIndex(
                name: "IX_mechanic_cards_suppressed_by",
                table: "mechanic_cards");

            migrationBuilder.DropIndex(
                name: "IX_mechanic_card_audit_log_actor_id",
                table: "mechanic_card_audit_log");

            migrationBuilder.AlterColumn<Guid>(
                name: "saved_by_user_id",
                table: "pause_snapshots",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "actor_id",
                table: "mechanic_card_audit_log",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            // Il vincolo torna stretto per le scritture nuove. NOT VALID: una carta soppressa rimasta senza autore (dal
            // sistema, o dopo una cancellazione) non lo ritrova, e non deve fermare il ritorno indietro. La forma che EF
            // genera (DROP + ADD CHECK) lo convaliderebbe su ogni riga, e si fermerebbe su quelle.
            migrationBuilder.Sql("""
                ALTER TABLE mechanic_cards DROP CONSTRAINT IF EXISTS ck_mechanic_cards_suppression_completeness;
                ALTER TABLE mechanic_cards ADD CONSTRAINT ck_mechanic_cards_suppression_completeness CHECK ((is_suppressed = false AND suppressed_at IS NULL AND suppressed_by IS NULL AND suppressed_reason IS NULL) OR (is_suppressed = true AND suppressed_at IS NOT NULL AND suppressed_by IS NOT NULL AND suppressed_reason IS NOT NULL)) NOT VALID;
                """);
        }
    }
}
