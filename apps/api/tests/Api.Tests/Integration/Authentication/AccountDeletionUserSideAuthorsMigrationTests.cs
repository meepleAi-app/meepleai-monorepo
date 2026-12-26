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
/// #5515, gruppo C1: <c>UserSidePhotosAndVersionsAuthorSetNull</c> rende nullable l'autore di quattro tabelle che le
/// pagine dell'utente leggono (<c>game_night_photos</c>, <c>play_record_photos</c>, <c>play_record_versions</c>,
/// <c>vision_snapshots</c>) e gli mette una chiave <c>SET NULL</c> verso <c>users</c>. Prima della chiave mette a NULL
/// gli autori che non sono utenti: la costante del sistema (<c>00000000-…-001</c>), l'id vuoto e gli account già
/// cancellati. Con una sola riga così la chiave fallirebbe, e la migrazione si fermerebbe con 23503. Le righe restano.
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
public sealed class AccountDeletionUserSideAuthorsMigrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261226040715_GamebookProgressAndPhotosCascade";
    private static readonly Guid SystemConstant = new("00000000-0000-0000-0000-000000000001");

    private static readonly AuthorTable[] Tables =
        [AuthorTable.NightPhoto, AuthorTable.RecordPhoto, AuthorTable.RecordVersion, AuthorTable.Snapshot];

    // play_record_versions keeps one row per (record, number): every seeded version gets its own number.
    private static int _versionNumber;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private enum AuthorTable
    {
        NightPhoto,
        RecordPhoto,
        RecordVersion,
        Snapshot,
    }

    [Fact]
    public async Task Migration_SetsToNullTheAuthorsThatAreNotUsers_KeepsTheRows_AndTheKeySetsToNullOnDeletion()
    {
        await WithDatabaseAsync("user_side_authors_up", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(Previous, Ct);
            var owner = await SeedUserAsync(db);
            var author = await SeedUserAsync(db);
            var gone = Guid.NewGuid(); // nessuna riga di users: l'account è già stato cancellato
            var parents = await SeedParentsAsync(db, owner);

            var rows = new Dictionary<AuthorTable, (Guid Kept, Guid[] Cleared)>();
            foreach (var table in Tables)
            {
                var kept = await SeedRowAsync(db, table, parents, author);
                var cleared = new[]
                {
                    await SeedRowAsync(db, table, parents, gone),
                    await SeedRowAsync(db, table, parents, SystemConstant),
                    await SeedRowAsync(db, table, parents, Guid.Empty),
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
                var invented = async () => await SeedRowAsync(db, table, parents, Guid.NewGuid());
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
        await WithDatabaseAsync("user_side_authors_down", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(cancellationToken: Ct);
            var owner = await SeedUserAsync(db);
            var author = await SeedUserAsync(db);
            var parents = await SeedParentsAsync(db, owner);

            var rows = new Dictionary<AuthorTable, (Guid WithAuthor, Guid WithoutAuthor)>();
            foreach (var table in Tables)
            {
                rows[table] = (await SeedRowAsync(db, table, parents, author), await SeedRowAsync(db, table, parents, null));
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
                var orphan = await SeedRowAsync(db, table, parents, Guid.NewGuid());
                var empty = await SeedRowAsync(db, table, parents, null);
                (await ReadAuthorsAsync(connectionString, table, [orphan, empty])).Keys
                    .Should().BeEquivalentTo([orphan, empty], "{0}", table);
            }
        });
    }

    // ---- seeding, in SQL ----

    private sealed record Parents(Guid Night, Guid Record);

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

    /// <summary>La serata delle foto della serata e la partita di foto e versioni, dell'utente che resta.</summary>
    private static async Task<Parents> SeedParentsAsync(MeepleAiDbContext db, Guid owner)
    {
        var night = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO game_night_events (id, organizer_id, title, scheduled_at, status, game_ids, created_at,
                                           is_archived, is_shared)
            VALUES ({night}, {owner}, 'Serata', now() - interval '1 day', 'Completed', '[]', now(), false, false);
            """, Ct);

        var record = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO play_records ("Id", "GameName", "ScoringConfigJson", "SessionDate", "Status", "Visibility",
                                      "CreatedAt", "UpdatedAt", "IsShared", is_deleted, "CreatedByUserId")
            VALUES ({record}, 'Catan', jsonb_build_object(), now(), 0, 0, now(), now(), false, false, {owner});
            """, Ct);

        return new Parents(night, record);
    }

    private static async Task<Guid> SeedRowAsync(MeepleAiDbContext db, AuthorTable table, Parents parents, Guid? author)
    {
        var id = Guid.NewGuid();
        var hash = $"{Guid.NewGuid():N}{Guid.NewGuid():N}";
        switch (table)
        {
            case AuthorTable.NightPhoto:
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO game_night_photos ("Id", "GameNightId", "BlobUrl", "FileSizeBytes", "Sha256Hash",
                                                   "UploadedByUserId", "UploadedAt")
                    VALUES ({id}, {parents.Night}, {$"game-night-photos/{id:N}.jpg"}, 2048, {hash}, {author}, now());
                    """, Ct);
                break;
            case AuthorTable.RecordPhoto:
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO play_record_photos ("Id", "PlayRecordId", "BlobUrl", "FileSizeBytes", "Sha256Hash",
                                                    "UploadedByUserId", "UploadedAt")
                    VALUES ({id}, {parents.Record}, {$"play-record-photos/{id:N}.jpg"}, 2048, {hash}, {author}, now());
                    """, Ct);
                break;
            case AuthorTable.RecordVersion:
            {
                var number = Interlocked.Increment(ref _versionNumber);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO play_record_versions ("Id", "PlayRecordId", "VersionNumber", "SessionDate", "CreatedAt",
                                                      "CreatedByUserId")
                    VALUES ({id}, {parents.Record}, {number}, now(), now(), {author});
                    """, Ct);
                break;
            }
            case AuthorTable.Snapshot:
                // vision_snapshots.session_id has no key: the snapshot does not need a session row here.
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO vision_snapshots (id, session_id, user_id, turn_number, created_at, is_deleted)
                    VALUES ({id}, {Guid.NewGuid()}, {author}, 1, now(), false);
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
            AuthorTable.NightPhoto =>
                "SELECT \"Id\", \"UploadedByUserId\" FROM game_night_photos WHERE \"Id\" = ANY(@ids)",
            AuthorTable.RecordPhoto =>
                "SELECT \"Id\", \"UploadedByUserId\" FROM play_record_photos WHERE \"Id\" = ANY(@ids)",
            AuthorTable.RecordVersion =>
                "SELECT \"Id\", \"CreatedByUserId\" FROM play_record_versions WHERE \"Id\" = ANY(@ids)",
            AuthorTable.Snapshot => "SELECT id, user_id FROM vision_snapshots WHERE id = ANY(@ids)",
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
