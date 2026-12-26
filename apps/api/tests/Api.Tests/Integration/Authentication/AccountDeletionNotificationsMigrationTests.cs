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
/// #5515, gruppo F2: <c>NotificationRecipientsUserCascade</c> mette una chiave <c>CASCADE</c> su
/// <c>notifications.user_id</c> e su <c>notification_queue_items.recipient_user_id</c>. Prima di ogni chiave cancella le
/// righe che puntano alla costante del sistema (<c>00000000-…-001</c>), all'id vuoto o a un utente che non c'è più: con
/// una sola riga così la chiave fallirebbe, e la migrazione si fermerebbe con 23503. Sono notifiche e consegne per
/// nessuno. Le consegne al canale di un team Slack non hanno destinatario e restano.
/// </summary>
/// <remarks>
/// Le righe si scrivono in SQL, non col modello EF di oggi: una migrazione successiva che aggiunge una colonna romperebbe
/// il test per un motivo che non è il suo (#5553).
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "UserNotifications")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionNotificationsMigrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261225050230_GameNightRsvpUserCascade";
    private static readonly Guid SystemConstant = new("00000000-0000-0000-0000-000000000001");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migration_DeletesTheRowsOfTheSystemConstantTheEmptyIdAndTheOrphans_AndKeepsTheRest()
    {
        await WithDatabaseAsync("notif_user_up", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(Previous, Ct);
            var reader = await SeedUserAsync(db);
            var gone = Guid.NewGuid(); // nessuna riga di users: l'account è già stato cancellato

            var keptNotification = await SeedNotificationAsync(db, reader);
            var orphanNotification = await SeedNotificationAsync(db, gone);
            var systemNotification = await SeedNotificationAsync(db, SystemConstant);
            var emptyNotification = await SeedNotificationAsync(db, Guid.Empty);

            var keptDelivery = await SeedDeliveryAsync(db, reader);
            var teamDelivery = await SeedDeliveryAsync(db, recipient: null);
            var orphanDelivery = await SeedDeliveryAsync(db, gone);
            var systemDelivery = await SeedDeliveryAsync(db, SystemConstant);
            var emptyDelivery = await SeedDeliveryAsync(db, Guid.Empty);

            var migrate = async () => await migrator.MigrateAsync(cancellationToken: Ct);
            await migrate.Should().NotThrowAsync("the cleanup runs before each key");

            (await ReadIdsAsync(connectionString, "notifications")).Should().Equal([keptNotification],
                "the notifications of the system constant {0}, the empty id {1} and the orphan {2} go",
                systemNotification, emptyNotification, orphanNotification);
            (await ReadIdsAsync(connectionString, "notification_queue_items")).Should().BeEquivalentTo(
                [keptDelivery, teamDelivery],
                "the deliveries of the system constant {0}, the empty id {1} and the orphan {2} go; a team delivery has "
                + "no recipient and stays", systemDelivery, emptyDelivery, orphanDelivery);

            // Le chiavi ci sono, con i nomi che il codice riconosce in un 23503 (NotificationRecipients).
            (await ForeignKeysToUsersAsync(connectionString)).Should().BeEquivalentTo(
                ["FK_notifications_users_user_id:c", "FK_notification_queue_items_users_recipient_user_id:c"],
                "both keys are CASCADE ('c' in pg_constraint.confdeltype)");
            var invented = async () => await SeedNotificationAsync(db, Guid.NewGuid());
            (await invented.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(
                PostgresErrorCodes.ForeignKeyViolation);

            // E fanno il loro lavoro: l'utente se ne va, e le sue righe con lui; la consegna al team resta.
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE \"Id\" = {reader}", Ct);
            (await ReadIdsAsync(connectionString, "notifications")).Should().BeEmpty();
            (await ReadIdsAsync(connectionString, "notification_queue_items")).Should().Equal([teamDelivery]);
        });
    }

    [Fact]
    public async Task RollingBack_DropsTheKeys_AndKeepsTheRows()
    {
        await WithDatabaseAsync("notif_user_down", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(cancellationToken: Ct);
            var reader = await SeedUserAsync(db);
            var keptNotification = await SeedNotificationAsync(db, reader);
            var keptDelivery = await SeedDeliveryAsync(db, reader);

            var rollback = async () => await migrator.MigrateAsync(Previous, Ct);
            await rollback.Should().NotThrowAsync();

            (await ReadIdsAsync(connectionString, "notifications")).Should().Equal([keptNotification]);
            (await ReadIdsAsync(connectionString, "notification_queue_items")).Should().Equal([keptDelivery]);
            (await ForeignKeysToUsersAsync(connectionString)).Should().BeEmpty();

            // Senza le chiavi, un id che non è di nessuno entra di nuovo, come prima della migrazione.
            var orphanNotification = await SeedNotificationAsync(db, Guid.NewGuid());
            var orphanDelivery = await SeedDeliveryAsync(db, Guid.NewGuid());
            (await ReadIdsAsync(connectionString, "notifications"))
                .Should().BeEquivalentTo([keptNotification, orphanNotification]);
            (await ReadIdsAsync(connectionString, "notification_queue_items"))
                .Should().BeEquivalentTo([keptDelivery, orphanDelivery]);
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

    private static async Task<Guid> SeedNotificationAsync(MeepleAiDbContext db, Guid userId)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO notifications (id, user_id, type, severity, title, message, is_read, created_at)
            VALUES ({id}, {userId}, 'share_request_created', 'info', 'Titolo', 'Testo', false, now());
            """, Ct);
        return id;
    }

    private static async Task<Guid> SeedDeliveryAsync(MeepleAiDbContext db, Guid? recipient)
    {
        var id = Guid.NewGuid();
        const string payload = "{}";
        if (recipient is { } user)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO notification_queue_items (id, channel_type, recipient_user_id, notification_type, payload,
                                                      status, retry_count, max_retries, created_at, correlation_id)
                VALUES ({id}, 'email', {user}, 'share_request_created', {payload}::jsonb, 'pending', 0, 3, now(),
                        {Guid.NewGuid()});
                """, Ct);
        }
        else
        {
            // A delivery to a Slack team channel has no recipient.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO notification_queue_items (id, channel_type, recipient_user_id, notification_type, payload,
                                                      status, retry_count, max_retries, created_at, correlation_id)
                VALUES ({id}, 'slack_team', NULL, 'share_request_created', {payload}::jsonb, 'pending', 0, 3, now(),
                        {Guid.NewGuid()});
                """, Ct);
        }

        return id;
    }

    // ---- plumbing ----

    private static async Task<List<Guid>> ReadIdsAsync(string connectionString, string table)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var sql = table switch
        {
            "notifications" => "SELECT id FROM notifications ORDER BY id",
            "notification_queue_items" => "SELECT id FROM notification_queue_items ORDER BY id",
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

    private static async Task<List<string>> ForeignKeysToUsersAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT c.conname::text || ':' || c.confdeltype::text
            FROM pg_constraint c
            WHERE c.contype = 'f'
              AND c.confrelid = 'users'::regclass
              AND c.conrelid IN ('notifications'::regclass, 'notification_queue_items'::regclass)
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var keys = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            keys.Add(reader.GetString(0));
        }

        return keys;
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
