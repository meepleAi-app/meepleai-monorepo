using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.DocumentProcessing;
using Api.Infrastructure.Entities.DomainEventLog;
using Api.Infrastructure.Migrations;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Api.Tests.Integration.KnowledgeBase;

/// <summary>
/// #5324: the migration that adds <c>vector_documents.first_indexed_at</c> fills it, on Postgres, for every index that
/// was completed at least once, with the earliest completion on record: <c>"IndexedAt"</c> (the last one), the first
/// <c>Completed</c> processing job of the PDF and its first <c>kb.doc.indexed</c> event. A reindex or a re-embedding moves
/// only the first, so an old KB stays old wherever a job or an event survives.
/// </summary>
/// <remarks>
/// The matrix runs the very SQL of the migration (<c>BackfillSql</c>) on a database at today's schema, so a later
/// migration on these tables does not break it. One more test goes through the migrator, from the migration before,
/// to prove the migration runs it: there the vector_documents row and the user are written with SQL, because the EF
/// model of today writes columns the schema before does not have — the new column, and those later migrations added to
/// <c>users</c> (#5553). A later migration that adds a column to the other tables written there asks the same of their
/// rows.
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5324")]
public sealed class FirstIndexedAtBackfillIntegrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261210074428_AddGameTint";
    private const string Target = "20261213174105_AddFirstIndexedAtToVectorDocuments";

    private static readonly DateTime LastWeek = new(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Spring = new(2026, 4, 2, 9, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime Summer = new(2026, 7, 15, 18, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheBackfill_DatesEveryIndexCompletedOnce_ByItsEarliestRecordedCompletion()
    {
        var databaseName = $"backfill_first_index_{Guid.NewGuid():N}";
        var connectionString = await fixture.CreateIsolatedDatabaseAsync(databaseName);
        try
        {
            await using var db = fixture.CreateDbContext(connectionString);
            await db.Database.MigrateAsync(Ct);
            var user = AddUser(db);

            // Written once: its only completion.
            var once = AddIndex(db, user, "completed", indexedAt: Spring);
            // Re-embedded last week; its first job completed in spring. A failed job, older still, is no completion.
            var reembedded = AddIndex(db, user, "completed", indexedAt: LastWeek);
            AddJob(db, user, reembedded.Pdf, "Completed", Summer);
            AddJob(db, user, reembedded.Pdf, "Completed", Spring);
            AddJob(db, user, reembedded.Pdf, "Failed", Spring.AddDays(-30));
            // Reindexed last week through the inline upload path, which has no job but raised kb.doc.indexed in spring.
            // Another event of the PDF, older still, says nothing about its index.
            var reindexed = AddIndex(db, user, "completed", indexedAt: LastWeek);
            AddEvent(db, reindexed.Pdf, "kb.doc.indexed", Spring);
            AddEvent(db, reindexed.Pdf, "pdf.state.changed", Spring.AddDays(-30));
            // A reindex in flight, or failed: the index was completed before, and that is when it was first.
            var inFlight = AddIndex(db, user, "processing", indexedAt: Summer);
            var failedReindex = AddIndex(db, user, "failed", indexedAt: Summer);
            // Never completed as this row: an earlier index of the PDF, removed from the KB (RemoveDocumentFromKb),
            // left a Completed job and a kb.doc.indexed event. The row has no IndexedAt, and its own first
            // completion will date it.
            var neverCompleted = AddIndex(db, user, "failed", indexedAt: null);
            AddJob(db, user, neverCompleted.Pdf, "Completed", Spring);
            AddEvent(db, neverCompleted.Pdf, "kb.doc.indexed", Spring);
            // Already dated: the backfill leaves it.
            var dated = AddIndex(db, user, "completed", indexedAt: LastWeek, firstIndexedAt: Summer);
            await db.SaveChangesAsync(Ct);

            await db.Database.ExecuteSqlRawAsync(AddFirstIndexedAtToVectorDocuments.BackfillSql, Ct);

            var first = await db.VectorDocuments.AsNoTracking().ToDictionaryAsync(v => v.Id, v => v.FirstIndexedAt, Ct);
            first[once.Index].Should().Be(Spring);
            first[reembedded.Index].Should().Be(Spring, "the first Completed job is older than the last write");
            first[reindexed.Index].Should().Be(Spring, "the kb.doc.indexed event is older than the last write");
            first[inFlight.Index].Should().Be(Summer);
            first[failedReindex.Index].Should().Be(Summer);
            first[neverCompleted.Index].Should().BeNull(
                "a row never completed is dated by its own first completion, not by an older index of its PDF");
            first[dated.Index].Should().Be(Summer);
        }
        finally
        {
            await fixture.DropIsolatedDatabaseAsync(databaseName);
        }
    }

    [Fact]
    public async Task TheMigration_AddsTheColumnAndRunsTheBackfill()
    {
        var databaseName = $"migrate_first_index_{Guid.NewGuid():N}";
        var connectionString = await fixture.CreateIsolatedDatabaseAsync(databaseName);
        try
        {
            await using var db = fixture.CreateDbContext(connectionString);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(Previous, Ct);
            var user = await InsertUserWithSqlAsync(db);
            var pdf = AddPdf(db, user);
            AddJob(db, user, pdf, "Completed", Spring);
            await db.SaveChangesAsync(Ct);
            var index = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO vector_documents (""Id"", ""PdfDocumentId"", ""ChunkCount"", ""TotalCharacters"",
                    ""IndexingStatus"", ""IndexedAt"", ""EmbeddingModel"", ""EmbeddingDimensions"")
                VALUES ({index}, {pdf}, 3, 300, 'completed', {LastWeek}, 'test-model', 768)", Ct);

            await migrator.MigrateAsync(Target, Ct);

            (await db.VectorDocuments.AsNoTracking().SingleAsync(v => v.Id == index, Ct)).FirstIndexedAt
                .Should().Be(Spring, "re-embedded last week, first completed in spring");
        }
        finally
        {
            await fixture.DropIsolatedDatabaseAsync(databaseName);
        }
    }

    /// <summary>
    /// The user of the test that starts at the migration before: written with SQL, because the EF model of today writes
    /// the columns later migrations added to <c>users</c> (<c>"FindableByName"</c>, #5447), which the schema before does
    /// not have (#5553). The columns are the ones with no default, as in the other migration tests.
    /// </summary>
    private static async Task<Guid> InsertUserWithSqlAsync(MeepleAiDbContext db)
    {
        var id = Guid.NewGuid();
        // users keeps the quoted PascalCase column names of the entity.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users ("Id", "Email", "DisplayName", "Role", "Tier", "Status", "CreatedAt", "IsContributor",
                               "IsDemoAccount", "IsSuspended", "OnboardingCompleted", "OnboardingSkipped")
            VALUES ({id}, {$"backfill-{id:N}@test.local"}, 'Backfill', 'admin', 'free', 'Active', now(), false,
                    false, false, true, false);
            """, Ct);
        return id;
    }

    private static Guid AddUser(MeepleAiDbContext db)
    {
        var id = Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = id, Email = $"backfill-{id:N}@test.local", DisplayName = "Backfill", Role = "admin", Tier = "free",
            CreatedAt = DateTime.UtcNow,
        });
        return id;
    }

    private static Guid AddPdf(MeepleAiDbContext db, Guid uploader)
    {
        var id = Guid.NewGuid();
        db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = id, FileName = "rules.pdf", FilePath = $"pdfs/{id:N}/rules.pdf", FileSizeBytes = 48,
            UploadedByUserId = uploader, UploadedAt = Spring.AddDays(-1), ProcessingState = "Ready",
        });
        return id;
    }

    private static (Guid Pdf, Guid Index) AddIndex(
        MeepleAiDbContext db, Guid uploader, string status, DateTime? indexedAt, DateTime? firstIndexedAt = null)
    {
        var pdf = AddPdf(db, uploader);
        var index = Guid.NewGuid();
        db.VectorDocuments.Add(new VectorDocumentEntity
        {
            Id = index, PdfDocumentId = pdf, ChunkCount = 3, TotalCharacters = 300, IndexingStatus = status,
            IndexedAt = indexedAt, FirstIndexedAt = firstIndexedAt, EmbeddingModel = "test-model", EmbeddingDimensions = 768,
        });
        return (pdf, index);
    }

    private static void AddJob(MeepleAiDbContext db, Guid user, Guid pdf, string status, DateTime completedAt) =>
        db.ProcessingJobs.Add(new ProcessingJobEntity
        {
            PdfDocumentId = pdf, UserId = user, Status = status,
            CreatedAt = completedAt.AddMinutes(-5), StartedAt = completedAt.AddMinutes(-4), CompletedAt = completedAt,
        });

    private static void AddEvent(MeepleAiDbContext db, Guid pdf, string eventType, DateTime occurredAt) =>
        db.DomainEventLogs.Add(new DomainEventLogEntity
        {
            EventId = Guid.NewGuid(), EventType = eventType, AggregateId = pdf, AggregateType = "PdfDocument",
            PayloadJson = "{}", OccurredAt = occurredAt, LoggedAt = occurredAt,
        });
}
