using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace Api.Tests.Integration.Authentication;

/// <summary>
/// #5515, gruppo C2: <c>LiveDiaryWhiteboardGroupAuthorSetNull</c> rende nullable l'autore del diario della partita live
/// (<c>live_session_diary_entries.author_id</c>), di chi ha toccato la lavagna per ultimo
/// (<c>whiteboard_states.last_modified_by</c>) e del creatore della memoria del gruppo (<c>group_memories.creator_id</c>),
/// e gli mette una chiave <c>SET NULL</c> verso <c>users</c>. Prima della chiave mette a NULL gli autori che non sono
/// utenti: la costante del sistema (<c>00000000-…-001</c>), l'id vuoto e gli account già cancellati. Con una sola riga
/// così la chiave fallirebbe, e la migrazione si fermerebbe con 23503. Le righe restano.
/// </summary>
/// <remarks>
/// Le righe si scrivono in SQL, non col modello EF di oggi: una migrazione successiva che aggiunge una colonna romperebbe
/// il test per un motivo che non è il suo (#5553).
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionDiaryWhiteboardGroupMigrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261226140538_UserSidePhotosAndVersionsAuthorSetNull";
    private static readonly Guid SystemConstant = new("00000000-0000-0000-0000-000000000001");

    private static readonly AuthorTable[] Tables = [AuthorTable.Diary, AuthorTable.Whiteboard, AuthorTable.Group];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private enum AuthorTable
    {
        Diary,
        Whiteboard,
        Group,
    }

    [Fact]
    public async Task Migration_SetsToNullTheAuthorsThatAreNotUsers_KeepsTheRows_AndTheKeySetsToNullOnDeletion()
    {
        await WithDatabaseAsync("diary_wb_authors_up", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(Previous, Ct);
            var owner = await SeedUserAsync(db);
            var author = await SeedUserAsync(db);
            var gone = Guid.NewGuid(); // nessuna riga di users: l'account è già stato cancellato
            var liveSession = await SeedLiveSessionAsync(db, owner);

            var rows = new Dictionary<AuthorTable, (Guid Kept, Guid[] Cleared)>();
            foreach (var table in Tables)
            {
                var kept = await SeedRowAsync(db, table, liveSession, author);
                var cleared = new[]
                {
                    await SeedRowAsync(db, table, liveSession, gone),
                    await SeedRowAsync(db, table, liveSession, SystemConstant),
                    await SeedRowAsync(db, table, liveSession, Guid.Empty),
                };
                rows[table] = (kept, cleared);
            }

            var migrate = async () => await migrator.MigrateAsync(cancellationToken: Ct);
            await migrate.Should().NotThrowAsync("the cleanup runs before the keys");

            foreach (var table in Tables)
            {
                var (kept, cleared) = rows[table];
                var authors = await ReadAuthorsAsync(connectionString, table, [kept, .. cleared]);
                authors.Keys.Should().BeEquivalentTo([kept, .. cleared], "{0}: every row stays", table);
                authors[kept].Should().Be(author, "{0}: a real user stays the author", table);
                cleared.Select(id => authors[id]).Should().AllSatisfy(a => a.Should().BeNull(),
                    "{0}: the orphan, the system constant and the empty id become NULL", table);

                // La chiave c'è: un id inventato non entra più.
                var invented = async () => await SeedRowAsync(db, table, liveSession, Guid.NewGuid());
                (await invented.Should().ThrowAsync<PostgresException>($"{table}: the key refuses an invented id"))
                    .Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
            }

            // E fa il suo lavoro: l'autore se ne va, le sue righe restano senza di lui.
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE \"Id\" = {author}", Ct);
            foreach (var table in Tables)
            {
                var kept = rows[table].Kept;
                var authors = await ReadAuthorsAsync(connectionString, table, [kept]);
                authors.Should().ContainKey(kept, "{0}: the row stays when its author is deleted", table);
                authors[kept].Should().BeNull("{0}: the key sets the author to NULL", table);
            }
        });
    }

    [Fact]
    public async Task RollingBack_DropsTheKeys_KeepsTheColumnsNullable_AndTheNullsStayNull()
    {
        await WithDatabaseAsync("diary_wb_authors_down", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(cancellationToken: Ct);
            var owner = await SeedUserAsync(db);
            var author = await SeedUserAsync(db);
            var liveSession = await SeedLiveSessionAsync(db, owner);

            var rows = new Dictionary<AuthorTable, (Guid WithAuthor, Guid WithoutAuthor)>();
            foreach (var table in Tables)
            {
                rows[table] = (await SeedRowAsync(db, table, liveSession, author),
                    await SeedRowAsync(db, table, liveSession, null));
            }

            var rollback = async () => await migrator.MigrateAsync(Previous, Ct);
            await rollback.Should().NotThrowAsync("the Down does not bring NOT NULL back over the NULLs");

            foreach (var table in Tables)
            {
                var (withAuthor, withoutAuthor) = rows[table];
                var authors = await ReadAuthorsAsync(connectionString, table, [withAuthor, withoutAuthor]);
                authors[withAuthor].Should().Be(author, "{0}", table);
                authors[withoutAuthor].Should().BeNull("{0}: what was written NULL stays NULL", table);

                // Senza la chiave un id che non è di nessuno entra di nuovo, come prima della migrazione; e la colonna
                // resta nullable.
                var orphan = await SeedRowAsync(db, table, liveSession, Guid.NewGuid());
                var empty = await SeedRowAsync(db, table, liveSession, null);
                (await ReadAuthorsAsync(connectionString, table, [orphan, empty])).Keys
                    .Should().BeEquivalentTo([orphan, empty], "{0}", table);
            }
        });
    }

    // ---- seeding, in SQL ----

    private static async Task<Guid> SeedUserAsync(MeepleAiDbContext db)
    {
        var id = Guid.NewGuid();
        // users keeps the quoted PascalCase column names of the entity.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users ("Id", "Email", "DisplayName", "Role", "Tier", "Status", "CreatedAt",
                               "IsContributor", "IsDemoAccount", "IsSuspended", "OnboardingCompleted",
                               "OnboardingSkipped")
            VALUES ({id}, {$"user-{id:N}@test.local"}, 'Utente', 'user', 'free', 'Active', now(),
                    false, false, false, true, false);
            """, Ct);
        return id;
    }

    /// <summary>La partita live che tiene il diario, dell'utente che resta.</summary>
    private static async Task<Guid> SeedLiveSessionAsync(MeepleAiDbContext db, Guid owner)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO live_game_sessions (id, session_code, game_name, created_by_user_id, visibility, status,
                                            scoring_config_json, created_at, updated_at, "TotalPausedDurationMs")
            VALUES ({id}, {id.ToString("N")[..6].ToUpperInvariant()}, 'Ticket to Ride', {owner}, 0, 0, jsonb_build_object(),
                    now(), now(), 0);
            """, Ct);
        return id;
    }

    private static async Task<Guid> SeedRowAsync(MeepleAiDbContext db, AuthorTable table, Guid liveSession, Guid? author)
    {
        var id = Guid.NewGuid();
        switch (table)
        {
            case AuthorTable.Diary:
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO live_session_diary_entries (id, live_game_session_id, author_id, created_at, text)
                    VALUES ({id}, {liveSession}, {author}, now(), 'Una voce del diario');
                    """, Ct);
                break;
            case AuthorTable.Whiteboard:
                // whiteboard_states.session_id has no key, but it is unique: every whiteboard gets a session of its own.
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO whiteboard_states (id, session_id, strokes_json, structured_json, last_modified_by,
                                                   last_modified_at, created_at)
                    VALUES ({id}, {Guid.NewGuid()}, jsonb_build_array(), jsonb_build_object(), {author}, now(), now());
                    """, Ct);
                break;
            case AuthorTable.Group:
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO group_memories (id, creator_id, name, created_at)
                    VALUES ({id}, {author}, 'Giovedì', now());
                    """, Ct);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(table), table, "not a table of this test");
        }

        return id;
    }

    // ---- plumbing ----

    /// <summary>The author of each of <paramref name="ids"/> that is still in <paramref name="table"/>.</summary>
    private static async Task<Dictionary<Guid, Guid?>> ReadAuthorsAsync(
        string connectionString, AuthorTable table, Guid[] ids)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        // Constant texts only (CA2100): the ids go in as a parameter.
        var sql = table switch
        {
            AuthorTable.Diary => "SELECT id, author_id FROM live_session_diary_entries WHERE id = ANY(@ids)",
            AuthorTable.Whiteboard => "SELECT id, last_modified_by FROM whiteboard_states WHERE id = ANY(@ids)",
            AuthorTable.Group => "SELECT id, creator_id FROM group_memories WHERE id = ANY(@ids)",
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, "not a table of this test"),
        };
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("ids", ids);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var authors = new Dictionary<Guid, Guid?>();
        while (await reader.ReadAsync(Ct))
        {
            authors[reader.GetGuid(0)] = reader.IsDBNull(1) ? null : reader.GetGuid(1);
        }

        return authors;
    }

    private async Task WithDatabaseAsync(string prefix, Func<IMigrator, MeepleAiDbContext, string, Task> work)
    {
        var databaseName = $"{prefix}_{Guid.NewGuid():N}";
        var connectionString = await fixture.CreateIsolatedDatabaseAsync(databaseName);
        try
        {
            await using var context = fixture.CreateDbContext(connectionString);
            await work(context.GetService<IMigrator>(), context, connectionString);
        }
        finally
        {
            await fixture.DropIsolatedDatabaseAsync(databaseName);
        }
    }
}
