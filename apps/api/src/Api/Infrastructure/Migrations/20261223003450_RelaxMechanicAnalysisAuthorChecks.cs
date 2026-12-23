using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RelaxMechanicAnalysisAuthorChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // #5515: cost_cap_override_by e suppressed_by hanno una chiave SET NULL verso users (20261222211417). I
            // due vincoli chiedevano l'admin quando l'override o la soppressione sono applicati, e la cancellazione di
            // quell'admin si fermava con 23514. Ora chiedono l'ora e la ragione, non chi. Su un database nuovo
            // 20261222211417 li ha già rilassati, e qui li si riscrive uguali; su uno che aveva applicato la sua prima
            // versione arrivano rilassati qui.
            migrationBuilder.DropCheckConstraint(
                name: "ck_mechanic_analyses_cost_cap_override_all_or_none",
                table: "mechanic_analyses");

            migrationBuilder.DropCheckConstraint(
                name: "ck_mechanic_analyses_suppression_completeness",
                table: "mechanic_analyses");

            migrationBuilder.AddCheckConstraint(
                name: "ck_mechanic_analyses_cost_cap_override_all_or_none",
                table: "mechanic_analyses",
                sql: "(cost_cap_override_at IS NULL AND cost_cap_override_by IS NULL AND cost_cap_override_reason IS NULL) OR (cost_cap_override_at IS NOT NULL AND cost_cap_override_reason IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_mechanic_analyses_suppression_completeness",
                table: "mechanic_analyses",
                sql: "(is_suppressed = false AND suppressed_at IS NULL AND suppressed_by IS NULL AND suppression_reason IS NULL AND suppression_request_source IS NULL AND suppression_requested_at IS NULL) OR (is_suppressed = true AND suppressed_at IS NOT NULL AND suppression_reason IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // #5515: i vincoli tornano stretti per le scritture nuove. NOT VALID: una soppressione o un override rimasti
            // senza autore dopo una cancellazione non lo ritrovano, e non devono fermare il ritorno indietro. La forma
            // che EF genera (DROP + ADD CHECK) li convaliderebbe su ogni riga, e si fermerebbe su quelle.
            migrationBuilder.Sql("""
                ALTER TABLE mechanic_analyses DROP CONSTRAINT IF EXISTS ck_mechanic_analyses_cost_cap_override_all_or_none;
                ALTER TABLE mechanic_analyses ADD CONSTRAINT ck_mechanic_analyses_cost_cap_override_all_or_none CHECK ((cost_cap_override_at IS NULL AND cost_cap_override_by IS NULL AND cost_cap_override_reason IS NULL) OR (cost_cap_override_at IS NOT NULL AND cost_cap_override_by IS NOT NULL AND cost_cap_override_reason IS NOT NULL)) NOT VALID;
                ALTER TABLE mechanic_analyses DROP CONSTRAINT IF EXISTS ck_mechanic_analyses_suppression_completeness;
                ALTER TABLE mechanic_analyses ADD CONSTRAINT ck_mechanic_analyses_suppression_completeness CHECK ((is_suppressed = false AND suppressed_at IS NULL AND suppressed_by IS NULL AND suppression_reason IS NULL AND suppression_request_source IS NULL AND suppression_requested_at IS NULL) OR (is_suppressed = true AND suppressed_at IS NOT NULL AND suppressed_by IS NOT NULL AND suppression_reason IS NOT NULL)) NOT VALID;
                """);
        }
    }
}
