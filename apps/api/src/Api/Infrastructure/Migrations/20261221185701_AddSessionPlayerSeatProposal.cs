using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSessionPlayerSeatProposal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "declined_by_user_id",
                table: "session_players",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "proposed_at",
                table: "session_players",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "proposed_user_id",
                table: "session_players",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_session_players_declined_by_user_id",
                table: "session_players",
                column: "declined_by_user_id",
                filter: "declined_by_user_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_session_players_proposed_user_id",
                table: "session_players",
                column: "proposed_user_id",
                filter: "proposed_user_id IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_session_players_users_declined_by_user_id",
                table: "session_players",
                column: "declined_by_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_session_players_users_proposed_user_id",
                table: "session_players",
                column: "proposed_user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_session_players_users_declined_by_user_id",
                table: "session_players");

            migrationBuilder.DropForeignKey(
                name: "FK_session_players_users_proposed_user_id",
                table: "session_players");

            migrationBuilder.DropIndex(
                name: "ix_session_players_declined_by_user_id",
                table: "session_players");

            migrationBuilder.DropIndex(
                name: "ix_session_players_proposed_user_id",
                table: "session_players");

            migrationBuilder.DropColumn(
                name: "declined_by_user_id",
                table: "session_players");

            migrationBuilder.DropColumn(
                name: "proposed_at",
                table: "session_players");

            migrationBuilder.DropColumn(
                name: "proposed_user_id",
                table: "session_players");
        }
    }
}
