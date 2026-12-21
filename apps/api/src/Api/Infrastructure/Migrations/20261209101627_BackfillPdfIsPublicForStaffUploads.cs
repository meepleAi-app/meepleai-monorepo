using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5281: the PDFs an editor or an admin uploaded on a catalog game become public. Until now every upload through
    /// <c>/ingest/pdf</c>, <c>AddRagToSharedGame</c>, the chunked upload and <c>AddRulebook</c> was born private, and
    /// retrieval ignored <c>IsPublic</c>; from #5281 a PDF answers only its uploader unless it is public, so without
    /// this the staff's corpus would stop answering the users. New uploads by the staff are born public in the code.
    /// Data only.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The role is the uploader's today, not the one they had when they uploaded: an editor who was a user then counts
    /// as staff, a former admin now a user does not. There is no record of the role at upload time.
    /// </para>
    /// <para>
    /// Only catalog games (<c>shared_game_id</c> set, <c>PrivateGameId</c> null): a private game's PDF stays its owner's.
    /// Roles are stored lowercase (<c>Role</c>); <c>lower()</c> guards a row written by hand. A creator is not staff.
    /// </para>
    /// <para>
    /// The private PDF of a library entry (<c>UploadPrivatePdfCommandHandler</c>, <c>MakePrivate</c>) has the same shape —
    /// the domain constructor puts the game in <c>SharedGameId</c> — and the staff can upload one too: it is recognised by
    /// the library entry that points to it (<c>user_library_entries."PrivatePdfId"</c>) and stays private. The link is
    /// set to null when the entry's PDF is deleted, which is the only way it goes (review of #5294).
    /// </para>
    /// </remarks>
    public partial class BackfillPdfIsPublicForStaffUploads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE pdf_documents AS pd
                SET "IsPublic" = true
                FROM users AS u
                WHERE u."Id" = pd."UploadedByUserId"
                  AND lower(u."Role") IN ('editor', 'admin', 'superadmin')
                  AND pd.shared_game_id IS NOT NULL
                  AND pd."PrivateGameId" IS NULL
                  AND NOT pd."IsPublic"
                  AND NOT EXISTS (
                      SELECT 1 FROM user_library_entries AS ule
                      WHERE ule."PrivatePdfId" = pd."Id");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to restore: which of these PDFs were private before is not recorded, and making them private
            // again would take the staff's corpus away from the users' answers.
        }
    }
}
