using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPlayerFindability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "FindableByName",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "consented_at",
                table: "session_players",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_game_night_invitations_responded_by_user_id",
                table: "game_night_invitations",
                column: "responded_by_user_id",
                filter: "responded_by_user_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_game_night_invitations_responded_by_user_id",
                table: "game_night_invitations");

            migrationBuilder.DropColumn(
                name: "FindableByName",
                table: "users");

            migrationBuilder.DropColumn(
                name: "consented_at",
                table: "session_players");
        }
    }
}
