using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPrivateGameToSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "private_game_id",
                table: "live_game_sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "GameId",
                table: "GameSessions",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "PrivateGameId",
                table: "GameSessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_live_game_sessions_private_game_status",
                table: "live_game_sessions",
                columns: new[] { "private_game_id", "status" },
                filter: "private_game_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_live_game_sessions_single_game_source",
                table: "live_game_sessions",
                sql: "game_id IS NULL OR private_game_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_GameSessions_PrivateGameId",
                table: "GameSessions",
                column: "PrivateGameId",
                filter: "\"PrivateGameId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_GameSessions_SingleGameSource",
                table: "GameSessions",
                sql: "\"GameId\" IS NULL OR \"PrivateGameId\" IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_GameSessions_private_games_PrivateGameId",
                table: "GameSessions",
                column: "PrivateGameId",
                principalTable: "private_games",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_live_game_sessions_private_games_private_game_id",
                table: "live_game_sessions",
                column: "private_game_id",
                principalTable: "private_games",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_GameSessions_private_games_PrivateGameId",
                table: "GameSessions");

            migrationBuilder.DropForeignKey(
                name: "FK_live_game_sessions_private_games_private_game_id",
                table: "live_game_sessions");

            migrationBuilder.DropIndex(
                name: "ix_live_game_sessions_private_game_status",
                table: "live_game_sessions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_live_game_sessions_single_game_source",
                table: "live_game_sessions");

            migrationBuilder.DropIndex(
                name: "IX_GameSessions_PrivateGameId",
                table: "GameSessions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_GameSessions_SingleGameSource",
                table: "GameSessions");

            migrationBuilder.DropColumn(
                name: "private_game_id",
                table: "live_game_sessions");

            migrationBuilder.DropColumn(
                name: "PrivateGameId",
                table: "GameSessions");

            // #5315: a GameSession of a game on a private game has no shared game (GameId null). The default below is
            // not a shared game either, so the foreign key to shared_games rejects it and the whole Down rolls back:
            // delete or archive those rows ("GameId" IS NULL) before rolling this back. Their history is lost with them.
            migrationBuilder.AlterColumn<Guid>(
                name: "GameId",
                table: "GameSessions",
                type: "uuid",
                nullable: false,
                defaultValue: Guid.Empty,   // S4581: la forma generata dallo scaffolder non passa l'analizzatore
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
