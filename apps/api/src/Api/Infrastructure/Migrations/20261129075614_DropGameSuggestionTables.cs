using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5183: contract of <c>invitation_game_suggestions</c> and <c>game_suggestions</c>, the second half of #5174. The
    /// first half (PR #5184) removed every reader and writer of the games suggested with an invitation, and left only
    /// the EF mapping, which leaves in this same change. The release carrying PR #5184 (PR #5200) maps both tables
    /// but never queries them. <c>Down</c> recreates them empty.
    /// </summary>
    public partial class DropGameSuggestionTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("-- safe: drop invitation_game_suggestions and game_suggestions, contract of #5174 (#5183); no code reads or writes them since the first half (PR #5184), whose remaining mapping leaves in this same change; the release carrying PR #5184 (PR #5200, on main as a4bc9ef3cb) maps both tables but never queries them, and no query includes the InvitationTokenEntity.GameSuggestions navigation (release-promotion.md §5)");
            migrationBuilder.DropTable(
                name: "game_suggestions");

            migrationBuilder.DropTable(
                name: "invitation_game_suggestions");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "game_suggestions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    suggested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    game_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_accepted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    is_dismissed = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    source = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_game_suggestions", x => x.id);
                    table.ForeignKey(
                        name: "FK_game_suggestions_users_suggested_by_user_id",
                        column: x => x.suggested_by_user_id,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_game_suggestions_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "invitation_game_suggestions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    invitation_token_id = table.Column<Guid>(type: "uuid", nullable: false),
                    game_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_invitation_game_suggestions", x => x.id);
                    table.ForeignKey(
                        name: "FK_invitation_game_suggestions_invitation_tokens_invitation_to~",
                        column: x => x.invitation_token_id,
                        principalTable: "invitation_tokens",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_game_suggestions_suggested_by_user_id",
                table: "game_suggestions",
                column: "suggested_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_GameSuggestions_UserId",
                table: "game_suggestions",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_GameSuggestions_UserId_GameId",
                table: "game_suggestions",
                columns: new[] { "user_id", "game_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GameSuggestions_UserId_Status",
                table: "game_suggestions",
                columns: new[] { "user_id", "is_dismissed", "is_accepted" });

            migrationBuilder.CreateIndex(
                name: "IX_InvitationGameSuggestions_InvitationTokenId",
                table: "invitation_game_suggestions",
                column: "invitation_token_id");

            migrationBuilder.CreateIndex(
                name: "IX_InvitationGameSuggestions_TokenId_GameId",
                table: "invitation_game_suggestions",
                columns: new[] { "invitation_token_id", "game_id" },
                unique: true);
        }
    }
}
