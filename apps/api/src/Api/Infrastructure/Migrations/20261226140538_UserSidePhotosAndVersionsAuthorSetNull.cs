using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5515, gruppo C1: le foto delle serate (game_night_photos.UploadedByUserId) e delle partite
    /// (play_record_photos.UploadedByUserId), le versioni delle partite (play_record_versions.CreatedByUserId) e gli
    /// snapshot del tavolo (vision_snapshots.user_id) restano agli altri quando chi le ha scritte cancella l'account: la
    /// colonna diventa nullable e riceve una chiave SET NULL verso users.
    /// </summary>
    /// <remarks>
    /// <para>
    /// L'ordine conta. Prima le colonne ammettono NULL; poi l'id di un utente che non c'è più, la costante del sistema
    /// (00000000-…-001) e l'id vuoto diventano NULL, come farà la chiave; le chiavi vengono per ultime, perché su una sola
    /// riga orfana fallirebbero con 23503 e la migrazione si fermerebbe. Il file di una foto resta con la sua riga.
    /// </para>
    /// <para>
    /// Il <c>Down</c> toglie le chiavi e gli indici, e lascia le colonne nullable: rimettere NOT NULL fallirebbe su ogni
    /// riga rimasta senza autore. I NULL scritti qui, o dalla chiave dopo, restano NULL.
    /// </para>
    /// </remarks>
    public partial class UserSidePhotosAndVersionsAuthorSetNull : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "user_id",
                table: "vision_snapshots",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "CreatedByUserId",
                table: "play_record_versions",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "UploadedByUserId",
                table: "play_record_photos",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "UploadedByUserId",
                table: "game_night_photos",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.CreateIndex(
                name: "IX_vision_snapshots_user_id",
                table: "vision_snapshots",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_play_record_versions_CreatedByUserId",
                table: "play_record_versions",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_play_record_photos_UploadedByUserId",
                table: "play_record_photos",
                column: "UploadedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_game_night_photos_UploadedByUserId",
                table: "game_night_photos",
                column: "UploadedByUserId");

            // #5515: l'id di un utente che non c'è più, la costante del sistema e l'id vuoto diventano NULL, come farà la
            // chiave. Le righe restano.
            migrationBuilder.Sql("""
                UPDATE "game_night_photos" AS t SET "UploadedByUserId" = NULL
                WHERE t."UploadedByUserId" IS NOT NULL
                  AND (t."UploadedByUserId" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."UploadedByUserId"));
                """);
            migrationBuilder.Sql("""
                UPDATE "play_record_photos" AS t SET "UploadedByUserId" = NULL
                WHERE t."UploadedByUserId" IS NOT NULL
                  AND (t."UploadedByUserId" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."UploadedByUserId"));
                """);
            migrationBuilder.Sql("""
                UPDATE "play_record_versions" AS t SET "CreatedByUserId" = NULL
                WHERE t."CreatedByUserId" IS NOT NULL
                  AND (t."CreatedByUserId" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."CreatedByUserId"));
                """);
            migrationBuilder.Sql("""
                UPDATE "vision_snapshots" AS t SET "user_id" = NULL
                WHERE t."user_id" IS NOT NULL
                  AND (t."user_id" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."user_id"));
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_game_night_photos_users_UploadedByUserId",
                table: "game_night_photos",
                column: "UploadedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_play_record_photos_users_UploadedByUserId",
                table: "play_record_photos",
                column: "UploadedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_play_record_versions_users_CreatedByUserId",
                table: "play_record_versions",
                column: "CreatedByUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_vision_snapshots_users_user_id",
                table: "vision_snapshots",
                column: "user_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        /// <remarks>
        /// Le colonne restano nullable: NOT NULL fallirebbe su una riga senza autore, e i NULL restano NULL.
        /// </remarks>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_game_night_photos_users_UploadedByUserId",
                table: "game_night_photos");

            migrationBuilder.DropForeignKey(
                name: "FK_play_record_photos_users_UploadedByUserId",
                table: "play_record_photos");

            migrationBuilder.DropForeignKey(
                name: "FK_play_record_versions_users_CreatedByUserId",
                table: "play_record_versions");

            migrationBuilder.DropForeignKey(
                name: "FK_vision_snapshots_users_user_id",
                table: "vision_snapshots");

            migrationBuilder.DropIndex(
                name: "IX_vision_snapshots_user_id",
                table: "vision_snapshots");

            migrationBuilder.DropIndex(
                name: "IX_play_record_versions_CreatedByUserId",
                table: "play_record_versions");

            migrationBuilder.DropIndex(
                name: "IX_play_record_photos_UploadedByUserId",
                table: "play_record_photos");

            migrationBuilder.DropIndex(
                name: "IX_game_night_photos_UploadedByUserId",
                table: "game_night_photos");
        }
    }
}
