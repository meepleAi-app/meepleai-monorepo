using System.Text.Json;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Scheduling;
using Api.BoundedContexts.SystemConfiguration.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Quartz;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Infrastructure.Scheduling;

/// <summary>
/// #5515: <see cref="KbCoverageComputeJob"/> writes the coverage of every catalog game into <c>KB:Coverage:{gameId}</c>,
/// which the KB badge shows to every user. It never saved: it wrote as a "system user" (<c>00000000-…-001</c>) that is
/// no user, the key <c>FK_system_configurations_users_CreatedByUserId</c> refused the one save after the loop (23503),
/// and the outer catch logged it. Now the author is NULL, only the PDFs everyone may read count, and a value that has not
/// changed is not written again.
/// </summary>
/// <remarks>
/// On Postgres, because the defect was the key: EF InMemory has none. The job is built by hand, as the integration hosts
/// remove the scheduled services.
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5515")]
public sealed class KbCoverageComputeJobIntegrationTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private string _databaseName = string.Empty;
    private ServiceProvider _serviceProvider = null!;

    /// <summary>The staff uploader of the public PDFs.</summary>
    private readonly Guid _editor = Guid.NewGuid();

    /// <summary>A user who uploads a private PDF on the same catalog game.</summary>
    private readonly Guid _user = Guid.NewGuid();

    /// <summary>A catalog game with a public rulebook and a user's private errata.</summary>
    private readonly Guid _gameId = Guid.NewGuid();

    /// <summary>A catalog game with only a user's private PDF.</summary>
    private readonly Guid _privateOnlyGameId = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public KbCoverageComputeJobIntegrationTests(SharedTestcontainersFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_kbcoverage_{Guid.NewGuid():N}";
        var conn = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);
        _serviceProvider = IntegrationServiceCollectionBuilder.CreateBase(conn).BuildServiceProvider();

        await using var scope = _serviceProvider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        await db.Database.MigrateAsync(Ct);

        foreach (var (id, mail, role) in new[] { (_editor, "editor-kbcov@meepleai.dev", "Editor"), (_user, "user-kbcov@meepleai.dev", "User") })
        {
            db.Users.Add(new UserEntity
            {
                Id = id,
                Email = mail,
                DisplayName = mail,
                Role = role,
                Tier = "Free",
                CreatedAt = DateTime.UtcNow,
            });
        }

        foreach (var (id, title) in new[] { (_gameId, "The game"), (_privateOnlyGameId, "Another game") })
        {
            db.SharedGames.Add(new SharedGameEntity
            {
                Id = id,
                Title = title,
                YearPublished = 2024,
                MinPlayers = 2,
                MaxPlayers = 4,
                PlayingTimeMinutes = 60,
                CreatedAt = DateTime.UtcNow,
            });
        }

        await db.SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _serviceProvider.DisposeAsync();
        try
        {
            await _fixture.DropIsolatedDatabaseAsync(_databaseName);
        }
        catch
        {
            // Best-effort cleanup: isolation is already guaranteed by the dedicated database.
        }
    }

    [Fact]
    public async Task TheCoverage_IsSaved_WithoutAnAuthor_CountingOnlyThePdfsEveryoneMayRead()
    {
        await SeedPdfAsync(_editor, _gameId, isPublic: true, "Rulebook", chunks: 20);
        await SeedPdfAsync(_user, _gameId, isPublic: false, "Errata", chunks: 180);
        await SeedPdfAsync(_user, _privateOnlyGameId, isPublic: false, "Rulebook", chunks: 50);

        var result = await RunJobAsync();

        Read(result, "Success").Should().Be(true, $"the job must save; it answered {JsonSerializer.Serialize(result)}");
        var row = await ReadCoverageAsync(_gameId);
        row.Should().NotBeNull("the coverage of a game with a public PDF is saved");
        row!.CreatedByUserId.Should().BeNull("a job has no user");
        row.Version.Should().Be(1);
        // The public rulebook alone: 50 + 2 (20 chunks of 200) + 10 (fresh). The private errata would add 5 + 18.
        Coverage(row).Should().Be((62, "Standard"));
        (await ReadCoverageAsync(_privateOnlyGameId)).Should().BeNull("a game with no public PDF has nothing to show to everyone");
    }

    [Fact]
    public async Task AValueThatHasNotChanged_IsNotWrittenAgain_AndAChangedOneIsUpdatedWithoutAnAuthor()
    {
        await SeedPdfAsync(_editor, _gameId, isPublic: true, "Rulebook", chunks: 20);
        var errata = await SeedPdfAsync(_user, _gameId, isPublic: false, "Errata", chunks: 180);
        await RunJobAsync();
        var first = await ReadCoverageAsync(_gameId);

        await RunJobAsync();

        var second = await ReadCoverageAsync(_gameId);
        second!.Version.Should().Be(1, "the value did not change");
        second.UpdatedAt.Should().Be(first!.UpdatedAt);

        // The user contributes the errata: now everyone may read it.
        await using (var scope = _serviceProvider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            await db.PdfDocuments.Where(p => p.Id == errata)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsPublic, true), Ct);
        }

        var result = await RunJobAsync();

        Read(result, "Success").Should().Be(true, $"the update must save; it answered {JsonSerializer.Serialize(result)}");
        var third = await ReadCoverageAsync(_gameId);
        third!.Version.Should().Be(2);
        third.UpdatedByUserId.Should().BeNull("a job has no user");
        third.CreatedByUserId.Should().BeNull();
        Coverage(third).Should().Be((85, "Complete"));
    }

    // ---- seeding ----

    private async Task<Guid> SeedPdfAsync(Guid uploader, Guid sharedGameId, bool isPublic, string category, int chunks)
    {
        var pdfId = Guid.NewGuid();
        await using var scope = _serviceProvider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = sharedGameId,
            UploadedByUserId = uploader,
            IsPublic = isPublic,
            IsActiveForRag = true,
            DocumentCategory = category,
            FileName = $"{category}-{pdfId:N}.pdf",
            FilePath = $"/test/{category}-{pdfId:N}.pdf",
            FileSizeBytes = 1024,
            ContentType = "application/pdf",
            ContentHash = $"hash-{pdfId:N}",
            UploadedAt = DateTime.UtcNow,
            ProcessingState = "Ready",
        });
        db.VectorDocuments.Add(new VectorDocumentEntity
        {
            Id = Guid.NewGuid(),
            GameId = sharedGameId,
            SharedGameId = sharedGameId,
            PdfDocumentId = pdfId,
            ChunkCount = chunks,
            TotalCharacters = chunks * 100,
            IndexingStatus = "completed",
            IndexedAt = DateTime.UtcNow,
            EmbeddingModel = "test-model",
            EmbeddingDimensions = 1024,
        });
        await db.SaveChangesAsync(Ct);
        return pdfId;
    }

    // ---- plumbing ----

    /// <summary>One run, in its own scope, as Quartz gives it: the job's own context, repository and unit of work.</summary>
    private async Task<object?> RunJobAsync()
    {
        await using var scope = _serviceProvider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var job = new KbCoverageComputeJob(
            db,
            new ConfigurationRepository(db, scope.ServiceProvider.GetRequiredService<IDomainEventCollector>()),
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>(),
            NullLogger<KbCoverageComputeJob>.Instance);

        var context = new Mock<IJobExecutionContext>();
        context.Setup(c => c.CancellationToken).Returns(Ct);
        context.Setup(c => c.FireTimeUtc).Returns(DateTimeOffset.UtcNow);
        context.SetupProperty(c => c.Result);

        await job.Execute(context.Object);
        return context.Object.Result;
    }

    private async Task<SystemConfigurationEntity?> ReadCoverageAsync(Guid gameId)
    {
        await using var scope = _serviceProvider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var key = $"KB:Coverage:{gameId}";
        return await db.SystemConfigurations.AsNoTracking().SingleOrDefaultAsync(c => c.Key == key, Ct);
    }

    private static (int Score, string? Level) Coverage(SystemConfigurationEntity row)
    {
        using var json = JsonDocument.Parse(row.Value);
        return (json.RootElement.GetProperty("score").GetInt32(), json.RootElement.GetProperty("level").GetString());
    }

    /// <summary>A property of the anonymous object the job leaves in <c>context.Result</c>.</summary>
    private static object? Read(object? result, string property) =>
        result?.GetType().GetProperty(property)?.GetValue(result);
}
