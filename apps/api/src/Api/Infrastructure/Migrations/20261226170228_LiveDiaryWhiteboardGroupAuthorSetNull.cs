using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5515, gruppo C2: le voci del diario della partita live (live_session_diary_entries.author_id), la lavagna
    /// (whiteboard_states.last_modified_by) e la memoria del gruppo (group_memories.creator_id) restano agli altri
    /// quando chi le ha scritte cancella l'account: la colonna diventa nullable e riceve una chiave SET NULL verso users.
    /// </summary>
    /// <remarks>
    /// <para>
    /// L'ordine conta. Prima le colonne ammettono NULL; poi l'id di un utente che non c'è più, la costante del sistema
    /// (00000000-…-001) e l'id vuoto diventano NULL, come farà la chiave; le chiavi vengono per ultime, perché su una sola
    /// riga orfana fallirebbero con 23503 e la migrazione si fermerebbe. group_memories ha già il suo indice
    /// (ix_group_memories_creator_id), che la chiave usa.
    /// </para>
    /// <para>
    /// Il <c>Down</c> toglie le chiavi e gli indici, e lascia le colonne nullable: rimettere NOT NULL fallirebbe su ogni
    /// riga rimasta senza autore. I NULL scritti qui, o dalla chiave dopo, restano NULL.
    /// </para>
    /// </remarks>
    public partial class LiveDiaryWhiteboardGroupAuthorSetNull : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "last_modified_by",
                table: "whiteboard_states",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "author_id",
                table: "live_session_diary_entries",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "creator_id",
                table: "group_memories",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.CreateIndex(
                name: "IX_whiteboard_states_last_modified_by",
                table: "whiteboard_states",
                column: "last_modified_by");

            migrationBuilder.CreateIndex(
                name: "IX_live_session_diary_entries_author_id",
                table: "live_session_diary_entries",
                column: "author_id");

            // #5515: l'id di un utente che non c'è più, la costante del sistema e l'id vuoto diventano NULL, come farà la
            // chiave. Le righe restano.
            migrationBuilder.Sql("""
                UPDATE "group_memories" AS t SET "creator_id" = NULL
                WHERE t."creator_id" IS NOT NULL
                  AND (t."creator_id" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."creator_id"));
                """);
            migrationBuilder.Sql("""
                UPDATE "live_session_diary_entries" AS t SET "author_id" = NULL
                WHERE t."author_id" IS NOT NULL
                  AND (t."author_id" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."author_id"));
                """);
            migrationBuilder.Sql("""
                UPDATE "whiteboard_states" AS t SET "last_modified_by" = NULL
                WHERE t."last_modified_by" IS NOT NULL
                  AND (t."last_modified_by" IN ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000000')
                       OR NOT EXISTS (SELECT 1 FROM users AS u WHERE u."Id" = t."last_modified_by"));
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_group_memories_users_creator_id",
                table: "group_memories",
                column: "creator_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_live_session_diary_entries_users_author_id",
                table: "live_session_diary_entries",
                column: "author_id",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_whiteboard_states_users_last_modified_by",
                table: "whiteboard_states",
                column: "last_modified_by",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_group_memories_users_creator_id",
                table: "group_memories");

            migrationBuilder.DropForeignKey(
                name: "FK_live_session_diary_entries_users_author_id",
                table: "live_session_diary_entries");

            migrationBuilder.DropForeignKey(
                name: "FK_whiteboard_states_users_last_modified_by",
                table: "whiteboard_states");

            migrationBuilder.DropIndex(
                name: "IX_whiteboard_states_last_modified_by",
                table: "whiteboard_states");

            migrationBuilder.DropIndex(
                name: "IX_live_session_diary_entries_author_id",
                table: "live_session_diary_entries");
        }
    }
}
