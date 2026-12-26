using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5515, gruppo I: gamebook_session_book_progress (il progresso per libro di una campagna) e gamebook_photo_artifacts
    /// (le foto delle pagine) ricevono chiavi CASCADE verso la campagna (gamebook_campaign_sessions) e verso il libro
    /// (game_books). Se ne vanno con loro, e quindi con l'account che porta via le campagne e i libri personali.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Prima di ogni chiave, e prima degli indici, si cancellano le righe orfane: quelle la cui campagna o il cui libro non
    /// c'è più, come farà la chiave. Su una sola riga così la chiave fallirebbe, e la migrazione si fermerebbe con 23503. Le
    /// lasciava la cascata da users, che toglieva campagne e libri e non sapeva di loro. Una campagna o un libro cancellati
    /// logicamente ci sono ancora: le loro righe restano.
    /// </para>
    /// <para>
    /// Il file su storage di una foto orfana (s3_key) resta: una migrazione non parla con lo storage, e nessun job di
    /// scadenza lo raccoglie (IGamebookPhotoArtifactRepository.ListExpiredAsync non ha chiamanti). Le foto che la cascata
    /// toglierà d'ora in poi con un account hanno il file cancellato dopo il commit
    /// (DeleteDepartingUserGamebookPhotoFilesCommand).
    /// </para>
    /// <para>
    /// Le chiavi verso la campagna usano gli indici che ci sono già, con la campagna in testa
    /// (ix_gamebook_photo_artifacts_campaign_id, ux_session_book_progress_campaign_book); per il libro se ne crea uno per
    /// tabella. Chi scrive progresso e foto con un libro scelto dal client (UpdateGamebookProgressHandler,
    /// UploadGamebookPhotoCommandHandler, TranslateGamebookSegmentQueryHandler) risponde 404 a un libro che non c'è: con la
    /// chiave sarebbe un 23503.
    /// </para>
    /// <para>
    /// Il <c>Down</c> toglie le chiavi e gli indici. Le righe cancellate restano cancellate.
    /// </para>
    /// </remarks>
    public partial class GamebookProgressAndPhotosCascade : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM session_tracking.gamebook_session_book_progress AS t
                WHERE NOT EXISTS (SELECT 1 FROM session_tracking.gamebook_campaign_sessions AS c
                                  WHERE c.id = t.campaign_session_id)
                   OR NOT EXISTS (SELECT 1 FROM public.game_books AS b WHERE b.id = t.game_book_id);
                """);

            migrationBuilder.Sql("""
                DELETE FROM session_tracking.gamebook_photo_artifacts AS t
                WHERE NOT EXISTS (SELECT 1 FROM session_tracking.gamebook_campaign_sessions AS c
                                  WHERE c.id = t.campaign_id)
                   OR NOT EXISTS (SELECT 1 FROM public.game_books AS b WHERE b.id = t.game_book_id);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_gamebook_session_book_progress_game_book_id",
                schema: "session_tracking",
                table: "gamebook_session_book_progress",
                column: "game_book_id");

            migrationBuilder.CreateIndex(
                name: "IX_gamebook_photo_artifacts_game_book_id",
                schema: "session_tracking",
                table: "gamebook_photo_artifacts",
                column: "game_book_id");

            migrationBuilder.AddForeignKey(
                name: "FK_gamebook_photo_artifacts_game_books_game_book_id",
                schema: "session_tracking",
                table: "gamebook_photo_artifacts",
                column: "game_book_id",
                principalTable: "game_books",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_gamebook_photo_artifacts_gamebook_campaign_sessions_campaig~",
                schema: "session_tracking",
                table: "gamebook_photo_artifacts",
                column: "campaign_id",
                principalSchema: "session_tracking",
                principalTable: "gamebook_campaign_sessions",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_gamebook_session_book_progress_game_books_game_book_id",
                schema: "session_tracking",
                table: "gamebook_session_book_progress",
                column: "game_book_id",
                principalTable: "game_books",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_gamebook_session_book_progress_gamebook_campaign_sessions_c~",
                schema: "session_tracking",
                table: "gamebook_session_book_progress",
                column: "campaign_session_id",
                principalSchema: "session_tracking",
                principalTable: "gamebook_campaign_sessions",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_gamebook_photo_artifacts_game_books_game_book_id",
                schema: "session_tracking",
                table: "gamebook_photo_artifacts");

            migrationBuilder.DropForeignKey(
                name: "FK_gamebook_photo_artifacts_gamebook_campaign_sessions_campaig~",
                schema: "session_tracking",
                table: "gamebook_photo_artifacts");

            migrationBuilder.DropForeignKey(
                name: "FK_gamebook_session_book_progress_game_books_game_book_id",
                schema: "session_tracking",
                table: "gamebook_session_book_progress");

            migrationBuilder.DropForeignKey(
                name: "FK_gamebook_session_book_progress_gamebook_campaign_sessions_c~",
                schema: "session_tracking",
                table: "gamebook_session_book_progress");

            migrationBuilder.DropIndex(
                name: "IX_gamebook_session_book_progress_game_book_id",
                schema: "session_tracking",
                table: "gamebook_session_book_progress");

            migrationBuilder.DropIndex(
                name: "IX_gamebook_photo_artifacts_game_book_id",
                schema: "session_tracking",
                table: "gamebook_photo_artifacts");
        }
    }
}
