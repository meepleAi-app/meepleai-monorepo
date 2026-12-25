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
/// #5515, gruppo E: <c>ShareRequestReviewerAndInviterSetNull</c> mette una chiave <c>SET NULL</c> su
/// <c>share_requests.reviewing_admin_id</c> e su <c>users."InvitedByUserId"</c>. Prima della chiave porta a <c>NULL</c> la
/// costante del sistema (<c>00000000-…-001</c>), l'id vuoto e l'id di un utente che non c'è più: con una sola riga così
/// la chiave fallirebbe, e la migrazione si fermerebbe con 23503. Una richiesta ancora in revisione da un revisore che
/// non c'è più torna allo stato di prima (decisione D2).
/// </summary>
/// <remarks>
/// Le righe si scrivono in SQL, non col modello EF di oggi: una migrazione successiva che aggiunge una colonna romperebbe
/// il test per un motivo che non è il suo (#5553).
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionShareRequestReviewerMigrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261224142607_MechanicAnalysesNullActor";
    private static readonly Guid SystemConstant = new("00000000-0000-0000-0000-000000000001");

    private const int Pending = 0;
    private const int InReview = 1;
    private const int ChangesRequested = 2;
    private const int Approved = 3;
    private const int Rejected = 4;

    private static readonly (int? StatusBefore, DateTime? StartedAt, DateTime? LockExpiresAt) NoReview = (null, null, null);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migration_ClearsTheSystemConstantTheEmptyIdAndTheOrphans_AndKeepsTheRealUsers()
    {
        await WithDatabaseAsync("sr_reviewer_up", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(Previous, Ct);
            var admin = await SeedUserAsync(db, role: "admin", invitedBy: null);
            var contributor = await SeedUserAsync(db, role: "user", invitedBy: null);
            var gone = Guid.NewGuid(); // nessuna riga di users: l'account è già stato cancellato

            // Richieste ancora in revisione da un admin che non c'è più: tornano allo stato di prima, anche quella con un
            // lock senza scadenza, che il job dei lock scaduti salterebbe (decisione D2).
            var orphanInReview = await SeedShareRequestAsync(db, contributor, InReview, reviewer: gone);
            var orphanFromChanges = await SeedShareRequestAsync(
                db, contributor, InReview, reviewer: Guid.Empty, statusBefore: ChangesRequested, withLock: false);
            var keptInReview = await SeedShareRequestAsync(db, contributor, InReview, reviewer: admin);
            var system = await SeedShareRequestAsync(db, contributor, Approved, reviewer: SystemConstant);
            var empty = await SeedShareRequestAsync(db, contributor, Rejected, reviewer: Guid.Empty);
            var kept = await SeedShareRequestAsync(db, contributor, Approved, reviewer: admin);

            var invitedByGone = await SeedUserAsync(db, role: "user", invitedBy: gone);
            var invitedBySystem = await SeedUserAsync(db, role: "user", invitedBy: SystemConstant);
            var invitedByEmpty = await SeedUserAsync(db, role: "user", invitedBy: Guid.Empty);
            var invitedByAdmin = await SeedUserAsync(db, role: "user", invitedBy: admin);

            var migrate = async () => await migrator.MigrateAsync(cancellationToken: Ct);
            await migrate.Should().NotThrowAsync("the cleanup runs before the keys");

            (await ReadShareRequestAsync(connectionString, orphanInReview)).Should().Be(((Guid?)null, Pending));
            (await ReadReviewFieldsAsync(connectionString, orphanInReview)).Should().Be(NoReview);
            (await ReadShareRequestAsync(connectionString, orphanFromChanges)).Should().Be(((Guid?)null, ChangesRequested));
            (await ReadReviewFieldsAsync(connectionString, orphanFromChanges)).Should().Be(NoReview);
            (await ReadShareRequestAsync(connectionString, keptInReview)).Should().Be(((Guid?)admin, InReview));
            (await ReadShareRequestAsync(connectionString, system)).Should().Be(((Guid?)null, Approved));
            (await ReadShareRequestAsync(connectionString, empty)).Should().Be(((Guid?)null, Rejected));
            (await ReadShareRequestAsync(connectionString, kept)).Should().Be(((Guid?)admin, Approved));
            (await ReadInviterAsync(connectionString, invitedByGone)).Should().BeNull();
            (await ReadInviterAsync(connectionString, invitedBySystem)).Should().BeNull();
            (await ReadInviterAsync(connectionString, invitedByEmpty)).Should().BeNull();
            (await ReadInviterAsync(connectionString, invitedByAdmin)).Should().Be(admin);

            // Le chiavi ci sono: un id inventato non entra più.
            var inventedReviewer = async () =>
                await SeedShareRequestAsync(db, contributor, Approved, reviewer: Guid.NewGuid());
            (await inventedReviewer.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(
                PostgresErrorCodes.ForeignKeyViolation);
            var inventedInviter = async () => await SeedUserAsync(db, role: "user", invitedBy: Guid.NewGuid());
            (await inventedInviter.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(
                PostgresErrorCodes.ForeignKeyViolation);

            // E fanno il loro lavoro: l'admin se ne va, le righe restano senza di lui.
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE \"Id\" = {admin}", Ct);
            (await ReadShareRequestAsync(connectionString, kept)).Should().Be(((Guid?)null, Approved));
            (await ReadInviterAsync(connectionString, invitedByAdmin)).Should().BeNull();
        });
    }

    [Fact]
    public async Task RollingBack_DropsTheKeys_AndLeavesTheNullsNull()
    {
        await WithDatabaseAsync("sr_reviewer_down", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(cancellationToken: Ct);
            var contributor = await SeedUserAsync(db, role: "user", invitedBy: null);
            var withoutReviewer = await SeedShareRequestAsync(db, contributor, Approved, reviewer: null);
            var withoutInviter = await SeedUserAsync(db, role: "user", invitedBy: null);

            var rollback = async () => await migrator.MigrateAsync(Previous, Ct);
            await rollback.Should().NotThrowAsync("both columns were nullable before the keys");

            (await ReadShareRequestAsync(connectionString, withoutReviewer)).Should().Be(((Guid?)null, Approved));
            (await ReadInviterAsync(connectionString, withoutInviter)).Should().BeNull();

            // Senza le chiavi, un id che non è di nessuno entra di nuovo, come prima della migrazione.
            var orphan = Guid.NewGuid();
            var request = await SeedShareRequestAsync(db, contributor, Approved, reviewer: orphan);
            var invitee = await SeedUserAsync(db, role: "user", invitedBy: orphan);
            (await ReadShareRequestAsync(connectionString, request)).Should().Be(((Guid?)orphan, Approved));
            (await ReadInviterAsync(connectionString, invitee)).Should().Be(orphan);
        });
    }

    // ---- seeding, in SQL ----

    private static async Task<Guid> SeedUserAsync(MeepleAiDbContext db, string role, Guid? invitedBy)
    {
        var id = Guid.NewGuid();
        // users keeps the quoted PascalCase column names of the entity.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users ("Id", "Email", "DisplayName", "Role", "Tier", "Status", "CreatedAt",
                               "IsContributor", "IsDemoAccount", "IsSuspended", "OnboardingCompleted",
                               "OnboardingSkipped", "InvitedByUserId")
            VALUES ({id}, {$"user-{id:N}@test.local"}, 'Utente', {role}, 'free', 'Active', now(),
                    false, false, false, true, false, {invitedBy});
            """, Ct);
        return id;
    }

    private static async Task<Guid> SeedShareRequestAsync(
        MeepleAiDbContext db, Guid userId, int status, Guid? reviewer, int statusBefore = Pending, bool withLock = true)
    {
        var id = Guid.NewGuid();
        var inReview = status == InReview;
        var resolvedAt = inReview ? (DateTime?)null : DateTime.UtcNow;
        var lockExpiresAt = inReview && withLock ? DateTime.UtcNow.AddMinutes(20) : (DateTime?)null;
        var before = inReview ? statusBefore : (int?)null;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO share_requests (id, user_id, status, status_before_review, contribution_type, reviewing_admin_id,
                review_started_at, review_lock_expires_at, resolved_at, created_at)
            VALUES ({id}, {userId}, {status}, {before}, 0, {reviewer}, now(), {lockExpiresAt}, {resolvedAt}, now());
            """, Ct);
        return id;
    }

    // ---- plumbing ----

    private static async Task<(Guid? Reviewer, int Status)> ReadShareRequestAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT reviewing_admin_id, status FROM share_requests WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        (await reader.ReadAsync(Ct)).Should().BeTrue($"the share request {id} stays");
        return (reader.IsDBNull(0) ? null : reader.GetGuid(0), reader.GetInt32(1));
    }

    private static async Task<(int? StatusBefore, DateTime? StartedAt, DateTime? LockExpiresAt)> ReadReviewFieldsAsync(
        string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT status_before_review, review_started_at, review_lock_expires_at FROM share_requests WHERE id = @id",
            connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        (await reader.ReadAsync(Ct)).Should().BeTrue($"the share request {id} stays");
        return (
            reader.IsDBNull(0) ? null : reader.GetInt32(0),
            reader.IsDBNull(1) ? null : reader.GetDateTime(1),
            reader.IsDBNull(2) ? null : reader.GetDateTime(2));
    }

    private static async Task<Guid?> ReadInviterAsync(string connectionString, Guid userId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT \"InvitedByUserId\" FROM users WHERE \"Id\" = @id", connection);
        command.Parameters.AddWithValue("id", userId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        (await reader.ReadAsync(Ct)).Should().BeTrue($"the user {userId} stays");
        return reader.IsDBNull(0) ? null : reader.GetGuid(0);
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
