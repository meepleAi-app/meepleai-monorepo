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
/// #5515, gruppo I: <c>GamebookProgressAndPhotosCascade</c> mette chiavi <c>CASCADE</c> da
/// <c>gamebook_session_book_progress</c> e da <c>gamebook_photo_artifacts</c> verso la campagna e verso il libro. Prima di
/// ogni chiave cancella le righe la cui campagna o il cui libro non c'è più: con una sola riga così la chiave fallirebbe,
/// e la migrazione si fermerebbe con 23503. Una campagna o un libro cancellati logicamente ci sono ancora: le loro righe
/// restano.
/// </summary>
/// <remarks>
/// Le righe si scrivono in SQL, non col modello EF di oggi: una migrazione successiva che aggiunge una colonna romperebbe
/// il test per un motivo che non è il suo (#5553).
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionGamebookMigrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261225143910_NotificationRecipientsUserCascade";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migration_DeletesTheRowsWhoseCampaignOrBookIsGone_AndKeepsTheRest()
    {
        await WithDatabaseAsync("gamebook_up", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(Previous, Ct);
            var owner = await SeedUserAsync(db);
            var campaign = await SeedCampaignAsync(db, owner, deleted: false);
            var deletedCampaign = await SeedCampaignAsync(db, owner, deleted: true);
            var book = await SeedBookAsync(db, deleted: false);
            var deletedBook = await SeedBookAsync(db, deleted: true);
            var goneCampaign = Guid.NewGuid(); // nessuna riga: la cascata da users l'ha già tolta
            var goneBook = Guid.NewGuid();

            var keptProgress = await SeedProgressAsync(db, campaign, book);
            var keptDeletedProgress = await SeedProgressAsync(db, deletedCampaign, deletedBook);
            var noCampaignProgress = await SeedProgressAsync(db, goneCampaign, book);
            var noBookProgress = await SeedProgressAsync(db, campaign, goneBook);

            var keptPhoto = await SeedPhotoAsync(db, campaign, book);
            var keptDeletedPhoto = await SeedPhotoAsync(db, deletedCampaign, deletedBook);
            var noCampaignPhoto = await SeedPhotoAsync(db, goneCampaign, book);
            var noBookPhoto = await SeedPhotoAsync(db, campaign, goneBook);

            var migrate = async () => await migrator.MigrateAsync(cancellationToken: Ct);
            await migrate.Should().NotThrowAsync("the cleanup runs before each key");

            (await ReadIdsAsync(connectionString, Progress)).Should().BeEquivalentTo(
                [keptProgress, keptDeletedProgress],
                "the progress without a campaign {0} and without a book {1} goes; a campaign and a book deleted "
                + "logically are still there", noCampaignProgress, noBookProgress);
            (await ReadIdsAsync(connectionString, Photos)).Should().BeEquivalentTo(
                [keptPhoto, keptDeletedPhoto],
                "the photos without a campaign {0} and without a book {1} go", noCampaignPhoto, noBookPhoto);

            (await ForeignKeysAsync(connectionString)).Should().BeEquivalentTo(
                [
                    "gamebook_session_book_progress>gamebook_campaign_sessions:c",
                    "gamebook_session_book_progress>game_books:c",
                    "gamebook_photo_artifacts>gamebook_campaign_sessions:c",
                    "gamebook_photo_artifacts>game_books:c",
                ],
                "the four keys are CASCADE ('c' in pg_constraint.confdeltype)");
            (await BookIndexesAsync(connectionString)).Should().BeEquivalentTo(
                ["IX_gamebook_photo_artifacts_game_book_id", "IX_gamebook_session_book_progress_game_book_id"]);

            var inventedCampaign = async () => await SeedProgressAsync(db, Guid.NewGuid(), book);
            (await inventedCampaign.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(
                PostgresErrorCodes.ForeignKeyViolation);
            var inventedBook = async () => await SeedPhotoAsync(db, campaign, Guid.NewGuid());
            (await inventedBook.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(
                PostgresErrorCodes.ForeignKeyViolation);

            // E fanno il loro lavoro: il libro se ne va, e le righe su di lui con lui; poi l'utente, con le sue campagne.
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM game_books WHERE id = {deletedBook}", Ct);
            (await ReadIdsAsync(connectionString, Progress)).Should().Equal([keptProgress]);
            (await ReadIdsAsync(connectionString, Photos)).Should().Equal([keptPhoto]);
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE \"Id\" = {owner}", Ct);
            (await ReadIdsAsync(connectionString, Progress)).Should().BeEmpty();
            (await ReadIdsAsync(connectionString, Photos)).Should().BeEmpty();
        });
    }

    [Fact]
    public async Task RollingBack_DropsTheKeysAndTheIndexes_AndKeepsTheRows()
    {
        await WithDatabaseAsync("gamebook_down", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(cancellationToken: Ct);
            var owner = await SeedUserAsync(db);
            var campaign = await SeedCampaignAsync(db, owner, deleted: false);
            var book = await SeedBookAsync(db, deleted: false);
            var keptProgress = await SeedProgressAsync(db, campaign, book);
            var keptPhoto = await SeedPhotoAsync(db, campaign, book);

            var rollback = async () => await migrator.MigrateAsync(Previous, Ct);
            await rollback.Should().NotThrowAsync();

            (await ReadIdsAsync(connectionString, Progress)).Should().Equal([keptProgress]);
            (await ReadIdsAsync(connectionString, Photos)).Should().Equal([keptPhoto]);
            (await ForeignKeysAsync(connectionString)).Should().BeEmpty();
            (await BookIndexesAsync(connectionString)).Should().BeEmpty();

            // Senza le chiavi, una campagna o un libro che non c'è entra di nuovo, come prima della migrazione.
            var orphanProgress = await SeedProgressAsync(db, Guid.NewGuid(), Guid.NewGuid());
            var orphanPhoto = await SeedPhotoAsync(db, Guid.NewGuid(), Guid.NewGuid());
            (await ReadIdsAsync(connectionString, Progress)).Should().BeEquivalentTo([keptProgress, orphanProgress]);
            (await ReadIdsAsync(connectionString, Photos)).Should().BeEquivalentTo([keptPhoto, orphanPhoto]);
        });
    }

    // ---- seeding, in SQL ----

    private const string Progress = "gamebook_session_book_progress";
    private const string Photos = "gamebook_photo_artifacts";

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

    private static async Task<Guid> SeedCampaignAsync(MeepleAiDbContext db, Guid owner, bool deleted)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO session_tracking.gamebook_campaign_sessions
                (id, game_ref_id, game_ref_kind, owner_user_id, title, created_at, updated_at, created_by, is_deleted,
                 deleted_at)
            VALUES ({id}, {Guid.NewGuid()}, 0, {owner}, 'Campagna', now(), now(), {owner}, {deleted},
                    CASE WHEN {deleted} THEN now() END);
            """, Ct);
        return id;
    }

    /// <summary>A community book: no owner, no author (both are keys to users).</summary>
    private static async Task<Guid> SeedBookAsync(MeepleAiDbContext db, bool deleted)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO game_books
                (id, game_ref_id, game_ref_kind, display_name, roles, paragraph_scheme, language, sequential_read,
                 physical_only, created_at, updated_at, is_deleted, deleted_at)
            VALUES ({id}, {Guid.NewGuid()}, 0, 'Libro', 1, 0, 'en', false, false, now(), now(), {deleted},
                    CASE WHEN {deleted} THEN now() END);
            """, Ct);
        return id;
    }

    private static async Task<Guid> SeedProgressAsync(MeepleAiDbContext db, Guid campaign, Guid book)
    {
        var id = Guid.NewGuid();
        const string history = "[]";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO session_tracking.gamebook_session_book_progress
                (id, campaign_session_id, game_book_id, last_location, history_json, last_visited_at)
            VALUES ({id}, {campaign}, {book}, '§1', {history}::jsonb, now());
            """, Ct);
        return id;
    }

    private static async Task<Guid> SeedPhotoAsync(MeepleAiDbContext db, Guid campaign, Guid book)
    {
        var id = Guid.NewGuid();
        const string segments = "[]";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO session_tracking.gamebook_photo_artifacts
                (id, campaign_id, game_book_id, s3_key, status, created_at, expires_at, segments)
            VALUES ({id}, {campaign}, {book}, {$"gamebook-photos/{campaign:N}|{id:N}"}, 0, now(),
                    now() + interval '1 day', {segments}::jsonb);
            """, Ct);
        return id;
    }

    // ---- plumbing ----

    private static async Task<List<Guid>> ReadIdsAsync(string connectionString, string table)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var sql = table switch
        {
            Progress => "SELECT id FROM session_tracking.gamebook_session_book_progress ORDER BY id",
            Photos => "SELECT id FROM session_tracking.gamebook_photo_artifacts ORDER BY id",
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, "not a table of this test"),
        };
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var ids = new List<Guid>();
        while (await reader.ReadAsync(Ct))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    /// <summary>Every foreign key of the two tables, as <c>table&gt;referenced table:delete action</c>.</summary>
    private static async Task<List<string>> ForeignKeysAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT c.conrelid::regclass::text, c.confrelid::regclass::text, c.confdeltype::text
            FROM pg_constraint c
            WHERE c.contype = 'f'
              AND c.conrelid IN ('session_tracking.gamebook_session_book_progress'::regclass,
                                 'session_tracking.gamebook_photo_artifacts'::regclass)
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var keys = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            // regclass prints the schema only when it is not on the search path: keep the table name.
            static string Table(string name) => name[(name.LastIndexOf('.') + 1)..];
            keys.Add($"{Table(reader.GetString(0))}>{Table(reader.GetString(1))}:{reader.GetString(2)}");
        }

        return keys;
    }

    private static async Task<List<string>> BookIndexesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT indexname FROM pg_indexes
            WHERE schemaname = 'session_tracking'
              AND indexname IN ('IX_gamebook_photo_artifacts_game_book_id', 'IX_gamebook_session_book_progress_game_book_id')
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var names = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            names.Add(reader.GetString(0));
        }

        return names;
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
