using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #4251, the part it took over from #4210: the contract of slice 6 of ADR-095 (#4169). <c>app_budgets</c> has
    /// had no reader nor writer since slice 6e (PR #4211); <c>LlmSystemConfigs.FallbackChainJson</c> stopped steering
    /// anything with PR #4199 (the real fallback order comes from the model catalog), and leaves the entity, the
    /// command, the validator and the DTO in this same change; the <c>KB:Game:{id}:Settings</c> rows of
    /// <c>system_configurations</c> have been neither written nor read since slice 6d (PR #4205). The three PRs are
    /// on <c>main</c> since the release of 2026-11-04 (#4892, #4897). The release there still returns the column in
    /// the DTO of <c>GET /admin/llm/config</c>: the drop does not wait for a release because no environment runs
    /// one against this schema (#4428), as in #4973. <c>Down</c> recreates the table empty and the column with its
    /// default, and does not bring the rows back.
    /// </summary>
    public partial class DropAppBudgetsAndFallbackChain : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("-- safe: drop app_budgets and LlmSystemConfigs.FallbackChainJson, contract of slice 6 of ADR-095 (#4169, #4210, #4251); app_budgets has no reader nor writer since PR #4211 and its mapping leaves in this same change; FallbackChainJson steers nothing since PR #4199, and entity, command, validator and DTO lose it in this same change; the release carrying them (#4892, #4897, 2026-11-04) still returns the column in the DTO, but no environment runs a release against this schema: deploy-staging.yml is disabled and the Hetzner host is closed (#4428) (release-promotion.md §5)");
            migrationBuilder.Sql("DELETE FROM system_configurations WHERE \"Key\" LIKE 'KB:Game:%:Settings';");

            migrationBuilder.DropTable(
                name: "app_budgets");

            migrationBuilder.DropColumn(
                name: "FallbackChainJson",
                schema: "SystemConfiguration",
                table: "LlmSystemConfigs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FallbackChainJson",
                schema: "SystemConfiguration",
                table: "LlmSystemConfigs",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");

            migrationBuilder.CreateTable(
                name: "app_budgets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    alert_threshold_pct = table.Column<int>(type: "integer", nullable: false, defaultValue: 80),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()"),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    critical_threshold_pct = table.Column<int>(type: "integer", nullable: false, defaultValue: 95),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    monthly_limit_amount = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: false),
                    monthly_limit_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()"),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_app_budgets", x => x.id);
                    table.CheckConstraint("ck_app_budgets_alert_below_critical", "alert_threshold_pct < critical_threshold_pct");
                    table.CheckConstraint("ck_app_budgets_monthly_limit_positive", "monthly_limit_amount > 0");
                });
        }
    }
}
