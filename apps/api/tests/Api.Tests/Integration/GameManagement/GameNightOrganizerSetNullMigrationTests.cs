using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// #5515, gruppo G: <c>GameNightOrganizerSetNull</c> rende nullable l'organizzatore della serata
/// (<c>game_night_events.organizer_id</c>) e gli mette una chiave <c>SET NULL</c> verso <c>users</c>. Prima della chiave
/// mette a NULL gli organizzatori che non sono utenti: la costante del sistema (<c>00000000-…-001</c>), l'id vuoto e gli
/// account già cancellati. Con una sola riga così la chiave fallirebbe e la migrazione si fermerebbe con 23503. Le serate
/// restano.
/// </summary>
/// <remarks>
/// Le righe si scrivono in SQL, non col modello EF di oggi: una migrazione successiva che aggiunge una colonna romperebbe
/// il test per un motivo che non è il suo (#5553).
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5515")]
public sealed class GameNightOrganizerSetNullMigrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261227065002_SharedGameCreatorSetNull";
    private const string ForeignKey = "FK_game_night_events_users_organizer_id";

    // L'indice che la chiave usa c'era già (organizer_id in testa): la migrazione non lo crea e il Down non lo toglie.
    private const string Index = "IX_game_night_events_organizer_scheduled";
    private static readonly Guid SystemConstant = new("00000000-0000-0000-0000-000000000001");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migration_SetsToNullTheOrganizersThatAreNotUsers_KeepsTheNights_AndTheKeySetsToNullOnDeletion()
    {
        await WithDatabaseAsync("gn_organizer_up", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(Previous, Ct);
            var organizer = await SeedUserAsync(db);
            var gone = Guid.NewGuid(); // nessuna riga di users: l'account è già stato cancellato
            var kept = await SeedNightAsync(db, organizer);
            Guid[] cleared =
            [
                await SeedNightAsync(db, gone),
                await SeedNightAsync(db, SystemConstant),
                await SeedNightAsync(db, Guid.Empty),
            ];

            var migrate = async () => await migrator.MigrateAsync(cancellationToken: Ct);
            await migrate.Should().NotThrowAsync("the cleanup runs before the key");

            var organizers = await ReadOrganizersAsync(connectionString, [kept, .. cleared]);
            organizers.Keys.Should().BeEquivalentTo([kept, .. cleared], "every night stays");
            organizers[kept].Should().Be(organizer, "a real user stays the organizer");
            cleared.Select(id => organizers[id]).Should().AllSatisfy(o => o.Should().BeNull(),
                "the orphan, the system constant and the empty id become NULL");

            // La chiave c'è: un id inventato non entra più, e nemmeno l'id vuoto.
            foreach (var invalid in new[] { Guid.NewGuid(), Guid.Empty })
            {
                var insert = async () => await SeedNightAsync(db, invalid);
                (await insert.Should().ThrowAsync<PostgresException>($"the key refuses {invalid}"))
                    .Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
            }

            (await ReadSchemaAsync(connectionString)).Should().Be(new Schema(Nullable: true, HasKey: true, HasIndex: true));

            // E fa il suo lavoro: l'organizzatore se ne va, la sua serata resta senza di lui.
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE \"Id\" = {organizer}", Ct);
            var afterDeletion = await ReadOrganizersAsync(connectionString, [kept]);
            afterDeletion.Should().ContainKey(kept, "the night stays when its organizer is deleted");
            afterDeletion[kept].Should().BeNull("the key sets the organizer to NULL");
        });
    }

    [Fact]
    public async Task RollingBack_DropsTheKey_KeepsTheColumnNullableAndTheIndex_AndTheNullsStayNull()
    {
        await WithDatabaseAsync("gn_organizer_down", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(cancellationToken: Ct);
            var organizer = await SeedUserAsync(db);
            var withOrganizer = await SeedNightAsync(db, organizer);
            var withoutOrganizer = await SeedNightAsync(db, null);

            var rollback = async () => await migrator.MigrateAsync(Previous, Ct);
            await rollback.Should().NotThrowAsync("the Down does not bring NOT NULL back over the NULLs");

            var organizers = await ReadOrganizersAsync(connectionString, [withOrganizer, withoutOrganizer]);
            organizers[withOrganizer].Should().Be(organizer);
            organizers[withoutOrganizer].Should().BeNull("what was written NULL stays NULL");
            (await ReadSchemaAsync(connectionString)).Should().Be(new Schema(Nullable: true, HasKey: false, HasIndex: true));

            // Senza la chiave un id che non è di nessuno entra di nuovo, come prima della migrazione.
            var orphan = await SeedNightAsync(db, Guid.NewGuid());
            (await ReadOrganizersAsync(connectionString, [orphan])).Should().ContainKey(orphan);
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
            VALUES ({id}, {$"organizer-{id:N}@test.local"}, 'Organizzatore', 'user', 'free', 'Active', now(),
                    false, false, false, true, false);
            """, Ct);
        return id;
    }

    private static async Task<Guid> SeedNightAsync(MeepleAiDbContext db, Guid? organizer)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO game_night_events (id, organizer_id, title, scheduled_at, status, game_ids, created_at,
                                           is_archived, is_shared)
            VALUES ({id}, {organizer}, 'Serata', now() - interval '1 day', 'Completed', '[]', now(), false, false);
            """, Ct);
        return id;
    }

    private static async Task<Dictionary<Guid, Guid?>> ReadOrganizersAsync(string connectionString, Guid[] ids)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT id, organizer_id FROM game_night_events WHERE id = ANY(@ids)", connection);
        command.Parameters.AddWithValue("ids", ids);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var organizers = new Dictionary<Guid, Guid?>();
        while (await reader.ReadAsync(Ct))
        {
            organizers[reader.GetGuid(0)] = reader.IsDBNull(1) ? null : reader.GetGuid(1);
        }

        return organizers;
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
                  WHERE table_name = 'game_night_events' AND column_name = 'organizer_id'),
                EXISTS (SELECT 1 FROM pg_constraint WHERE conname = @key),
                EXISTS (SELECT 1 FROM pg_indexes WHERE tablename = 'game_night_events' AND indexname = @index)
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
