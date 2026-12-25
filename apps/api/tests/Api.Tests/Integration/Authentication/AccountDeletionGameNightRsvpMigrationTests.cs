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
/// #5515, gruppo F1: <c>GameNightRsvpUserCascade</c> mette una chiave <c>CASCADE</c> su <c>game_night_rsvps.user_id</c>.
/// Prima della chiave cancella le risposte che puntano alla costante del sistema (<c>00000000-…-001</c>), all'id vuoto o a
/// un utente che non c'è più: con una sola riga così la chiave fallirebbe, e la migrazione si fermerebbe con 23503. Sono
/// risposte che nessuno può più dare né leggere a nome di qualcuno; la serata resta.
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
public sealed class AccountDeletionGameNightRsvpMigrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261224191050_ShareRequestReviewerAndInviterSetNull";
    private static readonly Guid SystemConstant = new("00000000-0000-0000-0000-000000000001");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migration_DeletesTheAnswersOfTheSystemConstantTheEmptyIdAndTheOrphans_AndKeepsTheRealUsers()
    {
        await WithDatabaseAsync("gn_rsvp_user_up", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(Previous, Ct);
            var organizer = await SeedUserAsync(db);
            var invitee = await SeedUserAsync(db);
            var gone = Guid.NewGuid(); // nessuna riga di users: l'account è già stato cancellato
            var night = await SeedNightAsync(db, organizer);

            var kept = await SeedRsvpAsync(db, night, invitee);
            var orphan = await SeedRsvpAsync(db, night, gone);
            var system = await SeedRsvpAsync(db, night, SystemConstant);
            var empty = await SeedRsvpAsync(db, night, Guid.Empty);

            var migrate = async () => await migrator.MigrateAsync(cancellationToken: Ct);
            await migrate.Should().NotThrowAsync("the cleanup runs before the key");

            (await ReadRsvpIdsAsync(connectionString, night)).Should().Equal([kept],
                "the answers of the system constant {0}, the empty id {1} and the orphan {2} go", system, empty, orphan);
            (await NightExistsAsync(connectionString, night)).Should().BeTrue("the night stays");

            // La chiave c'è: un id inventato non entra più.
            var invented = async () => await SeedRsvpAsync(db, night, Guid.NewGuid());
            (await invented.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(
                PostgresErrorCodes.ForeignKeyViolation);

            // E fa il suo lavoro: l'invitato se ne va, e la sua risposta con lui; la serata resta.
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE \"Id\" = {invitee}", Ct);
            (await ReadRsvpIdsAsync(connectionString, night)).Should().BeEmpty();
            (await NightExistsAsync(connectionString, night)).Should().BeTrue();
        });
    }

    [Fact]
    public async Task RollingBack_DropsTheKey_AndKeepsTheAnswers()
    {
        await WithDatabaseAsync("gn_rsvp_user_down", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(cancellationToken: Ct);
            var organizer = await SeedUserAsync(db);
            var invitee = await SeedUserAsync(db);
            var night = await SeedNightAsync(db, organizer);
            var kept = await SeedRsvpAsync(db, night, invitee);

            var rollback = async () => await migrator.MigrateAsync(Previous, Ct);
            await rollback.Should().NotThrowAsync();

            (await ReadRsvpIdsAsync(connectionString, night)).Should().Equal(kept);

            // Senza la chiave, un id che non è di nessuno entra di nuovo, come prima della migrazione.
            var orphan = await SeedRsvpAsync(db, night, Guid.NewGuid());
            (await ReadRsvpIdsAsync(connectionString, night)).Should().BeEquivalentTo([kept, orphan]);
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

    private static async Task<Guid> SeedNightAsync(MeepleAiDbContext db, Guid organizer)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO game_night_events (id, organizer_id, title, scheduled_at, status, game_ids, created_at,
                                           is_archived, is_shared)
            VALUES ({id}, {organizer}, 'Serata', now() + interval '3 days', 'Published', '[]', now(), false, false);
            """, Ct);
        return id;
    }

    private static async Task<Guid> SeedRsvpAsync(MeepleAiDbContext db, Guid night, Guid userId)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO game_night_rsvps (id, event_id, user_id, status, created_at)
            VALUES ({id}, {night}, {userId}, 'Pending', now());
            """, Ct);
        return id;
    }

    // ---- plumbing ----

    private static async Task<List<Guid>> ReadRsvpIdsAsync(string connectionString, Guid night)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT id FROM game_night_rsvps WHERE event_id = @night ORDER BY id", connection);
        command.Parameters.AddWithValue("night", night);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var ids = new List<Guid>();
        while (await reader.ReadAsync(Ct))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    private static async Task<bool> NightExistsAsync(string connectionString, Guid night)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM game_night_events WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", night);
        return (long)(await command.ExecuteScalarAsync(Ct))! == 1;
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
