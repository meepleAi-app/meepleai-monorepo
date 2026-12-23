using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5515, 1/3: chiavi esterne verso users per le colonne che restavano con l'id di un utente cancellato. CASCADE per
    /// ciò che è suo, SET NULL per le tracce che restano agli altri; il gate è
    /// UserReferenceColumnForeignKeyArchitectureTests. Prima di ogni chiave, le righe orfane che la chiave rifiuterebbe
    /// ricevono il trattamento che la chiave darà da qui in poi.
    /// </summary>
    public partial class AccountDeletionUserForeignKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_wikidata_cover_enrichment_attempts_acknowledged_by",
                table: "wikidata_cover_enrichment_attempts",
                column: "acknowledged_by");

            migrationBuilder.CreateIndex(
                name: "IX_wikidata_cover_enrichment_attempts_triggered_by_admin_user_~",
                table: "wikidata_cover_enrichment_attempts",
                column: "triggered_by_admin_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_translated_paragraphs_created_by",
                schema: "session_tracking",
                table: "translated_paragraphs",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "IX_ToolkitVersions_YankedBy",
                table: "ToolkitVersions",
                column: "YankedBy");

            migrationBuilder.CreateIndex(
                name: "IX_toolkits_owner_user_id",
                schema: "game_toolkit",
                table: "toolkits",
                column: "owner_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_staging_allowlist_added_by_user_id",
                table: "staging_allowlist",
                column: "added_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_staging_allowlist_deleted_by_user_id",
                table: "staging_allowlist",
                column: "deleted_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_shared_games_manual_cover_attested_by",
                table: "shared_games",
                column: "manual_cover_attested_by");

            migrationBuilder.CreateIndex(
                name: "IX_shared_games_modified_by",
                table: "shared_games",
                column: "modified_by");

            migrationBuilder.CreateIndex(
                name: "IX_shared_game_translations_created_by",
                table: "shared_game_translations",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "IX_shared_game_translations_deleted_by",
                table: "shared_game_translations",
                column: "deleted_by");

            migrationBuilder.CreateIndex(
                name: "IX_shared_game_translations_updated_by",
                table: "shared_game_translations",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "IX_shared_game_documents_approved_by",
                table: "shared_game_documents",
                column: "approved_by");

            migrationBuilder.CreateIndex(
                name: "IX_shared_game_delete_requests_reviewed_by",
                table: "shared_game_delete_requests",
                column: "reviewed_by");

            migrationBuilder.CreateIndex(
                name: "IX_share_requests_modified_by",
                table: "share_requests",
                column: "modified_by");

            migrationBuilder.CreateIndex(
                name: "IX_session_tracking_sessions_updated_by",
                table: "session_tracking_sessions",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "IX_session_snapshots_created_by_player_id",
                table: "session_snapshots",
                column: "created_by_player_id");

            migrationBuilder.CreateIndex(
                name: "IX_prompt_versions_ActivatedByUserId",
                table: "prompt_versions",
                column: "ActivatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_processing_queue_config_updated_by",
                table: "processing_queue_config",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "IX_pdf_documents_copyright_disclaimer_accepted_by",
                table: "pdf_documents",
                column: "copyright_disclaimer_accepted_by");

            migrationBuilder.CreateIndex(
                name: "IX_pdf_documents_updated_by",
                table: "pdf_documents",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "IX_model_change_logs_ChangedByUserId",
                table: "model_change_logs",
                column: "ChangedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_mechanic_claims_reviewed_by",
                table: "mechanic_claims",
                column: "reviewed_by");

            migrationBuilder.CreateIndex(
                name: "IX_mechanic_analyses_certified_by_user_id",
                table: "mechanic_analyses",
                column: "certified_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_mechanic_analyses_cost_cap_override_by",
                table: "mechanic_analyses",
                column: "cost_cap_override_by");

            migrationBuilder.CreateIndex(
                name: "IX_mechanic_analyses_suppressed_by",
                table: "mechanic_analyses",
                column: "suppressed_by");

            migrationBuilder.CreateIndex(
                name: "IX_LlmSystemConfigs_UpdatedByUserId",
                schema: "SystemConfiguration",
                table: "LlmSystemConfigs",
                column: "UpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_GameToolkits_ReviewedByUserId",
                table: "GameToolkits",
                column: "ReviewedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_gamebook_glossary_entries_created_by",
                schema: "session_tracking",
                table: "gamebook_glossary_entries",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "IX_gamebook_glossary_entries_updated_by",
                schema: "session_tracking",
                table: "gamebook_glossary_entries",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "IX_gamebook_campaign_sessions_created_by",
                schema: "session_tracking",
                table: "gamebook_campaign_sessions",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "IX_gamebook_campaign_sessions_owner_user_id",
                schema: "session_tracking",
                table: "gamebook_campaign_sessions",
                column: "owner_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_gamebook_campaign_sessions_updated_by",
                schema: "session_tracking",
                table: "gamebook_campaign_sessions",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "IX_game_reviews_UserId",
                table: "game_reviews",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_game_night_votes_voter_user_id",
                table: "game_night_votes",
                column: "voter_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_game_memories_owner_id",
                table: "game_memories",
                column: "owner_id");

            migrationBuilder.CreateIndex(
                name: "IX_game_cover_assignments_updated_by",
                table: "game_cover_assignments",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "IX_game_categories_updated_by",
                table: "game_categories",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "IX_game_books_updated_by",
                table: "game_books",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "IX_email_templates_last_modified_by",
                table: "email_templates",
                column: "last_modified_by");

            migrationBuilder.CreateIndex(
                name: "IX_certification_thresholds_config_updated_by_user_id",
                table: "certification_thresholds_config",
                column: "updated_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_catalog_seed_drafts_approved_by_user_id",
                table: "catalog_seed_drafts",
                column: "approved_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_BggImportQueue_RequestedByUserId",
                table: "BggImportQueue",
                column: "RequestedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_assistant_proposals_resolved_by",
                schema: "knowledge_base",
                table: "assistant_proposals",
                column: "resolved_by");

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "agent_feedback" AS t
                WHERE t."UserId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."UserId");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_agent_feedback_users_UserId",
                table: "agent_feedback",
                column: "UserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "analysis_feedback" AS t
                WHERE t."UserId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."UserId");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_analysis_feedback_users_UserId",
                table: "analysis_feedback",
                column: "UserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "knowledge_base"."assistant_proposals" AS t SET "resolved_by" = NULL
                WHERE t."resolved_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."resolved_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_assistant_proposals_users_resolved_by",
                schema: "knowledge_base",
                table: "assistant_proposals",
                column: "resolved_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "BggImportQueue" AS t SET "RequestedByUserId" = NULL
                WHERE t."RequestedByUserId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."RequestedByUserId");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_BggImportQueue_users_RequestedByUserId",
                table: "BggImportQueue",
                column: "RequestedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "catalog_seed_drafts" AS t SET "approved_by_user_id" = NULL
                WHERE t."approved_by_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."approved_by_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_catalog_seed_drafts_users_approved_by_user_id",
                table: "catalog_seed_drafts",
                column: "approved_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "certification_thresholds_config" AS t SET "updated_by_user_id" = NULL
                WHERE t."updated_by_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."updated_by_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_certification_thresholds_config_users_updated_by_user_id",
                table: "certification_thresholds_config",
                column: "updated_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "custom_rag_pipelines" AS t
                WHERE t."created_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_custom_rag_pipelines_users_created_by",
                table: "custom_rag_pipelines",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "email_queue_items" AS t
                WHERE t."user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_email_queue_items_users_user_id",
                table: "email_queue_items",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "email_templates" AS t SET "last_modified_by" = NULL
                WHERE t."last_modified_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."last_modified_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_email_templates_users_last_modified_by",
                table: "email_templates",
                column: "last_modified_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "game_books" AS t
                WHERE t."owner_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."owner_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_game_books_users_owner_user_id",
                table: "game_books",
                column: "owner_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "game_books" AS t SET "updated_by" = NULL
                WHERE t."updated_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."updated_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_game_books_users_updated_by",
                table: "game_books",
                column: "updated_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "game_categories" AS t SET "updated_by" = NULL
                WHERE t."updated_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."updated_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_game_categories_users_updated_by",
                table: "game_categories",
                column: "updated_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "game_cover_assignments" AS t SET "updated_by" = NULL
                WHERE t."updated_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."updated_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_game_cover_assignments_users_updated_by",
                table: "game_cover_assignments",
                column: "updated_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "game_memories" AS t
                WHERE t."owner_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."owner_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_game_memories_users_owner_id",
                table: "game_memories",
                column: "owner_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "game_night_playlists" AS t
                WHERE t."creator_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."creator_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_game_night_playlists_users_creator_user_id",
                table: "game_night_playlists",
                column: "creator_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "game_night_votes" AS t
                WHERE t."voter_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."voter_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_game_night_votes_users_voter_user_id",
                table: "game_night_votes",
                column: "voter_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "game_reviews" AS t
                WHERE t."UserId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."UserId");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_game_reviews_users_UserId",
                table: "game_reviews",
                column: "UserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "session_tracking"."gamebook_campaign_sessions" AS t
                WHERE t."created_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_gamebook_campaign_sessions_users_created_by",
                schema: "session_tracking",
                table: "gamebook_campaign_sessions",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "session_tracking"."gamebook_campaign_sessions" AS t
                WHERE t."owner_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."owner_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_gamebook_campaign_sessions_users_owner_user_id",
                schema: "session_tracking",
                table: "gamebook_campaign_sessions",
                column: "owner_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "session_tracking"."gamebook_campaign_sessions" AS t
                WHERE t."updated_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."updated_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_gamebook_campaign_sessions_users_updated_by",
                schema: "session_tracking",
                table: "gamebook_campaign_sessions",
                column: "updated_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "session_tracking"."gamebook_glossary_entries" AS t
                WHERE t."created_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_gamebook_glossary_entries_users_created_by",
                schema: "session_tracking",
                table: "gamebook_glossary_entries",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "session_tracking"."gamebook_glossary_entries" AS t
                WHERE t."updated_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."updated_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_gamebook_glossary_entries_users_updated_by",
                schema: "session_tracking",
                table: "gamebook_glossary_entries",
                column: "updated_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "GameToolkits" AS t SET "ReviewedByUserId" = NULL
                WHERE t."ReviewedByUserId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."ReviewedByUserId");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_GameToolkits_users_ReviewedByUserId",
                table: "GameToolkits",
                column: "ReviewedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "administration"."insight_feedback" AS t
                WHERE t."user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_insight_feedback_users_user_id",
                schema: "administration",
                table: "insight_feedback",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "knowledge_base"."kb_user_feedback" AS t
                WHERE t."user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_kb_user_feedback_users_user_id",
                schema: "knowledge_base",
                table: "kb_user_feedback",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "ledger_entries" AS t SET "CreatedByUserId" = NULL
                WHERE t."CreatedByUserId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."CreatedByUserId");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_ledger_entries_users_CreatedByUserId",
                table: "ledger_entries",
                column: "CreatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "SystemConfiguration"."LlmSystemConfigs" AS t SET "UpdatedByUserId" = NULL
                WHERE t."UpdatedByUserId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."UpdatedByUserId");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_LlmSystemConfigs_users_UpdatedByUserId",
                schema: "SystemConfiguration",
                table: "LlmSystemConfigs",
                column: "UpdatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "mechanic_analyses" AS t SET "certified_by_user_id" = NULL
                WHERE t."certified_by_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."certified_by_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_analyses_users_certified_by_user_id",
                table: "mechanic_analyses",
                column: "certified_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: i due vincoli chiedevano l'admin quando l'override o la soppressione sono applicati, e la UPDATE
            // qui sotto li violava (23514) su una riga di un admin già cancellato. Prima delle due UPDATE li si
            // rilassa: l'azione resta applicata senza autore. Lo stesso cambio lo porta la migrazione
            // RelaxMechanicAnalysisAuthorChecks, per un database che avesse applicato la prima versione di questa.
            migrationBuilder.DropCheckConstraint(
                name: "ck_mechanic_analyses_cost_cap_override_all_or_none",
                table: "mechanic_analyses");

            migrationBuilder.AddCheckConstraint(
                name: "ck_mechanic_analyses_cost_cap_override_all_or_none",
                table: "mechanic_analyses",
                sql: "(cost_cap_override_at IS NULL AND cost_cap_override_by IS NULL AND cost_cap_override_reason IS NULL) OR (cost_cap_override_at IS NOT NULL AND cost_cap_override_reason IS NOT NULL)");

            migrationBuilder.DropCheckConstraint(
                name: "ck_mechanic_analyses_suppression_completeness",
                table: "mechanic_analyses");

            migrationBuilder.AddCheckConstraint(
                name: "ck_mechanic_analyses_suppression_completeness",
                table: "mechanic_analyses",
                sql: "(is_suppressed = false AND suppressed_at IS NULL AND suppressed_by IS NULL AND suppression_reason IS NULL AND suppression_request_source IS NULL AND suppression_requested_at IS NULL) OR (is_suppressed = true AND suppressed_at IS NOT NULL AND suppression_reason IS NOT NULL)");

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "mechanic_analyses" AS t SET "cost_cap_override_by" = NULL
                WHERE t."cost_cap_override_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."cost_cap_override_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_analyses_users_cost_cap_override_by",
                table: "mechanic_analyses",
                column: "cost_cap_override_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "mechanic_analyses" AS t SET "suppressed_by" = NULL
                WHERE t."suppressed_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."suppressed_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_analyses_users_suppressed_by",
                table: "mechanic_analyses",
                column: "suppressed_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "mechanic_card_feedback" AS t
                WHERE t."user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_card_feedback_users_user_id",
                table: "mechanic_card_feedback",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "mechanic_claims" AS t SET "reviewed_by" = NULL
                WHERE t."reviewed_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."reviewed_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_mechanic_claims_users_reviewed_by",
                table: "mechanic_claims",
                column: "reviewed_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "model_change_logs" AS t SET "ChangedByUserId" = NULL
                WHERE t."ChangedByUserId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."ChangedByUserId");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_model_change_logs_users_ChangedByUserId",
                table: "model_change_logs",
                column: "ChangedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "notification_preferences" AS t
                WHERE t."UserId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."UserId");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_notification_preferences_users_UserId",
                table: "notification_preferences",
                column: "UserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "pdf_documents" AS t SET "copyright_disclaimer_accepted_by" = NULL
                WHERE t."copyright_disclaimer_accepted_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."copyright_disclaimer_accepted_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_pdf_documents_users_copyright_disclaimer_accepted_by",
                table: "pdf_documents",
                column: "copyright_disclaimer_accepted_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "pdf_documents" AS t SET "updated_by" = NULL
                WHERE t."updated_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."updated_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_pdf_documents_users_updated_by",
                table: "pdf_documents",
                column: "updated_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "processing_queue_config" AS t SET "updated_by" = NULL
                WHERE t."updated_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."updated_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_processing_queue_config_users_updated_by",
                table: "processing_queue_config",
                column: "updated_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "prompt_versions" AS t SET "ActivatedByUserId" = NULL
                WHERE t."ActivatedByUserId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."ActivatedByUserId");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_prompt_versions_users_ActivatedByUserId",
                table: "prompt_versions",
                column: "ActivatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "ProposalMigrations" AS t
                WHERE t."UserId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."UserId");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_ProposalMigrations_users_UserId",
                table: "ProposalMigrations",
                column: "UserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "session_checkpoints" AS t SET "CreatedBy" = NULL
                WHERE t."CreatedBy" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."CreatedBy");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_session_checkpoints_users_CreatedBy",
                table: "session_checkpoints",
                column: "CreatedBy",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "session_events" AS t SET "CreatedBy" = NULL
                WHERE t."CreatedBy" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."CreatedBy");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_session_events_users_CreatedBy",
                table: "session_events",
                column: "CreatedBy",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "session_snapshots" AS t SET "created_by_player_id" = NULL
                WHERE t."created_by_player_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by_player_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_session_snapshots_users_created_by_player_id",
                table: "session_snapshots",
                column: "created_by_player_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "session_tracking_sessions" AS t SET "updated_by" = NULL
                WHERE t."updated_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."updated_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_session_tracking_sessions_users_updated_by",
                table: "session_tracking_sessions",
                column: "updated_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "SessionNotes" AS t
                WHERE t."ParticipantId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."ParticipantId");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_SessionNotes_users_ParticipantId",
                table: "SessionNotes",
                column: "ParticipantId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "share_requests" AS t SET "modified_by" = NULL
                WHERE t."modified_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."modified_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_share_requests_users_modified_by",
                table: "share_requests",
                column: "modified_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "shared_game_delete_requests" AS t SET "reviewed_by" = NULL
                WHERE t."reviewed_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."reviewed_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_shared_game_delete_requests_users_reviewed_by",
                table: "shared_game_delete_requests",
                column: "reviewed_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "shared_game_documents" AS t SET "approved_by" = NULL
                WHERE t."approved_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."approved_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_shared_game_documents_users_approved_by",
                table: "shared_game_documents",
                column: "approved_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "shared_game_translations" AS t SET "created_by" = NULL
                WHERE t."created_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_shared_game_translations_users_created_by",
                table: "shared_game_translations",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "shared_game_translations" AS t SET "deleted_by" = NULL
                WHERE t."deleted_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."deleted_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_shared_game_translations_users_deleted_by",
                table: "shared_game_translations",
                column: "deleted_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "shared_game_translations" AS t SET "updated_by" = NULL
                WHERE t."updated_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."updated_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_shared_game_translations_users_updated_by",
                table: "shared_game_translations",
                column: "updated_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "shared_games" AS t SET "manual_cover_attested_by" = NULL
                WHERE t."manual_cover_attested_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."manual_cover_attested_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_shared_games_users_manual_cover_attested_by",
                table: "shared_games",
                column: "manual_cover_attested_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "shared_games" AS t SET "modified_by" = NULL
                WHERE t."modified_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."modified_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_shared_games_users_modified_by",
                table: "shared_games",
                column: "modified_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "slack_connections" AS t
                WHERE t."user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_slack_connections_users_user_id",
                table: "slack_connections",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "staging_allowlist" AS t SET "added_by_user_id" = NULL
                WHERE t."added_by_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."added_by_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_staging_allowlist_users_added_by_user_id",
                table: "staging_allowlist",
                column: "added_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "staging_allowlist" AS t SET "deleted_by_user_id" = NULL
                WHERE t."deleted_by_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."deleted_by_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_staging_allowlist_users_deleted_by_user_id",
                table: "staging_allowlist",
                column: "deleted_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "game_toolkit"."toolkits" AS t
                WHERE t."owner_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."owner_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_toolkits_users_owner_user_id",
                schema: "game_toolkit",
                table: "toolkits",
                column: "owner_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "ToolkitVersions" AS t SET "YankedBy" = NULL
                WHERE t."YankedBy" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."YankedBy");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_ToolkitVersions_users_YankedBy",
                table: "ToolkitVersions",
                column: "YankedBy",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "session_tracking"."translated_paragraphs" AS t
                WHERE t."created_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."created_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_translated_paragraphs_users_created_by",
                schema: "session_tracking",
                table: "translated_paragraphs",
                column: "created_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "user_ai_consents" AS t
                WHERE t."UserId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."UserId");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_user_ai_consents_users_UserId",
                table: "user_ai_consents",
                column: "UserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: le righe di un utente che non c'è più se ne vanno, come farà la chiave.
            migrationBuilder.Sql("""
                DELETE FROM "user_badges" AS t
                WHERE t."user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_user_badges_users_user_id",
                table: "user_badges",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "wikidata_cover_enrichment_attempts" AS t SET "acknowledged_by" = NULL
                WHERE t."acknowledged_by" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."acknowledged_by");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_wikidata_cover_enrichment_attempts_users_acknowledged_by",
                table: "wikidata_cover_enrichment_attempts",
                column: "acknowledged_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // #5515: l'id di un utente che non c'è più diventa NULL, come farà la chiave.
            migrationBuilder.Sql("""
                UPDATE "wikidata_cover_enrichment_attempts" AS t SET "triggered_by_admin_user_id" = NULL
                WHERE t."triggered_by_admin_user_id" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."triggered_by_admin_user_id");
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_wikidata_cover_enrichment_attempts_users_triggered_by_admin~",
                table: "wikidata_cover_enrichment_attempts",
                column: "triggered_by_admin_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Toglie chiavi e indici. Le righe orfane cancellate o messe a NULL da Up non tornano: di chi fossero non lo
            // dice più nessuno.
            migrationBuilder.DropForeignKey(
                name: "FK_agent_feedback_users_UserId",
                table: "agent_feedback");

            migrationBuilder.DropForeignKey(
                name: "FK_analysis_feedback_users_UserId",
                table: "analysis_feedback");

            migrationBuilder.DropForeignKey(
                name: "FK_assistant_proposals_users_resolved_by",
                schema: "knowledge_base",
                table: "assistant_proposals");

            migrationBuilder.DropForeignKey(
                name: "FK_BggImportQueue_users_RequestedByUserId",
                table: "BggImportQueue");

            migrationBuilder.DropForeignKey(
                name: "FK_catalog_seed_drafts_users_approved_by_user_id",
                table: "catalog_seed_drafts");

            migrationBuilder.DropForeignKey(
                name: "FK_certification_thresholds_config_users_updated_by_user_id",
                table: "certification_thresholds_config");

            migrationBuilder.DropForeignKey(
                name: "FK_custom_rag_pipelines_users_created_by",
                table: "custom_rag_pipelines");

            migrationBuilder.DropForeignKey(
                name: "FK_email_queue_items_users_user_id",
                table: "email_queue_items");

            migrationBuilder.DropForeignKey(
                name: "FK_email_templates_users_last_modified_by",
                table: "email_templates");

            migrationBuilder.DropForeignKey(
                name: "FK_game_books_users_owner_user_id",
                table: "game_books");

            migrationBuilder.DropForeignKey(
                name: "FK_game_books_users_updated_by",
                table: "game_books");

            migrationBuilder.DropForeignKey(
                name: "FK_game_categories_users_updated_by",
                table: "game_categories");

            migrationBuilder.DropForeignKey(
                name: "FK_game_cover_assignments_users_updated_by",
                table: "game_cover_assignments");

            migrationBuilder.DropForeignKey(
                name: "FK_game_memories_users_owner_id",
                table: "game_memories");

            migrationBuilder.DropForeignKey(
                name: "FK_game_night_playlists_users_creator_user_id",
                table: "game_night_playlists");

            migrationBuilder.DropForeignKey(
                name: "FK_game_night_votes_users_voter_user_id",
                table: "game_night_votes");

            migrationBuilder.DropForeignKey(
                name: "FK_game_reviews_users_UserId",
                table: "game_reviews");

            migrationBuilder.DropForeignKey(
                name: "FK_gamebook_campaign_sessions_users_created_by",
                schema: "session_tracking",
                table: "gamebook_campaign_sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_gamebook_campaign_sessions_users_owner_user_id",
                schema: "session_tracking",
                table: "gamebook_campaign_sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_gamebook_campaign_sessions_users_updated_by",
                schema: "session_tracking",
                table: "gamebook_campaign_sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_gamebook_glossary_entries_users_created_by",
                schema: "session_tracking",
                table: "gamebook_glossary_entries");

            migrationBuilder.DropForeignKey(
                name: "FK_gamebook_glossary_entries_users_updated_by",
                schema: "session_tracking",
                table: "gamebook_glossary_entries");

            migrationBuilder.DropForeignKey(
                name: "FK_GameToolkits_users_ReviewedByUserId",
                table: "GameToolkits");

            migrationBuilder.DropForeignKey(
                name: "FK_insight_feedback_users_user_id",
                schema: "administration",
                table: "insight_feedback");

            migrationBuilder.DropForeignKey(
                name: "FK_kb_user_feedback_users_user_id",
                schema: "knowledge_base",
                table: "kb_user_feedback");

            migrationBuilder.DropForeignKey(
                name: "FK_ledger_entries_users_CreatedByUserId",
                table: "ledger_entries");

            migrationBuilder.DropForeignKey(
                name: "FK_LlmSystemConfigs_users_UpdatedByUserId",
                schema: "SystemConfiguration",
                table: "LlmSystemConfigs");

            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_analyses_users_certified_by_user_id",
                table: "mechanic_analyses");

            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_analyses_users_cost_cap_override_by",
                table: "mechanic_analyses");

            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_analyses_users_suppressed_by",
                table: "mechanic_analyses");

            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_card_feedback_users_user_id",
                table: "mechanic_card_feedback");

            migrationBuilder.DropForeignKey(
                name: "FK_mechanic_claims_users_reviewed_by",
                table: "mechanic_claims");

            migrationBuilder.DropForeignKey(
                name: "FK_model_change_logs_users_ChangedByUserId",
                table: "model_change_logs");

            migrationBuilder.DropForeignKey(
                name: "FK_notification_preferences_users_UserId",
                table: "notification_preferences");

            migrationBuilder.DropForeignKey(
                name: "FK_pdf_documents_users_copyright_disclaimer_accepted_by",
                table: "pdf_documents");

            migrationBuilder.DropForeignKey(
                name: "FK_pdf_documents_users_updated_by",
                table: "pdf_documents");

            migrationBuilder.DropForeignKey(
                name: "FK_processing_queue_config_users_updated_by",
                table: "processing_queue_config");

            migrationBuilder.DropForeignKey(
                name: "FK_prompt_versions_users_ActivatedByUserId",
                table: "prompt_versions");

            migrationBuilder.DropForeignKey(
                name: "FK_ProposalMigrations_users_UserId",
                table: "ProposalMigrations");

            migrationBuilder.DropForeignKey(
                name: "FK_session_checkpoints_users_CreatedBy",
                table: "session_checkpoints");

            migrationBuilder.DropForeignKey(
                name: "FK_session_events_users_CreatedBy",
                table: "session_events");

            migrationBuilder.DropForeignKey(
                name: "FK_session_snapshots_users_created_by_player_id",
                table: "session_snapshots");

            migrationBuilder.DropForeignKey(
                name: "FK_session_tracking_sessions_users_updated_by",
                table: "session_tracking_sessions");

            migrationBuilder.DropForeignKey(
                name: "FK_SessionNotes_users_ParticipantId",
                table: "SessionNotes");

            migrationBuilder.DropForeignKey(
                name: "FK_share_requests_users_modified_by",
                table: "share_requests");

            migrationBuilder.DropForeignKey(
                name: "FK_shared_game_delete_requests_users_reviewed_by",
                table: "shared_game_delete_requests");

            migrationBuilder.DropForeignKey(
                name: "FK_shared_game_documents_users_approved_by",
                table: "shared_game_documents");

            migrationBuilder.DropForeignKey(
                name: "FK_shared_game_translations_users_created_by",
                table: "shared_game_translations");

            migrationBuilder.DropForeignKey(
                name: "FK_shared_game_translations_users_deleted_by",
                table: "shared_game_translations");

            migrationBuilder.DropForeignKey(
                name: "FK_shared_game_translations_users_updated_by",
                table: "shared_game_translations");

            migrationBuilder.DropForeignKey(
                name: "FK_shared_games_users_manual_cover_attested_by",
                table: "shared_games");

            migrationBuilder.DropForeignKey(
                name: "FK_shared_games_users_modified_by",
                table: "shared_games");

            migrationBuilder.DropForeignKey(
                name: "FK_slack_connections_users_user_id",
                table: "slack_connections");

            migrationBuilder.DropForeignKey(
                name: "FK_staging_allowlist_users_added_by_user_id",
                table: "staging_allowlist");

            migrationBuilder.DropForeignKey(
                name: "FK_staging_allowlist_users_deleted_by_user_id",
                table: "staging_allowlist");

            migrationBuilder.DropForeignKey(
                name: "FK_toolkits_users_owner_user_id",
                schema: "game_toolkit",
                table: "toolkits");

            migrationBuilder.DropForeignKey(
                name: "FK_ToolkitVersions_users_YankedBy",
                table: "ToolkitVersions");

            migrationBuilder.DropForeignKey(
                name: "FK_translated_paragraphs_users_created_by",
                schema: "session_tracking",
                table: "translated_paragraphs");

            migrationBuilder.DropForeignKey(
                name: "FK_user_ai_consents_users_UserId",
                table: "user_ai_consents");

            migrationBuilder.DropForeignKey(
                name: "FK_user_badges_users_user_id",
                table: "user_badges");

            migrationBuilder.DropForeignKey(
                name: "FK_wikidata_cover_enrichment_attempts_users_acknowledged_by",
                table: "wikidata_cover_enrichment_attempts");

            migrationBuilder.DropForeignKey(
                name: "FK_wikidata_cover_enrichment_attempts_users_triggered_by_admin~",
                table: "wikidata_cover_enrichment_attempts");

            migrationBuilder.DropIndex(
                name: "IX_wikidata_cover_enrichment_attempts_acknowledged_by",
                table: "wikidata_cover_enrichment_attempts");

            migrationBuilder.DropIndex(
                name: "IX_wikidata_cover_enrichment_attempts_triggered_by_admin_user_~",
                table: "wikidata_cover_enrichment_attempts");

            migrationBuilder.DropIndex(
                name: "IX_translated_paragraphs_created_by",
                schema: "session_tracking",
                table: "translated_paragraphs");

            migrationBuilder.DropIndex(
                name: "IX_ToolkitVersions_YankedBy",
                table: "ToolkitVersions");

            migrationBuilder.DropIndex(
                name: "IX_toolkits_owner_user_id",
                schema: "game_toolkit",
                table: "toolkits");

            migrationBuilder.DropIndex(
                name: "IX_staging_allowlist_added_by_user_id",
                table: "staging_allowlist");

            migrationBuilder.DropIndex(
                name: "IX_staging_allowlist_deleted_by_user_id",
                table: "staging_allowlist");

            migrationBuilder.DropIndex(
                name: "IX_shared_games_manual_cover_attested_by",
                table: "shared_games");

            migrationBuilder.DropIndex(
                name: "IX_shared_games_modified_by",
                table: "shared_games");

            migrationBuilder.DropIndex(
                name: "IX_shared_game_translations_created_by",
                table: "shared_game_translations");

            migrationBuilder.DropIndex(
                name: "IX_shared_game_translations_deleted_by",
                table: "shared_game_translations");

            migrationBuilder.DropIndex(
                name: "IX_shared_game_translations_updated_by",
                table: "shared_game_translations");

            migrationBuilder.DropIndex(
                name: "IX_shared_game_documents_approved_by",
                table: "shared_game_documents");

            migrationBuilder.DropIndex(
                name: "IX_shared_game_delete_requests_reviewed_by",
                table: "shared_game_delete_requests");

            migrationBuilder.DropIndex(
                name: "IX_share_requests_modified_by",
                table: "share_requests");

            migrationBuilder.DropIndex(
                name: "IX_session_tracking_sessions_updated_by",
                table: "session_tracking_sessions");

            migrationBuilder.DropIndex(
                name: "IX_session_snapshots_created_by_player_id",
                table: "session_snapshots");

            migrationBuilder.DropIndex(
                name: "IX_prompt_versions_ActivatedByUserId",
                table: "prompt_versions");

            migrationBuilder.DropIndex(
                name: "IX_processing_queue_config_updated_by",
                table: "processing_queue_config");

            migrationBuilder.DropIndex(
                name: "IX_pdf_documents_copyright_disclaimer_accepted_by",
                table: "pdf_documents");

            migrationBuilder.DropIndex(
                name: "IX_pdf_documents_updated_by",
                table: "pdf_documents");

            migrationBuilder.DropIndex(
                name: "IX_model_change_logs_ChangedByUserId",
                table: "model_change_logs");

            migrationBuilder.DropIndex(
                name: "IX_mechanic_claims_reviewed_by",
                table: "mechanic_claims");

            migrationBuilder.DropIndex(
                name: "IX_mechanic_analyses_certified_by_user_id",
                table: "mechanic_analyses");

            migrationBuilder.DropIndex(
                name: "IX_mechanic_analyses_cost_cap_override_by",
                table: "mechanic_analyses");

            migrationBuilder.DropIndex(
                name: "IX_mechanic_analyses_suppressed_by",
                table: "mechanic_analyses");

            migrationBuilder.DropIndex(
                name: "IX_LlmSystemConfigs_UpdatedByUserId",
                schema: "SystemConfiguration",
                table: "LlmSystemConfigs");

            migrationBuilder.DropIndex(
                name: "IX_GameToolkits_ReviewedByUserId",
                table: "GameToolkits");

            migrationBuilder.DropIndex(
                name: "IX_gamebook_glossary_entries_created_by",
                schema: "session_tracking",
                table: "gamebook_glossary_entries");

            migrationBuilder.DropIndex(
                name: "IX_gamebook_glossary_entries_updated_by",
                schema: "session_tracking",
                table: "gamebook_glossary_entries");

            migrationBuilder.DropIndex(
                name: "IX_gamebook_campaign_sessions_created_by",
                schema: "session_tracking",
                table: "gamebook_campaign_sessions");

            migrationBuilder.DropIndex(
                name: "IX_gamebook_campaign_sessions_owner_user_id",
                schema: "session_tracking",
                table: "gamebook_campaign_sessions");

            migrationBuilder.DropIndex(
                name: "IX_gamebook_campaign_sessions_updated_by",
                schema: "session_tracking",
                table: "gamebook_campaign_sessions");

            migrationBuilder.DropIndex(
                name: "IX_game_reviews_UserId",
                table: "game_reviews");

            migrationBuilder.DropIndex(
                name: "IX_game_night_votes_voter_user_id",
                table: "game_night_votes");

            migrationBuilder.DropIndex(
                name: "IX_game_memories_owner_id",
                table: "game_memories");

            migrationBuilder.DropIndex(
                name: "IX_game_cover_assignments_updated_by",
                table: "game_cover_assignments");

            migrationBuilder.DropIndex(
                name: "IX_game_categories_updated_by",
                table: "game_categories");

            migrationBuilder.DropIndex(
                name: "IX_game_books_updated_by",
                table: "game_books");

            migrationBuilder.DropIndex(
                name: "IX_email_templates_last_modified_by",
                table: "email_templates");

            migrationBuilder.DropIndex(
                name: "IX_certification_thresholds_config_updated_by_user_id",
                table: "certification_thresholds_config");

            migrationBuilder.DropIndex(
                name: "IX_catalog_seed_drafts_approved_by_user_id",
                table: "catalog_seed_drafts");

            migrationBuilder.DropIndex(
                name: "IX_BggImportQueue_RequestedByUserId",
                table: "BggImportQueue");

            migrationBuilder.DropIndex(
                name: "IX_assistant_proposals_resolved_by",
                schema: "knowledge_base",
                table: "assistant_proposals");

            // #5515: i due vincoli tornano stretti per le scritture nuove. NOT VALID: una soppressione o un override
            // rimasti senza autore dopo una cancellazione non lo ritrovano, e non devono fermare il ritorno indietro.
            migrationBuilder.Sql("""
                ALTER TABLE mechanic_analyses DROP CONSTRAINT IF EXISTS ck_mechanic_analyses_cost_cap_override_all_or_none;
                ALTER TABLE mechanic_analyses ADD CONSTRAINT ck_mechanic_analyses_cost_cap_override_all_or_none CHECK ((cost_cap_override_at IS NULL AND cost_cap_override_by IS NULL AND cost_cap_override_reason IS NULL) OR (cost_cap_override_at IS NOT NULL AND cost_cap_override_by IS NOT NULL AND cost_cap_override_reason IS NOT NULL)) NOT VALID;
                ALTER TABLE mechanic_analyses DROP CONSTRAINT IF EXISTS ck_mechanic_analyses_suppression_completeness;
                ALTER TABLE mechanic_analyses ADD CONSTRAINT ck_mechanic_analyses_suppression_completeness CHECK ((is_suppressed = false AND suppressed_at IS NULL AND suppressed_by IS NULL AND suppression_reason IS NULL AND suppression_request_source IS NULL AND suppression_requested_at IS NULL) OR (is_suppressed = true AND suppressed_at IS NOT NULL AND suppressed_by IS NOT NULL AND suppression_reason IS NOT NULL)) NOT VALID;
                """);
        }
    }
}
