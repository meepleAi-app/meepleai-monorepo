using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5515, gruppo A: le colonne dell'autore che restano agli altri, o all'amministrazione, diventano nullable e
    /// ricevono una chiave SET NULL verso users. Nessuna pagina le legge: cambia solo il tipo, nell'entità, nel dominio e
    /// nel DTO dell'invito a una serata. Prima di ogni chiave, l'id di un utente che non c'è più diventa NULL, come farà la
    /// chiave; per game_books.created_by è anche il Guid.Empty che il seed scrive quando non trova un admin.
    /// </summary>
    /// <remarks>
    /// Il <c>Down</c> toglie le chiavi e rimette NOT NULL con il default che lo scaffolder genera: le righe rimaste senza
    /// autore ricevono l'id vuoto, come le scriveva il seed senza admin.
    /// </remarks>
    public partial class AccountDeletionAuthorColumnsSetNull : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "PublishedBy",
                table: "ToolkitVersions",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "share_requests",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "session_tracking_sessions",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "session_tracking_score_entries",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by_user_id",
                table: "session_invites",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "executed_by_user_id",
                table: "rag_executions",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "actor_id",
                schema: "administration",
                table: "provider_probe_audit_entries",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "rotated_by_user_id",
                table: "provider_credentials",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "actor_id",
                table: "mechanic_suppression_audit",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "curator_user_id",
                table: "mechanic_golden_claims",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "published_by",
                table: "mechanic_cards",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "UserId",
                table: "kb_reindex_jobs",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "game_night_invitations",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "game_cover_assignments",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "game_books",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "CreatedBy",
                schema: "administration",
                table: "batch_jobs",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                schema: "knowledge_base",
                table: "admin_rag_strategies",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.CreateIndex(
                name: "IX_ToolkitVersions_PublishedBy",
                table: "ToolkitVersions",
                column: "PublishedBy");

            migrationBuilder.CreateIndex(
                name: "IX_share_requests_created_by",
                table: "share_requests",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "IX_session_tracking_sessions_created_by",
                table: "session_tracking_sessions",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "IX_session_tracking_score_entries_created_by",
                table: "session_tracking_score_entries",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "IX_session_invites_created_by_user_id",
                table: "session_invites",
                column: "created_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_provider_credentials_rotated_by_user_id",
                table: "provider_credentials",
                column: "rotated_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_mechanic_suppression_audit_actor_id",
                table: "mechanic_suppression_audit",
                column: "actor_id");

            migrationBuilder.CreateIndex(
                name: "IX_mechanic_golden_claims_curator_user_id",
                table: "mechanic_golden_claims",
                column: "curator_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_mechanic_cards_published_by",
                table: "mechanic_cards",
                column: "published_by");

            migrationBuilder.CreateIndex(
                name: "IX_kb_reindex_jobs_UserId",
                table: "kb_reindex_jobs",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_game_night_invitations_created_by",
                table: "game_night_invitations",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "IX_game_cover_assignments_created_by",
                table: "game_cover_assignments",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "IX_game_books_created_by",
                table: "game_books",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "IX_batch_jobs_CreatedBy",
                schema: "administration",
                table: "batch_jobs",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_admin_rag_strategies_created_by",
                schema: "knowledge_base",
                table: "admin_rag_strategies",
                column: "created_by");

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "knowledge_base"."admin_rag_strategies" AS t SET "created_by" = NULL
                WHERE t."created_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_admin_rag_strategies_users_created_by",
                schema: "knowledge_base",
                table: "admin_rag_strategies",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "administration"."batch_jobs" AS t SET "CreatedBy" = NULL
                WHERE t."CreatedBy" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."CreatedBy");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_batch_jobs_users_CreatedBy",
                schema: "administration",
                table: "batch_jobs",
                column: "CreatedBy",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "game_books" AS t SET "created_by" = NULL
                WHERE t."created_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_game_books_users_created_by",
                table: "game_books",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "game_cover_assignments" AS t SET "created_by" = NULL
                WHERE t."created_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_game_cover_assignments_users_created_by",
                table: "game_cover_assignments",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "game_night_invitations" AS t SET "created_by" = NULL
                WHERE t."created_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_game_night_invitations_users_created_by",
                table: "game_night_invitations",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "kb_reindex_jobs" AS t SET "UserId" = NULL
                WHERE t."UserId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."UserId");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_kb_reindex_jobs_users_UserId",
                table: "kb_reindex_jobs",
                column: "UserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "mechanic_cards" AS t SET "published_by" = NULL
                WHERE t."published_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."published_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_cards_users_published_by",
                table: "mechanic_cards",
                column: "published_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "mechanic_golden_claims" AS t SET "curator_user_id" = NULL
                WHERE t."curator_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."curator_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_golden_claims_users_curator_user_id",
                table: "mechanic_golden_claims",
                column: "curator_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "mechanic_suppression_audit" AS t SET "actor_id" = NULL
                WHERE t."actor_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."actor_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_suppression_audit_users_actor_id",
                table: "mechanic_suppression_audit",
                column: "actor_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "provider_credentials" AS t SET "rotated_by_user_id" = NULL
                WHERE t."rotated_by_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."rotated_by_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_provider_credentials_users_rotated_by_user_id",
                table: "provider_credentials",
                column: "rotated_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "administration"."provider_probe_audit_entries" AS t SET "actor_id" = NULL
                WHERE t."actor_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."actor_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_provider_probe_audit_entries_users_actor_id",
                schema: "administration",
                table: "provider_probe_audit_entries",
                column: "actor_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "rag_executions" AS t SET "executed_by_user_id" = NULL
                WHERE t."executed_by_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."executed_by_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_rag_executions_users_executed_by_user_id",
                table: "rag_executions",
                column: "executed_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "session_invites" AS t SET "created_by_user_id" = NULL
                WHERE t."created_by_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_session_invites_users_created_by_user_id",
                table: "session_invites",
                column: "created_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "session_tracking_score_entries" AS t SET "created_by" = NULL
                WHERE t."created_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_session_tracking_score_entries_users_created_by",
                table: "session_tracking_score_entries",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "session_tracking_sessions" AS t SET "created_by" = NULL
                WHERE t."created_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_session_tracking_sessions_users_created_by",
                table: "session_tracking_sessions",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "share_requests" AS t SET "created_by" = NULL
                WHERE t."created_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_share_requests_users_created_by",
                table: "share_requests",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "ToolkitVersions" AS t SET "PublishedBy" = NULL
                WHERE t."PublishedBy" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."PublishedBy");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_ToolkitVersions_users_PublishedBy",
                table: "ToolkitVersions",
                column: "PublishedBy",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_admin_rag_strategies_users_created_by",
                schema: "knowledge_base",
                table: "admin_rag_strategies");

            migrationBuilder.DropForeignKey(
                name: "FK_batch_jobs_users_CreatedBy",
                schema: "administration",
                table: "batch_jobs");

            migrationBuilder.DropForeignKey(
                name: "FK_game_books_users_created_by",
                table: "game_books");

            migrationBuilder.DropForeignKey(
                name: "FK_game_cover_assignments_users_created_by",
                table: "game_cover_assignments");

            migrationBuilder.DropForeignKey(
                name: "FK_game_night_invitations_users_created_by",
                table: "game_night_invitations");

            migrationBuilder.DropForeignKey(
                name: "FK_kb_reindex_jobs_users_UserId",
                table: "kb_reindex_jobs");

            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_cards_users_published_by",
                table: "mechanic_cards");

            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_golden_claims_users_curator_user_id",
                table: "mechanic_golden_claims");

            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_suppression_audit_users_actor_id",
                table: "mechanic_suppression_audit");

            migrationBuilder.DropForeignKey(
                name: "FK_provider_credentials_users_rotated_by_user_id",
                table: "provider_credentials");

            migrationBuilder.DropForeignKey(
                name: "FK_provider_probe_audit_entries_users_actor_id",
                schema: "administration",
                table: "provider_probe_audit_entries");

            migrationBuilder.DropForeignKey(
                name: "FK_rag_executions_users_executed_by_user_id",
                table: "rag_executions");

            migrationBuilder.DropForeignKey(
                name: "FK_session_invites_users_created_by_user_id",
                table: "session_invites");

            migrationBuilder.DropForeignKey(
                name: "FK_session_tracking_score_entries_users_created_by",
                table: "session_tracking_score_entries");

            migrationBuilder.DropForeignKey(
                name: "FK_session_tracking_sessions_users_created_by",
                table: "session_tracking_sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_share_requests_users_created_by",
                table: "share_requests");

            migrationBuilder.DropForeignKey(
                name: "FK_ToolkitVersions_users_PublishedBy",
                table: "ToolkitVersions");

            migrationBuilder.DropIndex(
                name: "IX_ToolkitVersions_PublishedBy",
                table: "ToolkitVersions");

            migrationBuilder.DropIndex(
                name: "IX_share_requests_created_by",
                table: "share_requests");

            migrationBuilder.DropIndex(
                name: "IX_session_tracking_sessions_created_by",
                table: "session_tracking_sessions");

            migrationBuilder.DropIndex(
                name: "IX_session_tracking_score_entries_created_by",
                table: "session_tracking_score_entries");

            migrationBuilder.DropIndex(
                name: "IX_session_invites_created_by_user_id",
                table: "session_invites");

            migrationBuilder.DropIndex(
                name: "IX_provider_credentials_rotated_by_user_id",
                table: "provider_credentials");

            migrationBuilder.DropIndex(
                name: "IX_mechanic_suppression_audit_actor_id",
                table: "mechanic_suppression_audit");

            migrationBuilder.DropIndex(
                name: "IX_mechanic_golden_claims_curator_user_id",
                table: "mechanic_golden_claims");

            migrationBuilder.DropIndex(
                name: "IX_mechanic_cards_published_by",
                table: "mechanic_cards");

            migrationBuilder.DropIndex(
                name: "IX_kb_reindex_jobs_UserId",
                table: "kb_reindex_jobs");

            migrationBuilder.DropIndex(
                name: "IX_game_night_invitations_created_by",
                table: "game_night_invitations");

            migrationBuilder.DropIndex(
                name: "IX_game_cover_assignments_created_by",
                table: "game_cover_assignments");

            migrationBuilder.DropIndex(
                name: "IX_game_books_created_by",
                table: "game_books");

            migrationBuilder.DropIndex(
                name: "IX_batch_jobs_CreatedBy",
                schema: "administration",
                table: "batch_jobs");

            migrationBuilder.DropIndex(
                name: "IX_admin_rag_strategies_created_by",
                schema: "knowledge_base",
                table: "admin_rag_strategies");

            migrationBuilder.AlterColumn<Guid>(
                name: "PublishedBy",
                table: "ToolkitVersions",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "share_requests",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "session_tracking_sessions",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "session_tracking_score_entries",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by_user_id",
                table: "session_invites",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "executed_by_user_id",
                table: "rag_executions",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "actor_id",
                schema: "administration",
                table: "provider_probe_audit_entries",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "rotated_by_user_id",
                table: "provider_credentials",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "actor_id",
                table: "mechanic_suppression_audit",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "curator_user_id",
                table: "mechanic_golden_claims",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "published_by",
                table: "mechanic_cards",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "UserId",
                table: "kb_reindex_jobs",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "game_night_invitations",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "game_cover_assignments",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                table: "game_books",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "CreatedBy",
                schema: "administration",
                table: "batch_jobs",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by",
                schema: "knowledge_base",
                table: "admin_rag_strategies",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
