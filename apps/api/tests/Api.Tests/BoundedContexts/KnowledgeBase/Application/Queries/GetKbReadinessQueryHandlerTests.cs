using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// Integration tests for <see cref="GetKbReadinessQueryHandler"/> (Session Flow v2.1 — T3).
/// Uses an isolated PostgreSQL database (via <see cref="SharedTestcontainersFixture"/>)
/// and the T0 seeders to exercise real EF Core queries — no InMemory provider.
/// </summary>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Feature", "SessionFlowV2.1")]
public sealed class GetKbReadinessQueryHandlerTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private string _databaseName = string.Empty;
    private string _isolatedDbConnectionString = string.Empty;
    private ServiceProvider? _serviceProvider;
    private MeepleAiDbContext? _dbContext;

    private static CancellationToken TestCancellationToken => TestContext.Current.CancellationToken;

    /// <summary>Someone who uploaded nothing: the seeded PDFs are public, the catalog's KB.</summary>
    private static readonly PdfViewer AUser = PdfViewer.User(Guid.NewGuid());

    public GetKbReadinessQueryHandlerTests(SharedTestcontainersFixture fixture)
    {
        _fixture = fixture;
    }

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_kbreadiness_{Guid.NewGuid():N}";
        _isolatedDbConnectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);

        var services = IntegrationServiceCollectionBuilder.CreateBase(_isolatedDbConnectionString);
        _serviceProvider = services.BuildServiceProvider();
        _dbContext = _serviceProvider.GetRequiredService<MeepleAiDbContext>();

        // Apply migrations — retry a few times to tolerate transient Npgsql startup errors.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await _dbContext.Database.MigrateAsync(TestCancellationToken);
                break;
            }
            catch (NpgsqlException) when (attempt < 2)
            {
                await Task.Delay(500, TestCancellationToken);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _dbContext?.Dispose();
        if (_serviceProvider is not null)
        {
            await _serviceProvider.DisposeAsync();
        }

        if (!string.IsNullOrEmpty(_databaseName))
        {
            try
            {
                await _fixture.DropIsolatedDatabaseAsync(_databaseName);
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    [Fact]
    public async Task Handle_NoGameFound_ReturnsNoneAndNotReady()
    {
        // Arrange
        var handler = new GetKbReadinessQueryHandler(_dbContext!);
        var query = new GetKbReadinessQuery(Guid.NewGuid(), AUser);

        // Act
        var result = await handler.Handle(query, TestCancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.IsReady.Should().BeFalse();
        result.State.Should().Be("None");
        result.ReadyPdfCount.Should().Be(0);
        result.FailedPdfCount.Should().Be(0);
        result.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ReadyPdfWithCompletedVector_ReturnsReady()
    {
        // Arrange
        var gameId = await _fixture.SeedGameWithIndexedPdfAsync(_dbContext!, vectorCount: 5);
        var handler = new GetKbReadinessQueryHandler(_dbContext!);

        // Act
        var result = await handler.Handle(new GetKbReadinessQuery(gameId, AUser), TestCancellationToken);

        // Assert
        result.IsReady.Should().BeTrue();
        result.State.Should().Be("Ready");
        result.ReadyPdfCount.Should().Be(1);
        result.FailedPdfCount.Should().Be(0);
        result.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ReadyPdfButMissingVector_ReturnsVectorPendingAndNotReady()
    {
        // Arrange — seeder with vectorCount:0 omits the VectorDocument row.
        var gameId = await _fixture.SeedGameWithIndexedPdfAsync(_dbContext!, vectorCount: 0);
        var handler = new GetKbReadinessQueryHandler(_dbContext!);

        // Act
        var result = await handler.Handle(new GetKbReadinessQuery(gameId, AUser), TestCancellationToken);

        // Assert
        result.IsReady.Should().BeFalse();
        result.State.Should().Be("VectorPending");
        result.ReadyPdfCount.Should().Be(1);
        result.FailedPdfCount.Should().Be(0);
    }

    // --- #5288: ready means the search can read an index, whatever the PDF's state -------------------------------

    [Fact]
    public async Task Handle_AQueuedReindex_PdfBackToPending_WithItsIndexStillThere_IsReady()
    {
        // The case of #5288: the session refused to start (422 kb_not_ready) while the answers read the old index.
        var gameId = await _fixture.SeedGameWithIndexedPdfAsync(_dbContext!, vectorCount: 3);
        await SetPdfStateAsync(gameId, "Pending");

        var result = await new GetKbReadinessQueryHandler(_dbContext!).Handle(new GetKbReadinessQuery(gameId, AUser), TestCancellationToken);

        result.IsReady.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_AFailedReindex_WithItsIndexStillThere_IsReady_AndNotCountedAsFailed()
    {
        var gameId = await _fixture.SeedGameWithIndexedPdfAsync(_dbContext!, vectorCount: 3);
        await SetPdfStateAsync(gameId, "Failed");

        var result = await new GetKbReadinessQueryHandler(_dbContext!).Handle(new GetKbReadinessQuery(gameId, AUser), TestCancellationToken);

        result.IsReady.Should().BeTrue();
        result.FailedPdfCount.Should().Be(0);
    }

    [Fact]
    public async Task Handle_ACompletedIndexWithNoChunk_IsNotReady()
    {
        // A session started on it had nothing to read.
        var gameId = await _fixture.SeedGameWithIndexedPdfAsync(_dbContext!, vectorCount: 3);
        await _dbContext!.VectorDocuments
            .Where(v => v.SharedGameId == gameId || v.GameId == gameId)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.ChunkCount, 0), TestCancellationToken);

        var result = await new GetKbReadinessQueryHandler(_dbContext!).Handle(new GetKbReadinessQuery(gameId, AUser), TestCancellationToken);

        result.IsReady.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_TheOnlyPdfTakenOutOfTheSearch_IsNotReady()
    {
        // #5289: the search does not read it.
        var gameId = await _fixture.SeedGameWithIndexedPdfAsync(_dbContext!, vectorCount: 3);
        await _dbContext!.PdfDocuments
            .Where(p => p.SharedGameId == gameId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActiveForRag, false), TestCancellationToken);

        var result = await new GetKbReadinessQueryHandler(_dbContext!).Handle(new GetKbReadinessQuery(gameId, AUser), TestCancellationToken);

        result.IsReady.Should().BeFalse();
        result.State.Should().Be("None", "a PDF taken out of the search is not part of the KB, not even as «VectorPending»");
    }

    [Fact]
    public async Task TheRepository_FindsTheSearchablyIndexedPdfs_OnPostgres()
    {
        // #5288: which PDFs of the list have a searchable index (GetPdfDocumentsByGameQueryHandler). The answer paths read
        // the same KbIndex inside their readiness query since #5398 (PdfDocumentRepository.GetReadinessRowsAsync).
        var indexedGame = await _fixture.SeedGameWithIndexedPdfAsync(_dbContext!, vectorCount: 3);
        var emptyIndexGame = await _fixture.SeedGameWithIndexedPdfAsync(_dbContext!, vectorCount: 0);
        var pdfIds = await _dbContext!.PdfDocuments
            .Where(p => p.SharedGameId == indexedGame || p.SharedGameId == emptyIndexGame)
            .Select(p => new { p.Id, p.SharedGameId })
            .ToListAsync(TestCancellationToken);
        var repository = new Api.BoundedContexts.DocumentProcessing.Infrastructure.Persistence.PdfDocumentRepository(
            _dbContext!, Moq.Mock.Of<Api.SharedKernel.Application.Services.IDomainEventCollector>());

        var found = await repository.FindIdsWithSearchableIndexAsync(pdfIds.Select(p => p.Id), TestCancellationToken);

        found.Should().BeEquivalentTo(pdfIds.Where(p => p.SharedGameId == indexedGame).Select(p => p.Id));
    }

    private async Task SetPdfStateAsync(Guid gameId, string state)
    {
        await _dbContext!.PdfDocuments
            .Where(p => p.SharedGameId == gameId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ProcessingState, state), TestCancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    [Fact]
    public async Task Handle_MixedReadyAndFailedPdfs_ReturnsPartiallyReadyWithWarning()
    {
        // Arrange — 1 Ready (with a completed vector) + 1 Failed.
        var gameId = await _fixture.SeedGameWithMixedPdfsAsync(
            _dbContext!,
            indexedCount: 1,
            failedCount: 1,
            vectorsPerIndexed: 3);

        var handler = new GetKbReadinessQueryHandler(_dbContext!);

        // Act
        var result = await handler.Handle(new GetKbReadinessQuery(gameId, AUser), TestCancellationToken);

        // Assert
        result.IsReady.Should().BeTrue();
        result.State.Should().Be("PartiallyReady");
        result.ReadyPdfCount.Should().Be(1);
        result.FailedPdfCount.Should().Be(1);
        result.Warnings.Should().NotBeEmpty();
        result.Warnings.Should().ContainSingle(w => w.Contains("failed to index", StringComparison.OrdinalIgnoreCase));
    }

    // ─── #5281: ready for whom asks — the PDFs the answers read for them (ADR-101) ───

    [Fact]
    public async Task Handle_AnotherUsersPrivateReadyPdf_DoesNotMakeTheGameReadyForMe()
    {
        var gameId = await TestSessionHelper.SeedSharedGameAsync(_dbContext!, "Readiness of a private upload");
        var uploader = await SeedUserAsync();
        await AddPdfAsync(gameId, uploader, "Ready", isPublic: false, indexed: true);
        var handler = new GetKbReadinessQueryHandler(_dbContext!);

        var forMe = await handler.Handle(new GetKbReadinessQuery(gameId, AUser), TestCancellationToken);
        var forTheUploader = await handler.Handle(new GetKbReadinessQuery(gameId, PdfViewer.User(uploader)), TestCancellationToken);

        forMe.IsReady.Should().BeFalse("the answers would never read that PDF for me");
        forMe.State.Should().Be("None");
        forMe.ReadyPdfCount.Should().Be(0);
        forTheUploader.IsReady.Should().BeTrue("their answers read it");
    }

    [Fact]
    public async Task Handle_AnotherUsersPrivateFailedPdf_DoesNotWarnMe()
    {
        var gameId = await _fixture.SeedGameWithIndexedPdfAsync(_dbContext!, vectorCount: 3);
        var uploader = await SeedUserAsync();
        await AddPdfAsync(gameId, uploader, "Failed", isPublic: false, indexed: false);
        var handler = new GetKbReadinessQueryHandler(_dbContext!);

        var forMe = await handler.Handle(new GetKbReadinessQuery(gameId, AUser), TestCancellationToken);
        var forTheUploader = await handler.Handle(new GetKbReadinessQuery(gameId, PdfViewer.User(uploader)), TestCancellationToken);

        forMe.State.Should().Be("Ready", "a document I never see cannot make my answers incomplete");
        forMe.FailedPdfCount.Should().Be(0);
        forMe.Warnings.Should().BeEmpty();
        forTheUploader.State.Should().Be("PartiallyReady");
        forTheUploader.FailedPdfCount.Should().Be(1);
    }

    [Fact]
    public async Task Handle_MyOwnPrivateReadyPdf_MakesTheGameReadyForMe_NotForNobody()
    {
        var gameId = await TestSessionHelper.SeedSharedGameAsync(_dbContext!, "Readiness of my upload");
        var me = await SeedUserAsync();
        await AddPdfAsync(gameId, me, "Ready", isPublic: false, indexed: true);
        var handler = new GetKbReadinessQueryHandler(_dbContext!);

        var forMe = await handler.Handle(new GetKbReadinessQuery(gameId, PdfViewer.User(me)), TestCancellationToken);
        var forNobody = await handler.Handle(new GetKbReadinessQuery(gameId, PdfViewer.PublicOnly), TestCancellationToken);

        forMe.IsReady.Should().BeTrue();
        forMe.ReadyPdfCount.Should().Be(1);
        forNobody.IsReady.Should().BeFalse();
    }

    private async Task<Guid> SeedUserAsync()
    {
        var id = Guid.NewGuid();
        _dbContext!.Users.Add(new UserEntity
        {
            Id = id,
            Email = $"kbreadiness-{id:N}@meepleai.test",
            DisplayName = "Readiness Test User",
            PasswordHash = "test-hash",
            Role = "user",
            Tier = "free",
            CreatedAt = DateTime.UtcNow,
        });
        await _dbContext.SaveChangesAsync(TestCancellationToken);
        return id;
    }

    private async Task AddPdfAsync(Guid gameId, Guid uploader, string state, bool isPublic, bool indexed)
    {
        var pdfId = Guid.NewGuid();
        _dbContext!.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = gameId,
            UploadedByUserId = uploader,
            IsPublic = isPublic,
            FileName = $"{state}.pdf",
            FilePath = $"/test/{pdfId:N}.pdf",
            FileSizeBytes = 1024,
            ContentType = "application/pdf",
            UploadedAt = DateTime.UtcNow,
            ProcessingState = state,
            ProcessedAt = string.Equals(state, "Ready", StringComparison.Ordinal) ? DateTime.UtcNow : null,
        });
        if (indexed)
        {
            _dbContext.VectorDocuments.Add(new VectorDocumentEntity
            {
                Id = Guid.NewGuid(),
                PdfDocumentId = pdfId,
                GameId = gameId,
                ChunkCount = 3,
                TotalCharacters = 1500,
                IndexingStatus = "completed",
                IndexedAt = DateTime.UtcNow,
                EmbeddingModel = "test-embed",
                EmbeddingDimensions = 768,
            });
        }

        await _dbContext.SaveChangesAsync(TestCancellationToken);
    }
}
