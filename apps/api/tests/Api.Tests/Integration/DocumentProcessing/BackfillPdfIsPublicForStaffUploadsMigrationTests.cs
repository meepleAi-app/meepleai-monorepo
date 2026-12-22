using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Api.Tests.Integration.DocumentProcessing;

/// <summary>
/// #5281 — from now on a PDF answers only its uploader unless it is public, and the uploads of the staff were born
/// private: the migration makes public the PDFs an editor or an admin uploaded on a catalog game, on Postgres, and
/// leaves every other PDF as it was.
/// </summary>
/// <remarks>
/// The rows are written with the EF model of today at the schema of the migration before, except the catalog game and
/// the users: <c>AddGameTint</c> (#5305), a later migration, added columns to <c>shared_games</c> that the EF model
/// writes and the schema of the migration before does not have (#5318), and <c>AddPlayerFindability</c> (#5447) did the
/// same to <c>users</c> (#5553). Those rows are written with SQL, as <c>TruncateLivePlayerNamesMigrationTests</c> does,
/// with the columns that have no default. Any later migration that adds a column to the other tables here asks the
/// same of their rows.
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "5281")]
public sealed class BackfillPdfIsPublicForStaffUploadsMigrationTests(SharedTestcontainersFixture fixture)
{
    private const string Previous = "20261208100913_AddContactMessages";
    private const string Backfill = "20261209101627_BackfillPdfIsPublicForStaffUploads";

    [Fact]
    public async Task Migration_MakesPublicTheStaffsCatalogUploads_AndNothingElse()
    {
        var ct = TestContext.Current.CancellationToken;
        var databaseName = $"backfill_public_{Guid.NewGuid():N}";
        var connectionString = await fixture.CreateIsolatedDatabaseAsync(databaseName);
        try
        {
            await using var context = fixture.CreateDbContext(connectionString);
            var migrator = context.GetService<IMigrator>();
            await migrator.MigrateAsync(Previous, ct);

            var game = Guid.NewGuid();
            await context.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO shared_games (id, title, year_published, description, min_players, max_players,
                    playing_time_minutes, min_age, ""GameDataStatus"", ""HasUploadedPdf"", created_by)
                VALUES ({game}, 'Backfill game', 2024, '', 1, 4, 30, 0, 0, false, {Guid.Empty})", ct);
            var uploaders = new Dictionary<string, Guid>();
            foreach (var role in new[] { "user", "creator", "editor", "admin", "superadmin", "Admin" })
            {
                var id = Guid.NewGuid();
                uploaders[role] = id;
                // users keeps the quoted PascalCase column names of the entity (#5553: see the remarks).
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO users ("Id", "Email", "DisplayName", "Role", "Tier", "Status", "CreatedAt",
                                       "IsContributor", "IsDemoAccount", "IsSuspended", "OnboardingCompleted",
                                       "OnboardingSkipped")
                    VALUES ({id}, {$"{role}-{id:N}@test.com"}, {role}, {role}, 'free', 'Active', now(),
                            false, false, false, true, false);
                    """, ct);
            }

            var privateGame = Guid.NewGuid();
            context.PrivateGames.Add(new PrivateGameEntity
            {
                Id = privateGame, OwnerId = uploaders["admin"], Title = "A prototype", MinPlayers = 1, MaxPlayers = 4,
                Source = Api.BoundedContexts.UserLibrary.Domain.Enums.PrivateGameSource.Manual,
            });
            var catalogPdfs = uploaders.ToDictionary(u => u.Key, u => Pdf(context, u.Value, game, null));
            var adminsPrivateGamePdf = Pdf(context, uploaders["admin"], null, privateGame);
            // The private PDF of a library entry has the shape of a catalog upload (the domain constructor puts the
            // game in SharedGameId): the entry that points to it is what tells it apart (review of #5294).
            var adminsLibraryPdf = Pdf(context, uploaders["admin"], game, null);
            await context.SaveChangesAsync(ct);
            context.UserLibraryEntries.Add(new UserLibraryEntryEntity
            {
                Id = Guid.NewGuid(), UserId = uploaders["admin"], SharedGameId = game, PrivatePdfId = adminsLibraryPdf,
            });
            await context.SaveChangesAsync(ct);

            await migrator.MigrateAsync(Backfill, ct);

            var isPublic = await context.PdfDocuments.AsNoTracking()
                .ToDictionaryAsync(p => p.Id, p => p.IsPublic, ct);
            isPublic[catalogPdfs["user"]].Should().BeFalse("a user's upload stays theirs");
            isPublic[catalogPdfs["creator"]].Should().BeFalse("a creator is not staff");
            isPublic[catalogPdfs["editor"]].Should().BeTrue();
            isPublic[catalogPdfs["admin"]].Should().BeTrue();
            isPublic[catalogPdfs["superadmin"]].Should().BeTrue();
            isPublic[catalogPdfs["Admin"]].Should().BeTrue("a role written by hand in another case is still the role");
            isPublic[adminsPrivateGamePdf].Should().BeFalse("a private game's PDF stays its owner's");
            isPublic[adminsLibraryPdf].Should().BeFalse("a library entry's private PDF stays its owner's, staff or not");
        }
        finally
        {
            await fixture.DropIsolatedDatabaseAsync(databaseName);
        }
    }

    private static Guid Pdf(Api.Infrastructure.MeepleAiDbContext context, Guid uploader, Guid? sharedGameId, Guid? privateGameId)
    {
        var id = Guid.NewGuid();
        context.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = id,
            FileName = "rules.pdf",
            FilePath = $"pdfs/{id:N}/{id:N}_rules.pdf",
            FileSizeBytes = 48,
            UploadedByUserId = uploader,
            UploadedAt = DateTime.UtcNow,
            ProcessingState = "Ready",
            SharedGameId = sharedGameId,
            PrivateGameId = privateGameId,
            IsPublic = false,
        });
        return id;
    }
}
