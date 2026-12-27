using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5515, gruppo D: le tracce admin restano quando chi le ha lasciate cancella l'account. Le bozze del seed del
    /// catalogo (catalog_seed_drafts.created_by_user_id), le valutazioni dei documenti
    /// (document_evaluation_runs.TriggeredByAdminId), i template di stato (game_state_templates.created_by), gli scenari
    /// del playground (knowledge_base.playground_test_scenarios.created_by), le analisi dei regolamenti
    /// (rulebook_analyses.created_by), le richieste di cancellazione dei giochi condivisi
    /// (shared_game_delete_requests.requested_by) e i documenti dei giochi condivisi (shared_game_documents.created_by):
    /// la colonna diventa nullable e riceve una chiave SET NULL verso users.
    /// </summary>
    /// <remarks>
    /// <para>
    /// L'ordine conta. Prima le colonne ammettono NULL; poi l'id di un utente che non c'è più, la costante del sistema
    /// (00000000-…-001) e l'id vuoto diventano NULL, come farà la chiave; le chiavi vengono per ultime, perché su una sola
    /// riga orfana fallirebbero con 23503 e la migrazione si fermerebbe. document_evaluation_runs e
    /// playground_test_scenarios hanno già l'indice sulla colonna, che la chiave usa.
    /// </para>
    /// <para>
    /// Il <c>Down</c> toglie le chiavi e gli indici, e lascia le colonne nullable: rimettere NOT NULL fallirebbe su ogni
    /// riga rimasta senza autore. I NULL scritti qui, o dalla chiave dopo, restano NULL.
    /// </para>
    /// </remarks>
    public partial class AdminTracesAuthorSetNull : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "shared_game_documents",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "requested_by",
                table: "shared_game_delete_requests",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "rulebook_analyses",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                schema: "knowledge_base",
                table: "playground_test_scenarios",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "game_state_templates",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "TriggeredByAdminId",
                table: "document_evaluation_runs",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by_user_id",
                table: "catalog_seed_drafts",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.CreateIndex(
                name: "IX_shared_game_documents_created_by",
                table: "shared_game_documents",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "IX_shared_game_delete_requests_requested_by",
                table: "shared_game_delete_requests",
                column: "requested_by");

            migrationBuilder.CreateIndex(
                name: "IX_rulebook_analyses_created_by",
                table: "rulebook_analyses",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "IX_game_state_templates_created_by",
                table: "game_state_templates",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "IX_catalog_seed_drafts_created_by_user_id",
                table: "catalog_seed_drafts",
                column: "created_by_user_id");

            // #5515: l'id di un utente che non c'è più, la costante del sistema e l'id vuoto diventano NULL, come farà la
            // chiave. Le righe restano.
            migrationBuilder.Sql("""
                UPDATE "catalog_seed_drafts" AS t SET "created_by_user_id" = NULL
                WHERE t."created_by_user_id" IS NOT NULL
                  AND (t."created_by_user_id" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by_user_id"));
                """);
            migrationBuilder.Sql("""
                UPDATE "document_evaluation_runs" AS t SET "TriggeredByAdminId" = NULL
                WHERE t."TriggeredByAdminId" IS NOT NULL
                  AND (t."TriggeredByAdminId" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."TriggeredByAdminId"));
                """);
            migrationBuilder.Sql("""
                UPDATE "game_state_templates" AS t SET "created_by" = NULL
                WHERE t."created_by" IS NOT NULL
                  AND (t."created_by" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by"));
                """);
            migrationBuilder.Sql("""
                UPDATE "knowledge_base"."playground_test_scenarios" AS t SET "created_by" = NULL
                WHERE t."created_by" IS NOT NULL
                  AND (t."created_by" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by"));
                """);
            migrationBuilder.Sql("""
                UPDATE "rulebook_analyses" AS t SET "created_by" = NULL
                WHERE t."created_by" IS NOT NULL
                  AND (t."created_by" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by"));
                """);
            migrationBuilder.Sql("""
                UPDATE "shared_game_delete_requests" AS t SET "requested_by" = NULL
                WHERE t."requested_by" IS NOT NULL
                  AND (t."requested_by" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."requested_by"));
                """);
            migrationBuilder.Sql("""
                UPDATE "shared_game_documents" AS t SET "created_by" = NULL
                WHERE t."created_by" IS NOT NULL
                  AND (t."created_by" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by"));
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_catalog_seed_drafts_users_created_by_user_id",
                table: "catalog_seed_drafts",
                column: "created_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_document_evaluation_runs_users_TriggeredByAdminId",
                table: "document_evaluation_runs",
                column: "TriggeredByAdminId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_game_state_templates_users_created_by",
                table: "game_state_templates",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_playground_test_scenarios_users_created_by",
                schema: "knowledge_base",
                table: "playground_test_scenarios",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_rulebook_analyses_users_created_by",
                table: "rulebook_analyses",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_shared_game_delete_requests_users_requested_by",
                table: "shared_game_delete_requests",
                column: "requested_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_shared_game_documents_users_created_by",
                table: "shared_game_documents",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_catalog_seed_drafts_users_created_by_user_id",
                table: "catalog_seed_drafts");

            migrationBuilder.DropForeignKey(
                name: "FK_document_evaluation_runs_users_TriggeredByAdminId",
                table: "document_evaluation_runs");

            migrationBuilder.DropForeignKey(
                name: "FK_game_state_templates_users_created_by",
                table: "game_state_templates");

            migrationBuilder.DropForeignKey(
                name: "FK_playground_test_scenarios_users_created_by",
                schema: "knowledge_base",
                table: "playground_test_scenarios");

            migrationBuilder.DropForeignKey(
                name: "FK_rulebook_analyses_users_created_by",
                table: "rulebook_analyses");

            migrationBuilder.DropForeignKey(
                name: "FK_shared_game_delete_requests_users_requested_by",
                table: "shared_game_delete_requests");

            migrationBuilder.DropForeignKey(
                name: "FK_shared_game_documents_users_created_by",
                table: "shared_game_documents");

            migrationBuilder.DropIndex(
                name: "IX_shared_game_documents_created_by",
                table: "shared_game_documents");

            migrationBuilder.DropIndex(
                name: "IX_shared_game_delete_requests_requested_by",
                table: "shared_game_delete_requests");

            migrationBuilder.DropIndex(
                name: "IX_rulebook_analyses_created_by",
                table: "rulebook_analyses");

            migrationBuilder.DropIndex(
                name: "IX_game_state_templates_created_by",
                table: "game_state_templates");

            migrationBuilder.DropIndex(
                name: "IX_catalog_seed_drafts_created_by_user_id",
                table: "catalog_seed_drafts");
        }
    }
}
