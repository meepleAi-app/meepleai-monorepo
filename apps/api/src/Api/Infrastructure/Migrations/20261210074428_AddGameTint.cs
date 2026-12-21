using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddGameTint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "tint_auto",
                table: "shared_games",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "tint_override",
                table: "shared_games",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tint_source_key",
                table: "shared_games",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "chk_shared_games_tint_auto",
                table: "shared_games",
                sql: "tint_auto IS NULL OR (tint_auto >= 0 AND tint_auto <= 7)");

            migrationBuilder.AddCheckConstraint(
                name: "chk_shared_games_tint_override",
                table: "shared_games",
                sql: "tint_override IS NULL OR (tint_override >= 0 AND tint_override <= 7)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "chk_shared_games_tint_auto",
                table: "shared_games");

            migrationBuilder.DropCheckConstraint(
                name: "chk_shared_games_tint_override",
                table: "shared_games");

            migrationBuilder.DropColumn(
                name: "tint_auto",
                table: "shared_games");

            migrationBuilder.DropColumn(
                name: "tint_override",
                table: "shared_games");

            migrationBuilder.DropColumn(
                name: "tint_source_key",
                table: "shared_games");
        }
    }
}
