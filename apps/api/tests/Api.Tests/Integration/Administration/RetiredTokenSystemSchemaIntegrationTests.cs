using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Api.Tests.Integration.Administration;

/// <summary>
/// #4251 — the contract of the token system of Administration (#4212) on a real PostgreSQL. <c>DropTokenSystemTables</c>
/// drops <c>token_tiers</c> and <c>user_token_usage</c>, and deletes the <c>ChatHistory:*</c>, <c>GameLibrary:*</c> and
/// <c>LibraryLimits:*</c> rows of <c>system_configurations</c> that nothing reads since PR #4254.
/// </summary>
/// <remarks>
/// The rows are written with SQL against the schema of the migration before, not with the EF model of today: a later
/// migration that adds a required column would otherwise break this test for a change it is not about.
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "Administration")]
[Trait("Issue", "4251")]
public sealed class RetiredTokenSystemSchemaIntegrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261129075614_DropGameSuggestionTables";
    private const string Contract = "20261129125307_DropTokenSystemTables";

    private static readonly string[] RetiredKeys = ["ChatHistory:MaxThreads", "GameLibrary:FreeTierLimit", "LibraryLimits:free:MaxGames"];

    // Same words, but not the retired prefixes: the delete must leave them alone.
    private static readonly string[] KeptKeys = ["Features:ChatHistory", "ChatHistoryRetention:Days"];

    [Fact]
    public async Task Migration_DropsTheTokenTables_AndOnlyTheRetiredConfigurationRows()
    {
        var ct = TestContext.Current.CancellationToken;
        var databaseName = $"admin_tokens_{Guid.NewGuid():N}";
        var connectionString = await fixture.CreateIsolatedDatabaseAsync(databaseName);
        try
        {
            await using var context = fixture.CreateDbContext(connectionString);
            var migrator = context.GetService<IMigrator>();
            await migrator.MigrateAsync(Previous, ct);

            await SeedConfigurationRowsAsync(context, [.. RetiredKeys, .. KeptKeys], ct);
            (await TokenTablesAsync(context, ct)).Should().BeEquivalentTo(
                ["token_tiers", "user_token_usage"], "before the contract both tables exist");

            await migrator.MigrateAsync(Contract, ct);

            (await TokenTablesAsync(context, ct)).Should().BeEmpty(
                "#4212 retired the token system, and nothing reads or writes its tables");
            (await ConfigurationKeysAsync(context, ct)).Where(k => RetiredKeys.Contains(k) || KeptKeys.Contains(k))
                .Should().BeEquivalentTo(KeptKeys, "only the ChatHistory:, GameLibrary: and LibraryLimits: rows are retired");
        }
        finally
        {
            await fixture.DropIsolatedDatabaseAsync(databaseName);
        }
    }

    private static Task<List<string>> TokenTablesAsync(Api.Infrastructure.MeepleAiDbContext context, CancellationToken ct) =>
        context.Database
            .SqlQuery<string>($"""
                SELECT table_name AS "Value" FROM information_schema.tables
                WHERE table_schema = 'public' AND table_name IN ('token_tiers', 'user_token_usage')
                """)
            .ToListAsync(ct);

    private static Task<List<string>> ConfigurationKeysAsync(Api.Infrastructure.MeepleAiDbContext context, CancellationToken ct) =>
        context.Database
            .SqlQuery<string>($"""SELECT "Key" AS "Value" FROM system_configurations""")
            .ToListAsync(ct);

    private static async Task SeedConfigurationRowsAsync(
        Api.Infrastructure.MeepleAiDbContext context, IReadOnlyList<string> keys, CancellationToken ct)
    {
        var userId = Guid.NewGuid();

        // users keeps the quoted PascalCase column names of the entity, and so does system_configurations.
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users ("Id", "Email", "Role", "Tier", "Status", "CreatedAt", "IsContributor", "IsDemoAccount",
                               "IsSuspended", "OnboardingCompleted", "OnboardingSkipped")
            VALUES ({userId}, {$"admin-{userId:N}@test.local"}, 'admin', 'free', 'Active', now(), false, false,
                    false, true, false);
            """, ct);

        foreach (var key in keys)
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO system_configurations ("Id", "Key", "Value", "ValueType", "Category", "IsActive",
                                                   "RequiresRestart", "Environment", "Version", "CreatedAt", "UpdatedAt",
                                                   "CreatedByUserId", "BootstrapAdminCreated")
                VALUES ({Guid.NewGuid()}, {key}, '10', 'int', 'Test', true, false, 'All', 1, now(), now(), {userId}, false);
                """, ct);
        }
    }
}
