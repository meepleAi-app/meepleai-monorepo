using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #4251: contract of the token system of Administration, retired by #4212. The second delivery (PR #4261)
    /// removed every reader and writer of <c>token_tiers</c> and <c>user_token_usage</c>, and left the EF mapping,
    /// which leaves in this same change; the drop takes <c>token_tiers.max_agents_created</c> with it (#4138, #4173).
    /// The first delivery (PR #4254) stopped reading the <c>ChatHistory:*</c>, <c>GameLibrary:*</c> and
    /// <c>LibraryLimits:*</c> rows of <c>system_configurations</c>, which go too. Both deliveries are on <c>main</c>
    /// since the release of 2026-11-04 (#4892, #4897). <c>Down</c> recreates the two tables empty, and does not
    /// bring the rows back.
    /// </summary>
    public partial class DropTokenSystemTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("-- safe: drop token_tiers and user_token_usage, contract of #4212 (#4251); no code reads or writes them since PR #4261, whose remaining mapping leaves in this same change; the release carrying it (#4892, #4897, 2026-11-04) maps both tables but never queries them, and neither has a foreign key in or out; no environment runs an older release against this schema (#4428) (release-promotion.md §5)");
            migrationBuilder.Sql("DELETE FROM system_configurations WHERE \"Key\" LIKE 'ChatHistory:%' OR \"Key\" LIKE 'GameLibrary:%' OR \"Key\" LIKE 'LibraryLimits:%';");

            migrationBuilder.DropTable(
                name: "token_tiers");

            migrationBuilder.DropTable(
                name: "user_token_usage");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "token_tiers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    daily_credits_limit = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    max_agents_created = table.Column<int>(type: "integer", nullable: false),
                    max_collection_size = table.Column<int>(type: "integer", nullable: false),
                    max_pdf_uploads_per_month = table.Column<int>(type: "integer", nullable: false),
                    messages_per_day = table.Column<int>(type: "integer", nullable: false),
                    tokens_per_day = table.Column<int>(type: "integer", nullable: false),
                    tokens_per_month = table.Column<int>(type: "integer", nullable: false),
                    weekly_credits_limit = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    cost_per_extra_token = table.Column<decimal>(type: "numeric(10,6)", precision: 18, scale: 6, nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    monthly_fee = table.Column<decimal>(type: "numeric(10,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_token_tiers", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "user_token_usage",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    cost = table.Column<decimal>(type: "numeric(10,2)", precision: 18, scale: 4, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    daily_credits_used = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    history = table.Column<string>(type: "jsonb", nullable: false),
                    is_blocked = table.Column<bool>(type: "boolean", nullable: false),
                    is_near_limit = table.Column<bool>(type: "boolean", nullable: false),
                    last_daily_reset = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_reset = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_weekly_reset = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    messages_count = table.Column<int>(type: "integer", nullable: false),
                    tier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tokens_used = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warnings = table.Column<string>(type: "jsonb", nullable: false),
                    weekly_credits_used = table.Column<decimal>(type: "numeric(18,2)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_token_usage", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_token_tiers_is_active",
                table: "token_tiers",
                column: "is_active");

            migrationBuilder.CreateIndex(
                name: "IX_token_tiers_name",
                table: "token_tiers",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_user_token_usage_last_reset",
                table: "user_token_usage",
                column: "last_reset");

            migrationBuilder.CreateIndex(
                name: "IX_user_token_usage_tier_id",
                table: "user_token_usage",
                column: "tier_id");

            migrationBuilder.CreateIndex(
                name: "IX_user_token_usage_user_id",
                table: "user_token_usage",
                column: "user_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserTokenUsage_TierId_IsBlocked",
                table: "user_token_usage",
                columns: new[] { "tier_id", "is_blocked" });

            migrationBuilder.CreateIndex(
                name: "IX_UserTokenUsage_UserId_TokensUsed",
                table: "user_token_usage",
                columns: new[] { "user_id", "tokens_used" });
        }
    }
}
