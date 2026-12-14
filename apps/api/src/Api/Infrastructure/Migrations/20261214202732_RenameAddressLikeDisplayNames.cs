using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5333 — the names already stored that show an address get a generated one, the same shape registration, OAuth
    /// and the invitation give now (<c>Player-</c> and seven hex digits):
    /// <list type="bullet">
    ///   <item>the name the acceptance of an invitation saved, while it is still that name. <c>AcceptInvitation</c>
    ///   saved the part of the invited address before the «@», lowercase, without the characters other than letters,
    ///   digits, «.», «-» and «_», cut at 50; when nothing was left it saved «User», which shows nothing and stays. Only
    ///   the invitations accepted that way: a provisioned one (<c>pending_user_id</c>) carries the name the admin
    ///   wrote.</item>
    ///   <item>any name with an «@», as the backfill of #5160: OAuth and an admin could still write one after it.</item>
    /// </list>
    /// A user who chose again the very name the invitation gave cannot be told apart, and gets a generated one too.
    /// <c>Down</c> does nothing: the names are not put back.
    /// </summary>
    public partial class RenameAddressLikeDisplayNames : Migration
    {
        /// <summary>The rename. Read by its test, so that it is the one tested.</summary>
        internal const string RenameSql = """
            UPDATE users AS u
            SET "DisplayName" = 'Player-' || substr(replace(gen_random_uuid()::text, '-', ''), 1, 7)
            WHERE position('@' in u."DisplayName") > 0
               OR u."DisplayName" IN (
                   SELECT left(regexp_replace(split_part(lower(t.email), '@', 1), '[^a-zA-Z0-9._-]', '', 'g'), 50)
                   FROM invitation_tokens AS t
                   WHERE t.accepted_by_user_id = u."Id"
                     AND t.pending_user_id IS NULL
               );
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(RenameSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The names are not put back: they showed an address.
        }
    }
}
