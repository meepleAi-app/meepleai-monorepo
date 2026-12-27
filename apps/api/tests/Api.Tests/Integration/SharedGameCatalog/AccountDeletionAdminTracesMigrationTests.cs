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
/// #5515, gruppo D: <c>AdminTracesAuthorSetNull</c> rende nullable l'autore di sette tracce admin (le bozze del seed del
/// catalogo, le valutazioni dei documenti, i template di stato, gli scenari del playground, le analisi dei regolamenti,
/// le richieste di cancellazione e i documenti dei giochi condivisi) e gli mette una chiave <c>SET NULL</c> verso
/// <c>users</c>. Prima della chiave mette a NULL gli autori che non sono utenti: la costante del sistema
/// (<c>00000000-…-001</c>), l'id vuoto e gli account già cancellati. Con una sola riga così la chiave fallirebbe, e la
/// migrazione si fermerebbe con 23503. Le righe restano.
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
public sealed class AccountDeletionAdminTracesMigrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261226170228_LiveDiaryWhiteboardGroupAuthorSetNull";
    private static readonly Guid SystemConstant = new("00000000-0000-0000-0000-000000000001");

    private static readonly AuthorTable[] Tables = Enum.GetValues<AuthorTable>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private enum AuthorTable
    {
        CatalogSeedDraft,
        DocumentEvaluationRun,
        GameStateTemplate,
        PlaygroundTestScenario,
        RulebookAnalysis,
        SharedGameDeleteRequest,
        SharedGameDocument,
    }

    private sealed record Parents(Guid GameId, Guid PdfId);

    [Fact]
    public async Task Migration_SetsToNullTheAuthorsThatAreNotUsers_KeepsTheRows_AndTheKeySetsToNullOnDeletion()
    {
        await WithDatabaseAsync("admin_traces_up", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(Previous, Ct);
            var author = await SeedUserAsync(db);
            var gone = Guid.NewGuid(); // nessuna riga di users: l'account è già stato cancellato
            var parents = await SeedParentsAsync(db, gameCreatedBy: Guid.Empty);

            var rows = new Dictionary<AuthorTable, (Guid Kept, Guid[] Cleared)>();
            foreach (var table in Tables)
            {
                var kept = await SeedRowAsync(db, table, parents, author);
                var cleared = new[]
                {
                    await SeedRowAsync(db, table, parents, gone),
                    await SeedRowAsync(db, table, parents, SystemConstant),
                    await SeedRowAsync(db, table, parents, Guid.Empty),
                };
                rows[table] = (kept, cleared);
            }

            var migrate = async () => await migrator.MigrateAsync(cancellationToken: Ct);
            await migrate.Should().NotThrowAsync("the cleanup runs before the keys");

            foreach (var table in Tables)
            {
                var (kept, cleared) = rows[table];
                var authors = await ReadAuthorsAsync(connectionString, table, [kept, .. cleared]);
                authors.Keys.Should().BeEquivalentTo([kept, .. cleared], "{0}: every row stays", table);
                authors[kept].Should().Be(author, "{0}: a real user stays the author", table);
                cleared.Select(id => authors[id]).Should().AllSatisfy(a => a.Should().BeNull(),
                    "{0}: the orphan, the system constant and the empty id become NULL", table);

                // La chiave c'è: un id inventato non entra più.
                var invented = async () => await SeedRowAsync(db, table, parents, Guid.NewGuid());
                (await invented.Should().ThrowAsync<PostgresException>($"{table}: the key refuses an invented id"))
                    .Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
            }

            // E fa il suo lavoro: l'autore se ne va, le sue righe restano senza di lui.
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM users WHERE \"Id\" = {author}", Ct);
            foreach (var table in Tables)
            {
                var kept = rows[table].Kept;
                var authors = await ReadAuthorsAsync(connectionString, table, [kept]);
                authors.Should().ContainKey(kept, "{0}: the row stays when its author is deleted", table);
                authors[kept].Should().BeNull("{0}: the key sets the author to NULL", table);
            }
        });
    }

    [Fact]
    public async Task RollingBack_DropsTheKeys_KeepsTheColumnsNullable_AndTheNullsStayNull()
    {
        await WithDatabaseAsync("admin_traces_down", async (migrator, db, connectionString) =>
        {
            await migrator.MigrateAsync(cancellationToken: Ct);
            var author = await SeedUserAsync(db);
            var parents = await SeedParentsAsync(db, gameCreatedBy: null);

            var rows = new Dictionary<AuthorTable, (Guid WithAuthor, Guid WithoutAuthor)>();
            foreach (var table in Tables)
            {
                rows[table] = (await SeedRowAsync(db, table, parents, author),
                    await SeedRowAsync(db, table, parents, null));
            }

            var rollback = async () => await migrator.MigrateAsync(Previous, Ct);
            await rollback.Should().NotThrowAsync("the Down does not bring NOT NULL back over the NULLs");

            foreach (var table in Tables)
            {
                var (withAuthor, withoutAuthor) = rows[table];
                var authors = await ReadAuthorsAsync(connectionString, table, [withAuthor, withoutAuthor]);
                authors[withAuthor].Should().Be(author, "{0}", table);
                authors[withoutAuthor].Should().BeNull("{0}: what was written NULL stays NULL", table);

                // Senza la chiave un id che non è di nessuno entra di nuovo, come prima della migrazione; e la colonna
                // resta nullable.
                var orphan = await SeedRowAsync(db, table, parents, Guid.NewGuid());
                var empty = await SeedRowAsync(db, table, parents, null);
                (await ReadAuthorsAsync(connectionString, table, [orphan, empty])).Keys
                    .Should().BeEquivalentTo([orphan, empty], "{0}", table);
            }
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
            VALUES ({id}, {$"admin-{id:N}@test.local"}, 'Admin', 'admin', 'free', 'Active', now(),
                    false, false, false, true, false);
            """, Ct);
        return id;
    }

    /// <summary>
    /// Il gioco condiviso e il suo PDF, che le tracce richiamano. #5515: allo schema di prima l'autore del gioco è NOT
    /// NULL e il gioco del sistema aveva l'id vuoto; dall'ultima migrazione ha una chiave verso users, e il sistema è NULL.
    /// </summary>
    private static async Task<Parents> SeedParentsAsync(MeepleAiDbContext db, Guid? gameCreatedBy)
    {
        var gameId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO shared_games (id, title, year_published, description, min_players, max_players,
                playing_time_minutes, min_age, "GameDataStatus", "HasUploadedPdf", created_by)
            VALUES ({gameId}, 'Catan', 1995, '', 3, 4, 90, 10, 0, false, {gameCreatedBy});
            """, Ct);
        var pdfId = Guid.NewGuid();
        // pdf_documents keeps the quoted PascalCase names for these columns.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO pdf_documents ("Id", "FileName", "FilePath", "FileSizeBytes", "ContentType", "UploadedAt",
                                       "Language", "IsPublic", shared_game_id)
            VALUES ({pdfId}, 'catan.pdf', {$"/tmp/tests/{pdfId}.pdf"}, 2048, 'application/pdf', now(), 'en', true,
                    {gameId});
            """, Ct);
        return new Parents(gameId, pdfId);
    }

    private static async Task<Guid> SeedRowAsync(MeepleAiDbContext db, AuthorTable table, Parents parents, Guid? author)
    {
        var id = Guid.NewGuid();
        // The unique indexes are on name and on (game, …, version): every row gets its own.
        var unique = id.ToString("N")[..12];
        switch (table)
        {
            case AuthorTable.CatalogSeedDraft:
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO catalog_seed_drafts (id, status, created_by_user_id)
                    VALUES ({id}, 'Pending', {author});
                    """, Ct);
                break;
            case AuthorTable.DocumentEvaluationRun:
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO document_evaluation_runs ("Id", "PdfDocumentId", "StartedAt", "Status", "GoldsetVersion",
                                                          "GoldsetGenerationSeed", "TriggeredByAdminId")
                    VALUES ({id}, {parents.PdfId}, now(), 'Failed', 'v1', 7, {author});
                    """, Ct);
                break;
            case AuthorTable.GameStateTemplate:
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO game_state_templates (id, shared_game_id, name, version, generated_at, created_by)
                    VALUES ({id}, {parents.GameId}, 'Plancia', {unique}, now(), {author});
                    """, Ct);
                break;
            case AuthorTable.PlaygroundTestScenario:
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO knowledge_base.playground_test_scenarios (id, name, description, category, messages, tags,
                                                                         is_active, created_at, created_by)
                    VALUES ({id}, {$"Saluto {unique}"}, 'Un saluto', 0, jsonb_build_array(), jsonb_build_array(), true,
                            now(), {author});
                    """, Ct);
                break;
            case AuthorTable.RulebookAnalysis:
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO rulebook_analyses (id, shared_game_id, pdf_document_id, game_title, summary,
                                                   confidence_score, version, analyzed_at, created_by)
                    VALUES ({id}, {parents.GameId}, {parents.PdfId}, 'Catan', 'Si commercia', 0.9, {unique}, now(),
                            {author});
                    """, Ct);
                break;
            case AuthorTable.SharedGameDeleteRequest:
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO shared_game_delete_requests (id, shared_game_id, requested_by, reason)
                    VALUES ({id}, {parents.GameId}, {author}, 'È un doppione');
                    """, Ct);
                break;
            case AuthorTable.SharedGameDocument:
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO shared_game_documents (id, shared_game_id, pdf_document_id, document_type, version,
                                                       created_by)
                    VALUES ({id}, {parents.GameId}, {parents.PdfId}, 0, {unique}, {author});
                    """, Ct);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(table), table, "not a table of this test");
        }

        return id;
    }

    // ---- plumbing ----

    /// <summary>The author of each of <paramref name="ids"/> that is still in <paramref name="table"/>.</summary>
    private static async Task<Dictionary<Guid, Guid?>> ReadAuthorsAsync(
        string connectionString, AuthorTable table, Guid[] ids)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        // Constant texts only (CA2100): the ids go in as a parameter.
        var sql = table switch
        {
            AuthorTable.CatalogSeedDraft =>
                "SELECT id, created_by_user_id FROM catalog_seed_drafts WHERE id = ANY(@ids)",
            AuthorTable.DocumentEvaluationRun =>
                "SELECT \"Id\", \"TriggeredByAdminId\" FROM document_evaluation_runs WHERE \"Id\" = ANY(@ids)",
            AuthorTable.GameStateTemplate =>
                "SELECT id, created_by FROM game_state_templates WHERE id = ANY(@ids)",
            AuthorTable.PlaygroundTestScenario =>
                "SELECT id, created_by FROM knowledge_base.playground_test_scenarios WHERE id = ANY(@ids)",
            AuthorTable.RulebookAnalysis =>
                "SELECT id, created_by FROM rulebook_analyses WHERE id = ANY(@ids)",
            AuthorTable.SharedGameDeleteRequest =>
                "SELECT id, requested_by FROM shared_game_delete_requests WHERE id = ANY(@ids)",
            AuthorTable.SharedGameDocument =>
                "SELECT id, created_by FROM shared_game_documents WHERE id = ANY(@ids)",
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, "not a table of this test"),
        };
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("ids", ids);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var authors = new Dictionary<Guid, Guid?>();
        while (await reader.ReadAsync(Ct))
        {
            authors[reader.GetGuid(0)] = reader.IsDBNull(1) ? null : reader.GetGuid(1);
        }

        return authors;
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
