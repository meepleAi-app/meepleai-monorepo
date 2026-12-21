using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Api.Tests.Integration.Authentication;

/// <summary>
/// The contract of the games suggested with an invitation (#5174, #5183) on a real PostgreSQL. The first half
/// (PR #5184) retired the code that read and wrote <c>invitation_game_suggestions</c> and <c>game_suggestions</c>;
/// <c>DropGameSuggestionTables</c> drops both tables.
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5183")]
public sealed class RetiredGameSuggestionSchemaIntegrationTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private string _databaseName = null!;
    private string _connectionString = null!;

    public RetiredGameSuggestionSchemaIntegrationTests(SharedTestcontainersFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"auth_gamesugg_{Guid.NewGuid():N}";
        _connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);
        await using var db = _fixture.CreateDbContext(_connectionString);
        await db.Database.MigrateAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _fixture.DropIsolatedDatabaseAsync(_databaseName);
    }

    [Fact]
    public async Task Migrations_DropTheGameSuggestionTables()
    {
        await using var db = _fixture.CreateDbContext(_connectionString);

        var tables = await db.Database
            .SqlQuery<string>($"""
                SELECT table_name AS "Value" FROM information_schema.tables
                WHERE table_schema = 'public'
                  AND table_name IN ('invitation_game_suggestions', 'game_suggestions')
                """)
            .ToListAsync(Ct);

        tables.Should().BeEmpty("#5174 retired the games suggested with an invitation, and nothing reads or writes them");
    }
}
