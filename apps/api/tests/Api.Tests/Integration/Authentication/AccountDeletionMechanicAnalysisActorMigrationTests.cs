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
/// #5515, gruppo B2: <c>MechanicAnalysesNullActor</c> mette una chiave <c>SET NULL</c> su
/// <c>mechanic_analyses.created_by</c>, <c>mechanic_analyses.reviewed_by</c> e <c>mechanic_status_audit.actor_id</c>.
/// Prima della chiave porta a <c>NULL</c> la costante del sistema (<c>00000000-…-001</c>), l'id vuoto e l'id di un utente
/// che non c'è più: in un database con una sola riga così la chiave fallirebbe, e la migrazione si fermerebbe con 23503.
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
public sealed class AccountDeletionMechanicAnalysisActorMigrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261224092608_SystemActorNullCardsAndPauseSnapshots";
    private static readonly Guid SystemConstant = new("00000000-0000-0000-0000-000000000001");
    private static readonly (Guid? CreatedBy, Guid? ReviewedBy) NoOne = (null, null);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migration_ClearsTheSystemConstantTheEmptyIdAndTheOrphans_AndKeepsTheRealUsers()
    {
        await WithDatabaseAsync("mech_actor_up", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(Previous, Ct);
            var gameId = await SeedSharedGameAsync(db, createdBy: Guid.Empty);
            var admin = await SeedAdminAsync(db);
            var gone = Guid.NewGuid(); // nessuna riga di users: l'account è già stato cancellato

            // Un'analisi di un creatore che non c'è più, rifiutata dal sistema con la costante come revisore.
            var orphan = await SeedAnalysisAsync(db, gameId, createdBy: gone, reviewedBy: SystemConstant);
            // Un'analisi dell'admin, approvata da lui: resta com'è.
            var kept = await SeedAnalysisAsync(db, gameId, createdBy: admin, reviewedBy: admin, status: 2);
            // Un'analisi con l'id vuoto come creatore, e un revisore che non c'è più.
            var empty = await SeedAnalysisAsync(db, gameId, createdBy: Guid.Empty, reviewedBy: gone);

            var auditGone = await SeedAuditAsync(db, orphan, actor: gone);
            var auditSystem = await SeedAuditAsync(db, orphan, actor: SystemConstant);
            var auditEmpty = await SeedAuditAsync(db, empty, actor: Guid.Empty);
            var auditAdmin = await SeedAuditAsync(db, kept, actor: admin);

            var migrate = async () => await migrator.MigrateAsync(cancellationToken: Ct);
            await migrate.Should().NotThrowAsync("the cleanup runs before the keys");

            (await ReadAnalysisAsync(connectionString, orphan)).Should().Be(NoOne);
            (await ReadAnalysisAsync(connectionString, kept)).Should().Be(((Guid?)admin, (Guid?)admin));
            (await ReadAnalysisAsync(connectionString, empty)).Should().Be(NoOne);
            (await ReadAuditActorAsync(connectionString, auditGone)).Should().BeNull();
            (await ReadAuditActorAsync(connectionString, auditSystem)).Should().BeNull();
            (await ReadAuditActorAsync(connectionString, auditEmpty)).Should().BeNull();
            (await ReadAuditActorAsync(connectionString, auditAdmin)).Should().Be(admin);

            // La chiave c'è: un id inventato non entra più.
            var invented = async () => await SeedAnalysisAsync(db, gameId, createdBy: Guid.NewGuid(), reviewedBy: null);
            (await invented.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(
                PostgresErrorCodes.ForeignKeyViolation);

            // E fa il suo lavoro: l'admin se ne va, le sue righe restano senza di lui.
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE \"Id\" = {admin}", Ct);
            (await ReadAnalysisAsync(connectionString, kept)).Should().Be(NoOne);
            (await ReadAuditActorAsync(connectionString, auditAdmin)).Should().BeNull();
        });
    }

    [Fact]
    public async Task RollingBack_GivesTheEmptyIdToTheRowsWithoutCreatorOrActor_AndLeavesReviewedByNull()
    {
        await WithDatabaseAsync("mech_actor_down", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(cancellationToken: Ct);
            var gameId = await SeedSharedGameAsync(db, createdBy: null);
            var withoutCreator = await SeedAnalysisAsync(db, gameId, createdBy: null, reviewedBy: null);
            var audit = await SeedAuditAsync(db, withoutCreator, actor: null);

            var rollback = async () => await migrator.MigrateAsync(Previous, Ct);
            await rollback.Should().NotThrowAsync("a rollback must not stop on a row that lost its creator");

            (await ReadAnalysisAsync(connectionString, withoutCreator)).Should().Be(((Guid?)Guid.Empty, (Guid?)null));
            (await ReadAuditActorAsync(connectionString, audit)).Should().Be(Guid.Empty);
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

    /// <summary>Stato 3 (Rejected) di default: l'unico Published per gioco lo vieta l'indice unico, non serve qui.</summary>
    private static async Task<Guid> SeedAnalysisAsync(
        MeepleAiDbContext db, Guid gameId, Guid? createdBy, Guid? reviewedBy, int status = 3)
    {
        var id = Guid.NewGuid();
        var reviewedAt = reviewedBy is null ? (DateTime?)null : DateTime.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO mechanic_analyses (id, shared_game_id, pdf_document_id, prompt_version, status, created_by,
                created_at, reviewed_by, reviewed_at, model_used, provider, cost_cap_usd, total_tokens_used,
                estimated_cost_usd, certification_status, is_suppressed)
            VALUES ({id}, {gameId}, {Guid.NewGuid()}, 'v1', {status}, {createdBy}, now(), {reviewedBy}, {reviewedAt},
                'deepseek-chat', 'deepseek', 1, 0, 0, 0, false);
            """, Ct);
        return id;
    }

    private static async Task<Guid> SeedAuditAsync(MeepleAiDbContext db, Guid analysisId, Guid? actor)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO mechanic_status_audit (id, analysis_id, from_status, to_status, actor_id, occurred_at)
            VALUES ({id}, {analysisId}, 0, 1, {actor}, now());
            """, Ct);
        return id;
    }

    // ---- plumbing ----

    private static async Task<(Guid? CreatedBy, Guid? ReviewedBy)> ReadAnalysisAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT created_by, reviewed_by FROM mechanic_analyses WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        (await reader.ReadAsync(Ct)).Should().BeTrue($"the analysis {id} stays");
        return (reader.IsDBNull(0) ? null : reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1));
    }

    private static async Task<Guid?> ReadAuditActorAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT actor_id FROM mechanic_status_audit WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        (await reader.ReadAsync(Ct)).Should().BeTrue($"the audit row {id} stays");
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
