using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Infrastructure.Migrations
{
    /// <summary>
    /// #5383 — the copies of a user's name with an «@». A seat at a live game (<c>session_players</c>), a participant
    /// of a tracking session (<c>session_tracking_participants</c>) and a player of a play record (<c>record_players</c>)
    /// keep the name the user had when they were added, and <see cref="RenameAddressLikeDisplayNames"/> renamed only
    /// <c>users</c>. Before #5161 some writers seated «name or address», so a copy can hold a whole address.
    /// <para>
    /// Each copy with a user and an «@» (or one of the two drawn as one, as <c>DisplayNameWithoutAddress</c> reads it)
    /// takes the user's profile name, which after #5160 and #5333 holds none; «Giocatore» if it still did, or was blank.
    /// The name is cut to the domain's limit in UTF-16 code units, as <c>PlayerNameLimit.Clamp</c> does: 50 for a seat
    /// and a participant, 255 for a player of a record. The seat's column is 100, but <c>LiveSessionPlayer</c> refuses
    /// more than 50 when the game is read again, and the whole game would no longer load.
    /// </para>
    /// <para>
    /// The names stay unique in their game, session or record, case and outer white space ignored, with the « (2)»,
    /// « (3)»… of <c>RosterDisplayNames.Unique</c>: <c>LiveSessionCompletedEventHandler</c> passes the seats to
    /// <c>PlayRecord.AddPlayer</c>, which refuses a second player of the same name, and the record of the game would not
    /// be made. Every other row of the game counts, the renamed ones as soon as they are renamed, and also the seats
    /// <c>AddPlayer</c> does not compare (inactive, spectators): at worst a « (2)» that was not needed.
    /// </para>
    /// <para>
    /// The white space is what .NET's <see cref="char.IsWhiteSpace(char)"/> trims, not only the space: a profile
    /// name that ends with a no-break space is the name without it for <c>LiveSessionPlayer</c> and
    /// <c>PlayRecord.AddPlayer</c>, and it would have escaped the comparison.
    /// </para>
    /// <para>
    /// The guests (no user) keep their name: it is what they typed, and the close of a night finds a guest's seat by its
    /// exact name. A user's participant is found by the user, so it can change apart from the seat.
    /// </para>
    /// <c>Down</c> does nothing: the names are not put back.
    /// </summary>
    public partial class RenameAddressLikeNameCopies : Migration
    {
        /// <summary>The rename. Read by its test, so that it is the one tested.</summary>
        internal const string RenameSql = """
            DO $rename$
            DECLARE
                -- '@', the fullwidth at and the small commercial at (DisplayNameWithoutAddress.AtSigns).
                at_signs constant text := '[@' || chr(65312) || chr(65131) || ']';
                -- What String.Trim() removes: the characters for which char.IsWhiteSpace is true.
                white constant text := chr(9) || chr(10) || chr(11) || chr(12) || chr(13) || chr(32) || chr(133)
                    || chr(160) || chr(5760) || chr(8192) || chr(8193) || chr(8194) || chr(8195) || chr(8196)
                    || chr(8197) || chr(8198) || chr(8199) || chr(8200) || chr(8201) || chr(8202) || chr(8232)
                    || chr(8233) || chr(8239) || chr(8287) || chr(12288);
                copy_table record;
                linked record;
                base text;
                tail text;
                candidate text;
                suffix int;
                taken boolean;
            BEGIN
                FOR copy_table IN
                    SELECT *
                    FROM (VALUES
                        ('session_players', 'id', 'live_game_session_id', 'user_id', 'display_name', 50),
                        ('session_tracking_participants', 'id', 'session_id', 'user_id', 'display_name', 50),
                        ('record_players', 'Id', 'PlayRecordId', 'UserId', 'DisplayName', 255)
                    ) AS copies (table_name, id_column, owner_column, user_column, name_column, max_units)
                LOOP
                    FOR linked IN EXECUTE format(
                        'SELECT c.%2$I AS id, c.%3$I AS owner_id, u."DisplayName" AS profile_name '
                        'FROM %1$I AS c LEFT JOIN users AS u ON u."Id" = c.%4$I '
                        'WHERE c.%4$I IS NOT NULL AND c.%5$I ~ $1 '
                        'ORDER BY c.%3$I, c.%2$I',
                        copy_table.table_name, copy_table.id_column, copy_table.owner_column, copy_table.user_column,
                        copy_table.name_column)
                        USING at_signs
                    LOOP
                        base := btrim(coalesce(linked.profile_name, ''), white);
                        IF base = '' OR base ~ at_signs THEN
                            base := 'Giocatore';
                        END IF;

                        tail := '';
                        suffix := 1;
                        LOOP
                            -- The longest start of the name that fits beside the tail, counting a character outside
                            -- the basic plane as two, as .NET does, and never cutting one in half. The row being
                            -- renamed cannot match: its name has an at sign, and the candidate none.
                            SELECT coalesce(string_agg(ch, '' ORDER BY n), '')
                            INTO candidate
                            FROM (
                                SELECT ch, n,
                                       sum(CASE WHEN ascii(ch) > 65535 THEN 2 ELSE 1 END) OVER (ORDER BY n) AS units
                                FROM regexp_split_to_table(base, '') WITH ORDINALITY AS chars (ch, n)
                            ) AS counted
                            WHERE units <= copy_table.max_units - length(tail);
                            candidate := rtrim(candidate, white) || tail;

                            EXECUTE format(
                                'SELECT EXISTS (SELECT 1 FROM %1$I '
                                'WHERE %2$I = $1 AND lower(btrim(%3$I, $3)) = lower($2))',
                                copy_table.table_name, copy_table.owner_column, copy_table.name_column)
                                INTO taken
                                USING linked.owner_id, candidate, white;
                            EXIT WHEN NOT taken;

                            suffix := suffix + 1;
                            tail := format(' (%s)', suffix);
                        END LOOP;

                        EXECUTE format('UPDATE %1$I SET %3$I = $1 WHERE %2$I = $2',
                                       copy_table.table_name, copy_table.id_column, copy_table.name_column)
                            USING candidate, linked.id;
                    END LOOP;
                END LOOP;
            END
            $rename$;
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
