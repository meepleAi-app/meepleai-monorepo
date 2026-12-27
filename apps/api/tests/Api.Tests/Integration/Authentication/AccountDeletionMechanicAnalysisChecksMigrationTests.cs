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
/// #5515: <c>AccountDeletionUserForeignKeys</c> mette una chiave <c>SET NULL</c> su <c>mechanic_analyses.suppressed_by</c>
/// e su <c>mechanic_analyses.cost_cap_override_by</c>, e prima della chiave porta a <c>NULL</c> l'id di un admin che non
/// c'è più. I check constraint <c>ck_mechanic_analyses_suppression_completeness</c> e
/// <c>ck_mechanic_analyses_cost_cap_override_all_or_none</c> chiedevano l'autore quando la soppressione o l'override
/// sono applicati: quella <c>UPDATE</c> li violava, e la migrazione si fermava con 23514 su un database che avesse una
/// sola riga così. Dopo, la stessa violazione fermava la cancellazione dell'admin.
/// </summary>
/// <remarks>
/// <para>Tre casi:</para>
/// <list type="bullet">
/// <item>un database nuovo con due righe orfane, migrato dalla migrazione precedente fino all'ultima;</item>
/// <item>un database che aveva applicato la prima versione di <c>AccountDeletionUserForeignKeys</c>, coi vincoli
/// stretti: la migrazione che segue li rilassa;</item>
/// <item>un ritorno indietro oltre le due migrazioni: le righe rimaste senza autore non lo fermano, e i vincoli stretti
/// tornano per le scritture nuove.</item>
/// </list>
/// <para>Le righe si scrivono in SQL, non col modello EF di oggi: una migrazione successiva che aggiunge una colonna
/// romperebbe il test per un motivo che non è il suo (#5553).</para>
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionMechanicAnalysisChecksMigrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261222171203_PhotoBatchPageStorageFileId";
    private const string AccountDeletion = "20261222211417_AccountDeletionUserForeignKeys";

    /// <summary>I due vincoli com'erano: la prima versione di <c>AccountDeletionUserForeignKeys</c> li lasciava così.</summary>
    private const string StrictChecks = """
        ALTER TABLE mechanic_analyses DROP CONSTRAINT ck_mechanic_analyses_cost_cap_override_all_or_none;
        ALTER TABLE mechanic_analyses ADD CONSTRAINT ck_mechanic_analyses_cost_cap_override_all_or_none CHECK (
            (cost_cap_override_at IS NULL AND cost_cap_override_by IS NULL AND cost_cap_override_reason IS NULL)
            OR (cost_cap_override_at IS NOT NULL AND cost_cap_override_by IS NOT NULL AND cost_cap_override_reason IS NOT NULL));
        ALTER TABLE mechanic_analyses DROP CONSTRAINT ck_mechanic_analyses_suppression_completeness;
        ALTER TABLE mechanic_analyses ADD CONSTRAINT ck_mechanic_analyses_suppression_completeness CHECK (
            (is_suppressed = false AND suppressed_at IS NULL AND suppressed_by IS NULL
             AND suppression_reason IS NULL AND suppression_request_source IS NULL
             AND suppression_requested_at IS NULL)
            OR (is_suppressed = true AND suppressed_at IS NOT NULL AND suppressed_by IS NOT NULL
             AND suppression_reason IS NOT NULL));
        """;

    private static readonly DateTime SuppressedAt = new(2026, 12, 20, 9, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime OverrideAt = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migration_ClearsTheAuthorOfAnOrphanSuppressionAndOverride_AndKeepsTheRest()
    {
        await WithDatabaseAsync("mech_checks_orphans", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(Previous, Ct);
            var gameId = await SeedSharedGameAsync(db, createdBy: Guid.Empty);
            var goneAdmin = Guid.NewGuid(); // nessuna riga di users: l'admin è già stato cancellato
            var suppressed = await SeedSuppressedAnalysisAsync(db, gameId, goneAdmin);
            var overridden = await SeedOverriddenAnalysisAsync(db, gameId, goneAdmin);

            var migrate = async () => await migrator.MigrateAsync(cancellationToken: Ct);
            await migrate.Should().NotThrowAsync(
                "the cleanup before the key sets the id of an admin who is gone to NULL, and the checks must admit it");

            var s = await ReadAnalysisAsync(connectionString, suppressed);
            s.SuppressedBy.Should().BeNull();
            s.IsSuppressed.Should().BeTrue();
            s.SuppressedAt.Should().Be(SuppressedAt);
            s.SuppressionReason.Should().Be("Takedown request from the publisher");

            var o = await ReadAnalysisAsync(connectionString, overridden);
            o.CostCapOverrideBy.Should().BeNull();
            o.CostCapOverrideAt.Should().Be(OverrideAt);
            o.CostCapOverrideReason.Should().Be("Campaign rulebook needs the full extraction");
        });
    }

    [Fact]
    public async Task Migration_OnADatabaseThatAppliedTheStrictVersion_RelaxesTheChecks_AndTheAdminCanGo()
    {
        await WithDatabaseAsync("mech_checks_strict", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(AccountDeletion, Ct);
            await db.Database.ExecuteSqlRawAsync(StrictChecks, Ct);
            var gameId = await SeedSharedGameAsync(db, createdBy: Guid.Empty);
            var admin = await SeedAdminAsync(db);
            var suppressed = await SeedSuppressedAnalysisAsync(db, gameId, admin);
            var overridden = await SeedOverriddenAnalysisAsync(db, gameId, admin);

            await migrator.MigrateAsync(cancellationToken: Ct);

            var delete = async () => await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM users WHERE \"Id\" = {admin}", Ct);
            await delete.Should().NotThrowAsync("after the last migration the checks no longer ask for the author");

            (await ReadAnalysisAsync(connectionString, suppressed)).Should().Match<AnalysisRow>(r =>
                r.SuppressedBy == null && r.IsSuppressed && r.SuppressedAt == SuppressedAt);
            (await ReadAnalysisAsync(connectionString, overridden)).Should().Match<AnalysisRow>(r =>
                r.CostCapOverrideBy == null && r.CostCapOverrideAt == OverrideAt);
        });
    }

    [Fact]
    public async Task RollingBackPastTheRelaxation_KeepsTheRowsWithoutAnAuthor_AndTheStrictChecksGuardNewWrites()
    {
        await WithDatabaseAsync("mech_checks_down", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(cancellationToken: Ct);
            var gameId = await SeedSharedGameAsync(db, createdBy: null);
            // #5515: dopo l'ultima migrazione mechanic_analyses.created_by ha una chiave verso users.
            var creator = await SeedAdminAsync(db);
            var authorless = await SeedSuppressedAnalysisAsync(db, gameId, suppressedBy: null, createdBy: creator);

            var rollback = async () => await migrator.MigrateAsync(Previous, Ct);
            await rollback.Should().NotThrowAsync(
                "a rollback cannot give back an author to a row that lost it, and must not stop on that row");

            (await ReadAnalysisAsync(connectionString, authorless)).IsSuppressed.Should().BeTrue("the row stays");

            var newWrite = async () => await SeedSuppressedAnalysisAsync(db, gameId, suppressedBy: null, createdBy: creator);
            (await newWrite.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(
                PostgresErrorCodes.CheckViolation, "back at the schema before, a new suppression needs its author again");
        });
    }

    // ---- seeding, in SQL ----

    /// <summary>
    /// #5515: allo schema di prima <c>shared_games.created_by</c> è NOT NULL, e il gioco del sistema aveva l'id vuoto;
    /// dall'ultima migrazione la colonna ha una chiave verso users, e il gioco del sistema ha l'autore NULL.
    /// </summary>
    private static async Task<Guid> SeedSharedGameAsync(MeepleAiDbContext db, Guid? createdBy)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO shared_games (id, title, year_published, description, min_players, max_players,
                playing_time_minutes, min_age, "GameDataStatus", "HasUploadedPdf", created_by)
            VALUES ({id}, 'Analysis game', 2024, '', 1, 4, 30, 0, 0, false, {createdBy});
            """, Ct);
        return id;
    }

    private static async Task<Guid> SeedAdminAsync(MeepleAiDbContext db)
    {
        var id = Guid.NewGuid();
        // users keeps the quoted PascalCase column names of the entity.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users ("Id", "Email", "DisplayName", "Role", "Tier", "Status", "CreatedAt",
                               "IsContributor", "IsDemoAccount", "IsSuspended", "OnboardingCompleted",
                               "OnboardingSkipped")
            VALUES ({id}, {$"admin-{id:N}@test.local"}, 'Admin', 'admin', 'free', 'Active', now(),
                    false, false, false, true, false);
            """, Ct);
        return id;
    }

    /// <remarks>
    /// Senza <paramref name="createdBy"/> il creatore è un id che nessun utente ha, come nei database prima delle chiavi
    /// di #5515; dopo l'ultima migrazione serve un utente vero.
    /// </remarks>
    private static async Task<Guid> SeedSuppressedAnalysisAsync(
        MeepleAiDbContext db, Guid gameId, Guid? suppressedBy, Guid? createdBy = null)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO mechanic_analyses (id, shared_game_id, pdf_document_id, prompt_version, status, created_by,
                created_at, model_used, provider, cost_cap_usd, total_tokens_used, estimated_cost_usd,
                certification_status, is_suppressed, suppressed_at, suppressed_by, suppression_reason,
                suppression_requested_at, suppression_request_source)
            VALUES ({id}, {gameId}, {Guid.NewGuid()}, 'v1', 0, {createdBy ?? Guid.NewGuid()}, now(), 'deepseek-chat',
                'deepseek', 1, 0, 0, 0, true, {SuppressedAt}, {suppressedBy}, 'Takedown request from the publisher',
                {SuppressedAt.AddDays(-1)}, 0);
            """, Ct);
        return id;
    }

    private static async Task<Guid> SeedOverriddenAnalysisAsync(MeepleAiDbContext db, Guid gameId, Guid overrideBy)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO mechanic_analyses (id, shared_game_id, pdf_document_id, prompt_version, status, created_by,
                created_at, model_used, provider, cost_cap_usd, total_tokens_used, estimated_cost_usd,
                certification_status, is_suppressed, cost_cap_override_at, cost_cap_override_by,
                cost_cap_override_reason)
            VALUES ({id}, {gameId}, {Guid.NewGuid()}, 'v1', 0, {Guid.NewGuid()}, now(), 'deepseek-chat',
                'deepseek', 3, 0, 0, 0, false, {OverrideAt}, {overrideBy},
                'Campaign rulebook needs the full extraction');
            """, Ct);
        return id;
    }

    // ---- plumbing ----

    private sealed record AnalysisRow(
        bool IsSuppressed,
        DateTime? SuppressedAt,
        Guid? SuppressedBy,
        string? SuppressionReason,
        DateTime? CostCapOverrideAt,
        Guid? CostCapOverrideBy,
        string? CostCapOverrideReason);

    private static async Task<AnalysisRow> ReadAnalysisAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT is_suppressed, suppressed_at, suppressed_by, suppression_reason,
                   cost_cap_override_at, cost_cap_override_by, cost_cap_override_reason
            FROM mechanic_analyses WHERE id = @id
            """, connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        (await reader.ReadAsync(Ct)).Should().BeTrue($"the analysis {id} stays");
        return new AnalysisRow(
            reader.GetBoolean(0),
            reader.IsDBNull(1) ? null : reader.GetDateTime(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetDateTime(4),
            reader.IsDBNull(5) ? null : reader.GetGuid(5),
            reader.IsDBNull(6) ? null : reader.GetString(6));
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
