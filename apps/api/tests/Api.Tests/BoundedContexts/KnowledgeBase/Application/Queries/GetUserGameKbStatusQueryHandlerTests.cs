using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetUserGameKbStatus;
using Api.BoundedContexts.SystemConfiguration.Domain.Repositories;
using Api.BoundedContexts.SystemConfiguration.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.KnowledgeBase;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using NSubstitute;
using Xunit;
using SystemConfig = Api.BoundedContexts.SystemConfiguration.Domain.Entities.SystemConfiguration;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// Unit tests for GetUserGameKbStatusQueryHandler.
/// KB-03: User-facing per-game KB status query.
/// Issue #1529: Extended coverage for chunk/embedding counts, last-reindex/RAPTOR
/// timestamps, and lifetime/last-7-days cost aggregates with explicit null-default
/// scenarios for each new field.
/// </summary>
/// <remarks>
/// #5288: the KB is the PDFs of the catalog game the user may read, with a searchable index, read from the database: the
/// rows are seeded (a public, indexed PDF of a catalog game), not stubbed through a repository. Which PDFs count is proven
/// on Postgres in <see cref="GetUserGameKbStatusSearchableIndexIntegrationTests"/>; here, what the handler builds on them.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
public sealed class GetUserGameKbStatusQueryHandlerTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly IConfigurationRepository _configRepoMock;
    private readonly MeepleAiDbContext _db;
    private readonly GetUserGameKbStatusQueryHandler _sut;

    public GetUserGameKbStatusQueryHandlerTests()
    {
        _configRepoMock = Substitute.For<IConfigurationRepository>();

        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new MeepleAiDbContext(
            options,
            new Mock<IMediator>().Object,
            new Mock<IDomainEventCollector>().Object);

        _sut = new GetUserGameKbStatusQueryHandler(
            _configRepoMock,
            _db);
    }

    [Fact]
    public async Task Handle_NoDocuments_ReturnsNotIndexed()
    {
        // Arrange
        var gameId = await SeedGameAsync();

        // Act
        var result = await _sut.Handle(
            new GetUserGameKbStatusQuery(gameId, UserId), CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.GameId.Should().Be(gameId);
        result.IsIndexed.Should().BeFalse();
        result.DocumentCount.Should().Be(0);
        result.CoverageScore.Should().Be(0);
        result.CoverageLevel.Should().Be("None");
        result.SuggestedQuestions.Should().BeEmpty();

        // Issue #1529 null-default policy
        result.ChunksCount.Should().Be(0);
        result.EmbeddingsCount.Should().Be(0);
        result.LastReindexAt.Should().BeNull();
        result.RaptorLastRebuildAt.Should().BeNull();
        result.LifetimeCostUsd.Should().Be(0.00m);
        result.CostHistoryLast7Days.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_HasDocuments_NoCoverageConfig_ReturnsIndexedWithDefaults()
    {
        // Arrange
        var gameId = await SeedGameAsync();
        var indexedAt = new DateTime(2026, 4, 1, 9, 0, 0, DateTimeKind.Utc);
        await SeedIndexedPdfAsync(gameId, chunks: 10, indexedAt);

        _configRepoMock
            .GetByKeyAsync(
                Arg.Any<string>(),
                Arg.Any<string?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns((SystemConfig?)null);

        // Act
        var result = await _sut.Handle(
            new GetUserGameKbStatusQuery(gameId, UserId), CancellationToken.None);

        // Assert
        result.IsIndexed.Should().BeTrue();
        result.DocumentCount.Should().Be(1);
        result.CoverageScore.Should().Be(0);
        result.CoverageLevel.Should().Be("None");
        result.SuggestedQuestions.Should().BeEmpty();

        // #1529: single 10-chunk doc → ChunksCount=10, EmbeddingsCount=10 (1:1 mapping)
        result.ChunksCount.Should().Be(10);
        result.EmbeddingsCount.Should().Be(10);
        result.LastReindexAt.Should().Be(indexedAt);
    }

    [Fact]
    public async Task Handle_HasDocuments_WithCoverageConfig_ReturnsCoverageData()
    {
        // Arrange
        var gameId = await SeedGameAsync();
        await SeedIndexedPdfAsync(gameId, chunks: 25);

        var coverageKey = $"KB:Coverage:{gameId}";
        var coverageConfig = new SystemConfig(
            Guid.NewGuid(),
            new ConfigKey(coverageKey),
            "{\"score\":75,\"level\":\"Complete\"}",
            "json",
            Guid.NewGuid(),
            category: "KnowledgeBase");

        _configRepoMock
            .GetByKeyAsync(
                coverageKey,
                Arg.Any<string?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(coverageConfig);

        _configRepoMock
            .GetByKeyAsync(
                $"KB:SuggestedQuestions:{gameId}",
                Arg.Any<string?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns((SystemConfig?)null);

        // Act
        var result = await _sut.Handle(
            new GetUserGameKbStatusQuery(gameId, UserId), CancellationToken.None);

        // Assert
        result.IsIndexed.Should().BeTrue();
        result.DocumentCount.Should().Be(1);
        result.CoverageScore.Should().Be(75);
        result.CoverageLevel.Should().Be("Complete");
        result.SuggestedQuestions.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_HasDocuments_WithSuggestedQuestions_ReturnsQuestions()
    {
        // Arrange
        var gameId = await SeedGameAsync();
        await SeedIndexedPdfAsync(gameId, chunks: 15);

        var coverageKey = $"KB:Coverage:{gameId}";
        _configRepoMock
            .GetByKeyAsync(
                coverageKey,
                Arg.Any<string?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns((SystemConfig?)null);

        var questionsKey = $"KB:SuggestedQuestions:{gameId}";
        var questionsConfig = new SystemConfig(
            Guid.NewGuid(),
            new ConfigKey(questionsKey),
            "[\"How do you win?\",\"What happens on your turn?\"]",
            "json",
            Guid.NewGuid(),
            category: "KnowledgeBase");

        _configRepoMock
            .GetByKeyAsync(
                questionsKey,
                Arg.Any<string?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(questionsConfig);

        // Act
        var result = await _sut.Handle(
            new GetUserGameKbStatusQuery(gameId, UserId), CancellationToken.None);

        // Assert
        result.IsIndexed.Should().BeTrue();
        result.SuggestedQuestions.Should().HaveCount(2);
        result.SuggestedQuestions.Should().Contain("How do you win?");
        result.SuggestedQuestions.Should().Contain("What happens on your turn?");
    }

    /// <summary>
    /// #5288: coverage and suggested questions belong to a KB the user can ask. A game whose only index is empty has
    /// none for them, so the configuration is not read and the defaults stay.
    /// </summary>
    [Fact]
    public async Task Handle_NoSearchableIndex_DoesNotReadCoverageOrQuestions()
    {
        // Arrange
        var gameId = await SeedGameAsync();
        await SeedIndexedPdfAsync(gameId, chunks: 0);

        _configRepoMock
            .GetByKeyAsync(
                Arg.Any<string>(),
                Arg.Any<string?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(new SystemConfig(
                Guid.NewGuid(),
                new ConfigKey($"KB:Coverage:{gameId}"),
                "{\"score\":75,\"level\":\"Complete\"}",
                "json",
                Guid.NewGuid(),
                category: "KnowledgeBase"));

        // Act
        var result = await _sut.Handle(
            new GetUserGameKbStatusQuery(gameId, UserId), CancellationToken.None);

        // Assert
        result.IsIndexed.Should().BeFalse();
        result.CoverageScore.Should().Be(0);
        result.CoverageLevel.Should().Be("None");
        result.SuggestedQuestions.Should().BeEmpty();
        await _configRepoMock.DidNotReceiveWithAnyArgs()
            .GetByKeyAsync(default!, default, default, default);
    }

    [Fact]
    public async Task Handle_MalformedCoverageJson_UsesDefaults()
    {
        // Arrange
        var gameId = await SeedGameAsync();
        await SeedIndexedPdfAsync(gameId, chunks: 5);

        var coverageKey = $"KB:Coverage:{gameId}";
        var badConfig = new SystemConfig(
            Guid.NewGuid(),
            new ConfigKey(coverageKey),
            "not-valid-json",
            "json",
            Guid.NewGuid(),
            category: "KnowledgeBase");

        _configRepoMock
            .GetByKeyAsync(
                coverageKey,
                Arg.Any<string?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(badConfig);

        _configRepoMock
            .GetByKeyAsync(
                $"KB:SuggestedQuestions:{gameId}",
                Arg.Any<string?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns((SystemConfig?)null);

        // Act
        var result = await _sut.Handle(
            new GetUserGameKbStatusQuery(gameId, UserId), CancellationToken.None);

        // Assert — malformed JSON should not throw; defaults used
        result.IsIndexed.Should().BeTrue();
        result.CoverageScore.Should().Be(0);
        result.CoverageLevel.Should().Be("None");
    }

    // ---- Issue #1529: aggregate-field unit coverage ----

    [Fact]
    public async Task Handle_MultipleVectorDocs_SumsChunksAcrossAll()
    {
        // Arrange
        var gameId = await SeedGameAsync();
        await SeedIndexedPdfAsync(gameId, chunks: 30);
        await SeedIndexedPdfAsync(gameId, chunks: 45);
        await SeedIndexedPdfAsync(gameId, chunks: 25);

        _configRepoMock
            .GetByKeyAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns((SystemConfig?)null);

        // Act
        var result = await _sut.Handle(
            new GetUserGameKbStatusQuery(gameId, UserId), CancellationToken.None);

        // Assert
        result.DocumentCount.Should().Be(3);
        result.ChunksCount.Should().Be(100, "sum of 30 + 45 + 25");
        result.EmbeddingsCount.Should().Be(100, "1:1 mapping with chunks");
    }

    [Fact]
    public async Task Handle_MultipleVectorDocs_PicksMaxIndexedAtForLastReindex()
    {
        // Arrange
        var gameId = await SeedGameAsync();
        await SeedIndexedPdfAsync(gameId, chunks: 10, new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        await SeedIndexedPdfAsync(gameId, chunks: 5, new DateTime(2026, 6, 15, 8, 30, 0, DateTimeKind.Utc));

        _configRepoMock
            .GetByKeyAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns((SystemConfig?)null);

        // Act
        var result = await _sut.Handle(
            new GetUserGameKbStatusQuery(gameId, UserId), CancellationToken.None);

        // Assert
        result.LastReindexAt.Should().Be(new DateTime(2026, 6, 15, 8, 30, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task Handle_NoRaptorSummaries_ReturnsNullRaptorLastRebuild()
    {
        // Arrange
        var gameId = await SeedGameAsync();
        await SeedIndexedPdfAsync(gameId, chunks: 10);

        _configRepoMock
            .GetByKeyAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns((SystemConfig?)null);

        // No raptor_summaries seeded
        // Act
        var result = await _sut.Handle(
            new GetUserGameKbStatusQuery(gameId, UserId), CancellationToken.None);

        // Assert
        result.RaptorLastRebuildAt.Should().BeNull("RAPTOR has never been rebuilt for this game");
    }

    [Fact]
    public async Task Handle_HasRaptorSummaries_ReturnsMaxCreatedAt()
    {
        // Arrange
        var gameId = await SeedGameAsync();
        var pdfId = await SeedIndexedPdfAsync(gameId, chunks: 10);

        _configRepoMock
            .GetByKeyAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns((SystemConfig?)null);

        var olderTs = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var newerTs = new DateTime(2026, 6, 20, 14, 0, 0, DateTimeKind.Utc);

        _db.RaptorSummaries.AddRange(
            new RaptorSummaryEntity
            {
                Id = Guid.NewGuid(),
                GameId = gameId,
                PdfDocumentId = pdfId,
                TreeLevel = 0,
                ClusterIndex = 0,
                SummaryText = "older leaf",
                SourceChunkCount = 1,
                CreatedAt = olderTs,
            },
            new RaptorSummaryEntity
            {
                Id = Guid.NewGuid(),
                GameId = gameId,
                PdfDocumentId = pdfId,
                TreeLevel = 1,
                ClusterIndex = 0,
                SummaryText = "newer section",
                SourceChunkCount = 3,
                CreatedAt = newerTs,
            });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        var result = await _sut.Handle(
            new GetUserGameKbStatusQuery(gameId, UserId), TestContext.Current.CancellationToken);

        // Assert
        result.RaptorLastRebuildAt.Should().Be(newerTs);
    }

    [Fact]
    public async Task Handle_RaptorSummariesForDifferentGame_AreIgnored()
    {
        // Regression guard: RAPTOR query MUST be game-scoped, not cross-game.
        // Arrange
        var gameId = await SeedGameAsync();
        var otherGameId = Guid.NewGuid();
        await SeedIndexedPdfAsync(gameId, chunks: 10);

        _configRepoMock
            .GetByKeyAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns((SystemConfig?)null);

        _db.RaptorSummaries.Add(new RaptorSummaryEntity
        {
            Id = Guid.NewGuid(),
            GameId = otherGameId, // different game
            PdfDocumentId = Guid.NewGuid(),
            TreeLevel = 0,
            ClusterIndex = 0,
            SummaryText = "other game's leaf",
            SourceChunkCount = 1,
            CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        var result = await _sut.Handle(
            new GetUserGameKbStatusQuery(gameId, UserId), TestContext.Current.CancellationToken);

        // Assert
        result.RaptorLastRebuildAt.Should().BeNull("RAPTOR summaries belong to a different game");
    }

    [Fact]
    public async Task Handle_CostFields_AreAlwaysZeroAndEmpty_NullDefaultPolicy()
    {
        // Issue #1529: per-game cost attribution does not exist yet.
        // LifetimeCostUsd → constant 0.00m, CostHistoryLast7Days → empty [].
        // Arrange
        var gameId = await SeedGameAsync();
        await SeedIndexedPdfAsync(gameId, chunks: 99);

        _configRepoMock
            .GetByKeyAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns((SystemConfig?)null);

        // Act
        var result = await _sut.Handle(
            new GetUserGameKbStatusQuery(gameId, UserId), CancellationToken.None);

        // Assert
        result.LifetimeCostUsd.Should().Be(0.00m);
        result.CostHistoryLast7Days.Should().BeEmpty(
            "no per-game cost attribution exists yet — [] communicates 'no data ever', distinct from a 7-element zero array which would mean 'KB used but free in last week'");
    }

    /// <summary>A catalog game: the KB of a game that is not in the catalog is empty (#5288).</summary>
    private async Task<Guid> SeedGameAsync()
    {
        var gameId = Guid.NewGuid();
        _db.SharedGames.Add(new SharedGameEntity { Id = gameId, Title = "Test Game" });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return gameId;
    }

    /// <summary>
    /// A public PDF of the catalog game and its completed index (<see cref="KbIndex"/>): with
    /// <paramref name="chunks"/> above zero, part of the KB of every user. Returns the PDF's id.
    /// </summary>
    private async Task<Guid> SeedIndexedPdfAsync(Guid gameId, int chunks, DateTime? indexedAt = null)
    {
        var pdfId = Guid.NewGuid();
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = gameId,
            UploadedByUserId = Guid.NewGuid(),
            IsPublic = true,
            FileName = $"rules-{pdfId:N}.pdf",
            FilePath = $"/test/rules-{pdfId:N}.pdf",
            FileSizeBytes = 1024,
            UploadedAt = DateTime.UtcNow,
            ProcessingState = "Ready",
        });
        _db.VectorDocuments.Add(new VectorDocumentEntity
        {
            Id = Guid.NewGuid(),
            GameId = gameId,
            SharedGameId = gameId,
            PdfDocumentId = pdfId,
            ChunkCount = chunks,
            TotalCharacters = chunks * 100,
            IndexingStatus = KbIndex.CompletedStatus,
            IndexedAt = indexedAt ?? DateTime.UtcNow,
            EmbeddingModel = "test-model",
            EmbeddingDimensions = 1024,
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return pdfId;
    }
}
