using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Api.Tests.Integration.SystemConfiguration;

/// <summary>
/// #4251 (the part from #4210) — the contract of slice 6 of ADR-095 on a real PostgreSQL.
/// <c>DropAppBudgetsAndFallbackChain</c> drops <c>app_budgets</c> and <c>LlmSystemConfigs.FallbackChainJson</c>, and
/// deletes the <c>KB:Game:{id}:Settings</c> rows of <c>system_configurations</c> that nothing writes or reads since PR
/// #4205.
/// </summary>
/// <remarks>
/// The rows are written with SQL against the schema of the migration before, not with the EF model of today: a later
/// migration that adds a required column would otherwise break this test for a change it is not about.
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SystemConfiguration")]
[Trait("Issue", "4251")]
public sealed class RetiredLlmBudgetSchemaIntegrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261129125307_DropTokenSystemTables";
    private const string Contract = "20261129142706_DropAppBudgetsAndFallbackChain";

    private static readonly string GameId = Guid.NewGuid().ToString();

    private static readonly string[] RetiredKeys = [$"KB:Game:{GameId}:Settings", $"KB:Game:{Guid.NewGuid()}:Settings"];

    // Close to the retired key, but not it: another setting of the same game, a KB-wide one, another prefix.
    private static readonly string[] KeptKeys = [$"KB:Game:{GameId}:Coverage", "KB:Settings", $"Features:KB:Game:{GameId}:Settings"];

    [Fact]
    public async Task Migration_DropsTheBudgetTableAndTheFallbackColumn_AndOnlyTheGameSettingsRows()
    {
        var ct = TestContext.Current.CancellationToken;
        var databaseName = $"llm_budget_{Guid.NewGuid():N}";
        var connectionString = await fixture.CreateIsolatedDatabaseAsync(databaseName);
        try
        {
            await using var context = fixture.CreateDbContext(connectionString);
            var migrator = context.GetService<IMigrator>();
            await migrator.MigrateAsync(Previous, ct);

            await SeedConfigurationRowsAsync(context, [.. RetiredKeys, .. KeptKeys], ct);
            (await RetiredSchemaAsync(context, ct)).Should().BeEquivalentTo(
                ["app_budgets", "LlmSystemConfigs.FallbackChainJson"], "before the contract the table and the column exist");

            await migrator.MigrateAsync(Contract, ct);

            (await RetiredSchemaAsync(context, ct)).Should().BeEmpty(
                "slice 6 of ADR-095 retired the second budget and the fallback chain, and nothing reads or writes them");
            (await ConfigurationKeysAsync(context, ct)).Where(k => RetiredKeys.Contains(k) || KeptKeys.Contains(k))
                .Should().BeEquivalentTo(KeptKeys, "only the KB:Game:{id}:Settings rows are retired");
        }
        finally
        {
            await fixture.DropIsolatedDatabaseAsync(databaseName);
        }
    }

    private static Task<List<string>> RetiredSchemaAsync(Api.Infrastructure.MeepleAiDbContext context, CancellationToken ct) =>
        context.Database
            .SqlQuery<string>($"""
                SELECT table_name AS "Value" FROM information_schema.tables
                WHERE table_schema = 'public' AND table_name = 'app_budgets'
                UNION ALL
                SELECT table_name || '.' || column_name AS "Value" FROM information_schema.columns
                WHERE table_schema = 'SystemConfiguration' AND table_name = 'LlmSystemConfigs'
                  AND column_name = 'FallbackChainJson'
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
                VALUES ({Guid.NewGuid()}, {key}, 'true', 'bool', 'KnowledgeBase', true, false, 'All', 1, now(), now(),
                        {userId}, false);
                """, ct);
        }
    }
}
