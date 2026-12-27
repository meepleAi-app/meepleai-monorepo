using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace Api.Tests.Integration.SharedGameCatalog;

/// <summary>
/// #5515, gruppo H: <c>SharedGameCreatorSetNull</c> rende nullable l'autore dei giochi del catalogo
/// (<c>shared_games.created_by</c>) e gli mette una chiave <c>SET NULL</c> verso <c>users</c>. Prima della chiave mette
/// a NULL gli autori che non sono utenti: la costante del sistema (<c>00000000-…-001</c>), l'id vuoto che il seed del
/// catalogo scriveva senza un admin, e gli account già cancellati. Con una sola riga così la chiave fallirebbe e la
/// migrazione si fermerebbe con 23503. I giochi restano.
/// </summary>
/// <remarks>
/// Le righe si scrivono in SQL, non col modello EF di oggi: una migrazione successiva che aggiunge una colonna romperebbe
/// il test per un motivo che non è il suo (#5553).
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5515")]
public sealed class SharedGameCreatorSetNullMigrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261226235559_AdminTracesAuthorSetNull";
    private const string ForeignKey = "FK_shared_games_users_created_by";
    private const string Index = "IX_shared_games_created_by";
    private static readonly Guid SystemConstant = new("00000000-0000-0000-0000-000000000001");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migration_SetsToNullTheAuthorsThatAreNotUsers_KeepsTheGames_AndTheKeySetsToNullOnDeletion()
    {
        await WithDatabaseAsync("sg_creator_up", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(Previous, Ct);
            var author = await SeedUserAsync(db);
            var gone = Guid.NewGuid(); // nessuna riga di users: l'account è già stato cancellato
            var kept = await SeedGameAsync(db, author);
            Guid[] cleared =
            [
                await SeedGameAsync(db, gone),
                await SeedGameAsync(db, SystemConstant),
                await SeedGameAsync(db, Guid.Empty),
            ];

            var migrate = async () => await migrator.MigrateAsync(cancellationToken: Ct);
            await migrate.Should().NotThrowAsync("the cleanup runs before the key");

            var authors = await ReadAuthorsAsync(connectionString, [kept, .. cleared]);
            authors.Keys.Should().BeEquivalentTo([kept, .. cleared], "every game stays");
            authors[kept].Should().Be(author, "a real user stays the author");
            cleared.Select(id => authors[id]).Should().AllSatisfy(a => a.Should().BeNull(),
                "the orphan, the system constant and the empty id become NULL");

            // La chiave c'è: un id inventato non entra più, e nemmeno l'id vuoto.
            foreach (var invalid in new[] { Guid.NewGuid(), Guid.Empty })
            {
                var insert = async () => await SeedGameAsync(db, invalid);
                (await insert.Should().ThrowAsync<PostgresException>($"the key refuses {invalid}"))
                    .Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
            }

            (await ReadSchemaAsync(connectionString)).Should().Be(new Schema(Nullable: true, HasKey: true, HasIndex: true));

            // E fa il suo lavoro: l'autore se ne va, il suo gioco resta senza di lui.
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE \"Id\" = {author}", Ct);
            var afterDeletion = await ReadAuthorsAsync(connectionString, [kept]);
            afterDeletion.Should().ContainKey(kept, "the game stays when its author is deleted");
            afterDeletion[kept].Should().BeNull("the key sets the author to NULL");
        });
    }

    [Fact]
    public async Task RollingBack_DropsTheKeyAndTheIndex_KeepsTheColumnNullable_AndTheNullsStayNull()
    {
        await WithDatabaseAsync("sg_creator_down", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(cancellationToken: Ct);
            var author = await SeedUserAsync(db);
            var withAuthor = await SeedGameAsync(db, author);
            var withoutAuthor = await SeedGameAsync(db, null);

            var rollback = async () => await migrator.MigrateAsync(Previous, Ct);
            await rollback.Should().NotThrowAsync("the Down does not bring NOT NULL back over the NULLs");

            var authors = await ReadAuthorsAsync(connectionString, [withAuthor, withoutAuthor]);
            authors[withAuthor].Should().Be(author);
            authors[withoutAuthor].Should().BeNull("what was written NULL stays NULL");
            (await ReadSchemaAsync(connectionString)).Should().Be(new Schema(Nullable: true, HasKey: false, HasIndex: false));

            // Senza la chiave un id che non è di nessuno entra di nuovo, come prima della migrazione.
            var orphan = await SeedGameAsync(db, Guid.NewGuid());
            (await ReadAuthorsAsync(connectionString, [orphan])).Should().ContainKey(orphan);
        });
    }

    // ---- seeding e letture, in SQL ----

    private static async Task<Guid> SeedUserAsync(MeepleAiDbContext db)
    {
        var id = Guid.NewGuid();
        // users keeps the quoted PascalCase column names of the entity.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users ("Id", "Email", "DisplayName", "Role", "Tier", "Status", "CreatedAt",
                               "IsContributor", "IsDemoAccount", "IsSuspended", "OnboardingCompleted",
                               "OnboardingSkipped")
            VALUES ({id}, {$"editor-{id:N}@test.local"}, 'Editor', 'editor', 'free', 'Active', now(),
                    false, false, false, true, false);
            """, Ct);
        return id;
    }

    private static async Task<Guid> SeedGameAsync(MeepleAiDbContext db, Guid? createdBy)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO shared_games (id, title, year_published, description, min_players, max_players,
                playing_time_minutes, min_age, "GameDataStatus", "HasUploadedPdf", created_by)
            VALUES ({id}, {$"Catan {id:N}"}, 1995, '', 3, 4, 90, 10, 0, false, {createdBy});
            """, Ct);
        return id;
    }

    private static async Task<Dictionary<Guid, Guid?>> ReadAuthorsAsync(string connectionString, Guid[] ids)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT id, created_by FROM shared_games WHERE id = ANY(@ids)", connection);
        command.Parameters.AddWithValue("ids", ids);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var authors = new Dictionary<Guid, Guid?>();
        while (await reader.ReadAsync(Ct))
        {
            authors[reader.GetGuid(0)] = reader.IsDBNull(1) ? null : reader.GetGuid(1);
        }

        return authors;
    }

    private sealed record Schema(bool Nullable, bool HasKey, bool HasIndex);

    private static async Task<Schema> ReadSchemaAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT
                (SELECT is_nullable = 'YES' FROM information_schema.columns
                  WHERE table_name = 'shared_games' AND column_name = 'created_by'),
                EXISTS (SELECT 1 FROM pg_constraint WHERE conname = @key),
                EXISTS (SELECT 1 FROM pg_indexes WHERE tablename = 'shared_games' AND indexname = @index)
            """, connection);
        command.Parameters.AddWithValue("key", ForeignKey);
        command.Parameters.AddWithValue("index", Index);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        await reader.ReadAsync(Ct);
        return new Schema(reader.GetBoolean(0), reader.GetBoolean(1), reader.GetBoolean(2));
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
