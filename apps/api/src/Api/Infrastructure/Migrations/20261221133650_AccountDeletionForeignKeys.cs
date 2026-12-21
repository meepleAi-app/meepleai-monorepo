using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5369: nessuna chiave esterna verso <c>users</c>, né verso una tabella che la cascata da <c>users</c> raggiunge,
    /// ferma più la cancellazione di un account. I dati dell'utente vanno con lui (<c>CASCADE</c>); quelli che restano agli
    /// altri e le tracce degli strumenti admin restano con l'autore a <c>NULL</c> (<c>SET NULL</c>, colonna resa nullable).
    /// Il passaggio da NOT NULL a nullable non riscrive righe.
    /// </summary>
    /// <remarks>
    /// Il <c>Down</c> rimette NOT NULL con il default che lo scaffolder genera: dopo che un account è stato cancellato, le
    /// righe rimaste senza autore ricevono l'id vuoto, e la chiave esterna che il <c>Down</c> ricrea le rifiuta. Tornare
    /// indietro, a quel punto, chiede di decidere prima cosa fare di quelle righe.
    /// </remarks>
    public partial class AccountDeletionForeignKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_agent_sessions_users_UserId",
                table: "agent_sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_catalog_sync_runs_users_triggered_by_user_id",
                table: "catalog_sync_runs");

            migrationBuilder.DropForeignKey(
                name: "FK_document_collections_users_CreatedByUserId",
                table: "document_collections");

            migrationBuilder.DropForeignKey(
                name: "FK_enrichment_queue_entries_users_queued_by_user_id",
                table: "enrichment_queue_entries");

            migrationBuilder.DropForeignKey(
                name: "FK_invitation_tokens_users_invited_by_user_id",
                table: "invitation_tokens");

            migrationBuilder.DropForeignKey(
                name: "FK_live_game_sessions_users_created_by_user_id",
                table: "live_game_sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_recalc_jobs_users_triggered_by_user_id",
                table: "mechanic_recalc_jobs");

            migrationBuilder.DropForeignKey(
                name: "FK_pdf_documents_users_UploadedByUserId",
                table: "pdf_documents");

            migrationBuilder.DropForeignKey(
                name: "FK_photo_batch_uploads_users_user_id",
                table: "photo_batch_uploads");

            migrationBuilder.DropForeignKey(
                name: "FK_play_records_users_CreatedByUserId",
                table: "play_records");

            migrationBuilder.DropForeignKey(
                name: "FK_processing_jobs_users_user_id",
                table: "processing_jobs");

            migrationBuilder.DropForeignKey(
                name: "FK_prompt_audit_logs_users_ChangedByUserId",
                table: "prompt_audit_logs");

            migrationBuilder.DropForeignKey(
                name: "FK_prompt_templates_users_CreatedByUserId",
                table: "prompt_templates");

            migrationBuilder.DropForeignKey(
                name: "FK_prompt_versions_users_CreatedByUserId",
                table: "prompt_versions");

            migrationBuilder.DropForeignKey(
                name: "FK_ProposalMigrations_private_games_PrivateGameId",
                table: "ProposalMigrations");

            migrationBuilder.DropForeignKey(
                name: "FK_rulespec_comments_users_UserId",
                table: "rulespec_comments");

            migrationBuilder.DropForeignKey(
                name: "FK_session_tracking_participants_users_user_id",
                table: "session_tracking_participants");

            migrationBuilder.DropForeignKey(
                name: "FK_session_tracking_sessions_users_user_id",
                table: "session_tracking_sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_share_links_users_creator_id",
                table: "share_links");

            migrationBuilder.DropForeignKey(
                name: "FK_system_configurations_users_CreatedByUserId",
                table: "system_configurations");

            migrationBuilder.DropForeignKey(
                name: "FK_system_configurations_users_UpdatedByUserId",
                table: "system_configurations");

            migrationBuilder.DropForeignKey(
                name: "FK_user_rate_limit_overrides_users_created_by_admin_id",
                table: "user_rate_limit_overrides");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by_admin_id",
                table: "user_rate_limit_overrides",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "CreatedByUserId",
                table: "system_configurations",
                type: "uuid",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldMaxLength: 64);

            migrationBuilder.AlterColumn<Guid>(
                name: "user_id",
                table: "session_tracking_sessions",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "UserId",
                table: "rulespec_comments",
                type: "uuid",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldMaxLength: 64);

            migrationBuilder.AlterColumn<Guid>(
                name: "CreatedByUserId",
                table: "prompt_versions",
                type: "uuid",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldMaxLength: 64);

            migrationBuilder.AlterColumn<Guid>(
                name: "CreatedByUserId",
                table: "prompt_templates",
                type: "uuid",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldMaxLength: 64);

            migrationBuilder.AlterColumn<Guid>(
                name: "ChangedByUserId",
                table: "prompt_audit_logs",
                type: "uuid",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldMaxLength: 64);

            migrationBuilder.AlterColumn<Guid>(
                name: "CreatedByUserId",
                table: "play_records",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "UploadedByUserId",
                table: "pdf_documents",
                type: "uuid",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldMaxLength: 64);

            migrationBuilder.AlterColumn<Guid>(
                name: "triggered_by_user_id",
                table: "mechanic_recalc_jobs",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by_user_id",
                table: "live_game_sessions",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddForeignKey(
                name: "FK_agent_sessions_users_UserId",
                table: "agent_sessions",
                column: "UserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_catalog_sync_runs_users_triggered_by_user_id",
                table: "catalog_sync_runs",
                column: "triggered_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_document_collections_users_CreatedByUserId",
                table: "document_collections",
                column: "CreatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_enrichment_queue_entries_users_queued_by_user_id",
                table: "enrichment_queue_entries",
                column: "queued_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_invitation_tokens_users_invited_by_user_id",
                table: "invitation_tokens",
                column: "invited_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_live_game_sessions_users_created_by_user_id",
                table: "live_game_sessions",
                column: "created_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_recalc_jobs_users_triggered_by_user_id",
                table: "mechanic_recalc_jobs",
                column: "triggered_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_pdf_documents_users_UploadedByUserId",
                table: "pdf_documents",
                column: "UploadedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_photo_batch_uploads_users_user_id",
                table: "photo_batch_uploads",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_play_records_users_CreatedByUserId",
                table: "play_records",
                column: "CreatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_processing_jobs_users_user_id",
                table: "processing_jobs",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_prompt_audit_logs_users_ChangedByUserId",
                table: "prompt_audit_logs",
                column: "ChangedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_prompt_templates_users_CreatedByUserId",
                table: "prompt_templates",
                column: "CreatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_prompt_versions_users_CreatedByUserId",
                table: "prompt_versions",
                column: "CreatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_ProposalMigrations_private_games_PrivateGameId",
                table: "ProposalMigrations",
                column: "PrivateGameId",
                principalTable: "private_games",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_rulespec_comments_users_UserId",
                table: "rulespec_comments",
                column: "UserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_session_tracking_participants_users_user_id",
                table: "session_tracking_participants",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_session_tracking_sessions_users_user_id",
                table: "session_tracking_sessions",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_share_links_users_creator_id",
                table: "share_links",
                column: "creator_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_system_configurations_users_CreatedByUserId",
                table: "system_configurations",
                column: "CreatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_system_configurations_users_UpdatedByUserId",
                table: "system_configurations",
                column: "UpdatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_user_rate_limit_overrides_users_created_by_admin_id",
                table: "user_rate_limit_overrides",
                column: "created_by_admin_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_agent_sessions_users_UserId",
                table: "agent_sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_catalog_sync_runs_users_triggered_by_user_id",
                table: "catalog_sync_runs");

            migrationBuilder.DropForeignKey(
                name: "FK_document_collections_users_CreatedByUserId",
                table: "document_collections");

            migrationBuilder.DropForeignKey(
                name: "FK_enrichment_queue_entries_users_queued_by_user_id",
                table: "enrichment_queue_entries");

            migrationBuilder.DropForeignKey(
                name: "FK_invitation_tokens_users_invited_by_user_id",
                table: "invitation_tokens");

            migrationBuilder.DropForeignKey(
                name: "FK_live_game_sessions_users_created_by_user_id",
                table: "live_game_sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_recalc_jobs_users_triggered_by_user_id",
                table: "mechanic_recalc_jobs");

            migrationBuilder.DropForeignKey(
                name: "FK_pdf_documents_users_UploadedByUserId",
                table: "pdf_documents");

            migrationBuilder.DropForeignKey(
                name: "FK_photo_batch_uploads_users_user_id",
                table: "photo_batch_uploads");

            migrationBuilder.DropForeignKey(
                name: "FK_play_records_users_CreatedByUserId",
                table: "play_records");

            migrationBuilder.DropForeignKey(
                name: "FK_processing_jobs_users_user_id",
                table: "processing_jobs");

            migrationBuilder.DropForeignKey(
                name: "FK_prompt_audit_logs_users_ChangedByUserId",
                table: "prompt_audit_logs");

            migrationBuilder.DropForeignKey(
                name: "FK_prompt_templates_users_CreatedByUserId",
                table: "prompt_templates");

            migrationBuilder.DropForeignKey(
                name: "FK_prompt_versions_users_CreatedByUserId",
                table: "prompt_versions");

            migrationBuilder.DropForeignKey(
                name: "FK_ProposalMigrations_private_games_PrivateGameId",
                table: "ProposalMigrations");

            migrationBuilder.DropForeignKey(
                name: "FK_rulespec_comments_users_UserId",
                table: "rulespec_comments");

            migrationBuilder.DropForeignKey(
                name: "FK_session_tracking_participants_users_user_id",
                table: "session_tracking_participants");

            migrationBuilder.DropForeignKey(
                name: "FK_session_tracking_sessions_users_user_id",
                table: "session_tracking_sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_share_links_users_creator_id",
                table: "share_links");

            migrationBuilder.DropForeignKey(
                name: "FK_system_configurations_users_CreatedByUserId",
                table: "system_configurations");

            migrationBuilder.DropForeignKey(
                name: "FK_system_configurations_users_UpdatedByUserId",
                table: "system_configurations");

            migrationBuilder.DropForeignKey(
                name: "FK_user_rate_limit_overrides_users_created_by_admin_id",
                table: "user_rate_limit_overrides");

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by_admin_id",
                table: "user_rate_limit_overrides",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "CreatedByUserId",
                table: "system_configurations",
                type: "uuid",
                maxLength: 64,
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "user_id",
                table: "session_tracking_sessions",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "UserId",
                table: "rulespec_comments",
                type: "uuid",
                maxLength: 64,
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "CreatedByUserId",
                table: "prompt_versions",
                type: "uuid",
                maxLength: 64,
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "CreatedByUserId",
                table: "prompt_templates",
                type: "uuid",
                maxLength: 64,
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "ChangedByUserId",
                table: "prompt_audit_logs",
                type: "uuid",
                maxLength: 64,
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "CreatedByUserId",
                table: "play_records",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "UploadedByUserId",
                table: "pdf_documents",
                type: "uuid",
                maxLength: 64,
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "triggered_by_user_id",
                table: "mechanic_recalc_jobs",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "created_by_user_id",
                table: "live_game_sessions",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_agent_sessions_users_UserId",
                table: "agent_sessions",
                column: "UserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_catalog_sync_runs_users_triggered_by_user_id",
                table: "catalog_sync_runs",
                column: "triggered_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_document_collections_users_CreatedByUserId",
                table: "document_collections",
                column: "CreatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_enrichment_queue_entries_users_queued_by_user_id",
                table: "enrichment_queue_entries",
                column: "queued_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_invitation_tokens_users_invited_by_user_id",
                table: "invitation_tokens",
                column: "invited_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_live_game_sessions_users_created_by_user_id",
                table: "live_game_sessions",
                column: "created_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_recalc_jobs_users_triggered_by_user_id",
                table: "mechanic_recalc_jobs",
                column: "triggered_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_pdf_documents_users_UploadedByUserId",
                table: "pdf_documents",
                column: "UploadedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_photo_batch_uploads_users_user_id",
                table: "photo_batch_uploads",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_play_records_users_CreatedByUserId",
                table: "play_records",
                column: "CreatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_processing_jobs_users_user_id",
                table: "processing_jobs",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_prompt_audit_logs_users_ChangedByUserId",
                table: "prompt_audit_logs",
                column: "ChangedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_prompt_templates_users_CreatedByUserId",
                table: "prompt_templates",
                column: "CreatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_prompt_versions_users_CreatedByUserId",
                table: "prompt_versions",
                column: "CreatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ProposalMigrations_private_games_PrivateGameId",
                table: "ProposalMigrations",
                column: "PrivateGameId",
                principalTable: "private_games",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_rulespec_comments_users_UserId",
                table: "rulespec_comments",
                column: "UserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_session_tracking_participants_users_user_id",
                table: "session_tracking_participants",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_session_tracking_sessions_users_user_id",
                table: "session_tracking_sessions",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_share_links_users_creator_id",
                table: "share_links",
                column: "creator_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_system_configurations_users_CreatedByUserId",
                table: "system_configurations",
                column: "CreatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_system_configurations_users_UpdatedByUserId",
                table: "system_configurations",
                column: "UpdatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_user_rate_limit_overrides_users_created_by_admin_id",
                table: "user_rate_limit_overrides",
                column: "created_by_admin_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
