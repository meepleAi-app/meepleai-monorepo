using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.GameToolkit.Application.Commands;
using Api.BoundedContexts.GameToolkit.Application.DTOs;
using Api.BoundedContexts.GameToolkit.Domain.Enums;
using Api.Infrastructure.Entities;
using Api.Services;
using Api.SharedKernel.Application;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.GameToolkit.Application.Handlers;

/// <summary>
/// Unit tests for GenerateToolkitFromKbHandler.
/// Issue #1320 (P2c): Migrated from IGameRepository to IGameCoreDataProvider.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameToolkit")]
public class GenerateToolkitFromKbHandlerTests
{
    private readonly Mock<IHybridSearchService> _hybridSearchMock;
    private readonly Mock<ILlmService> _llmMock;
    private readonly Mock<Api.BoundedContexts.KnowledgeBase.Application.Services.IRagAccessService> _ragAccessMock;
    private readonly Mock<IGameCoreDataProvider> _gameCoreDataMock;
    private readonly Mock<ILogger<GenerateToolkitFromKbHandler>> _loggerMock;
    private readonly GenerateToolkitFromKbHandler _handler;

    private static readonly Guid GameId = Guid.Parse("11111111-0000-0000-0000-000000000001");
    private static readonly Guid UserId = Guid.Parse("22222222-0000-0000-0000-000000000001");
    private static readonly Guid KbCardId = Guid.Parse("33333333-0000-0000-0000-000000000001");

    public GenerateToolkitFromKbHandlerTests()
    {
        _hybridSearchMock = new Mock<IHybridSearchService>();
        _llmMock = new Mock<ILlmService>();
        _ragAccessMock = new Mock<Api.BoundedContexts.KnowledgeBase.Application.Services.IRagAccessService>();
        _gameCoreDataMock = new Mock<IGameCoreDataProvider>();
        _loggerMock = new Mock<ILogger<GenerateToolkitFromKbHandler>>();

        _handler = new GenerateToolkitFromKbHandler(
            _hybridSearchMock.Object,
            _llmMock.Object,
            _ragAccessMock.Object,
            _gameCoreDataMock.Object,
            _loggerMock.Object);
    }

    [Fact]
    public async Task Handle_WithNullCommand_ThrowsArgumentNullException()
    {
        var act = () => _handler.Handle(null!, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task Handle_GameNotFound_ThrowsNotFoundException()
    {
        _gameCoreDataMock
            .Setup(r => r.GetCoreDataAsync(GameRef.Shared(GameId), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameCoreData?)null);

        var command = new GenerateToolkitFromKbCommand(GameId, UserId);
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<Api.Middleware.Exceptions.NotFoundException>();
    }

    [Fact]
    public async Task Handle_NoAccessibleKbCards_ThrowsConflictException()
    {
        SetupGameCoreData("Catan");
        _ragAccessMock
            .Setup(r => r.GetAccessibleKbCardsAsync(UserId, GameId, UserRole.Admin, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Guid>());

        var command = new GenerateToolkitFromKbCommand(GameId, UserId);
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);

        // Issue #3210: empty KB is a state conflict (409), not a 500.
        await act.Should().ThrowAsync<Api.Middleware.Exceptions.ConflictException>()
            .WithMessage("*knowledge base*");
    }

    [Fact]
    public async Task Handle_HappyPath_ReturnsSuggestionWithConfidenceFields()
    {
        SetupGameCoreData("Catan");
        SetupRagAccess([KbCardId]);
        SetupHybridSearch(new HybridSearchResult
        {
            ChunkId = "chunk-1",
            Content = "Players roll two D6 dice on their turn.",
            PdfDocumentId = KbCardId.ToString(),
            GameId = GameId,
            ChunkIndex = 0,
            HybridScore = 0.85f,
            Mode = SearchMode.Hybrid
        });

        var expectedSuggestion = new AiToolkitSuggestionDto(
            ToolkitName: "Catan Toolkit",
            DiceTools: [new("Dadi", DiceType.D6, 2, null, false, null)],
            CounterTools: [],
            TimerTools: [],
            ScoringTemplate: new(["VP"], "points", ScoreType.Points),
            TurnTemplate: new(TurnOrderType.RoundRobin, []),
            Overrides: new(false, false, false),
            Reasoning: "Players use 2xD6 as stated in the rules."
        );

        _llmMock
            .Setup(l => l.GenerateJsonAsync<AiToolkitSuggestionDto>(
                It.IsAny<string>(), It.IsAny<string>(),
                RequestSource.RagPipeline, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedSuggestion);

        var command = new GenerateToolkitFromKbCommand(GameId, UserId);
        var result = await _handler.Handle(command, TestContext.Current.CancellationToken);

        result.Should().NotBeNull();
        result.ToolkitName.Should().Be("Catan Toolkit");
        result.DiceTools.Should().ContainSingle();
        result.ConfidenceScore.Should().BeGreaterThan(0f);
        result.ChunksAnalyzed.Should().BeGreaterThan(0);
        result.KbCoveragePercent.Should().BeGreaterThanOrEqualTo(0f);
        // 1 chunk < 5 threshold → confidence scaled down → RequiresHumanReview = true
        result.RequiresHumanReview.Should().BeTrue();
    }

    /// <summary>
    /// Issue #4243. The KB card ids are <c>vector_documents</c> ids: they say whether there is
    /// anything to read. The search's document filter is a list of PDF ids, another table. Passed
    /// there (fifth argument, by position) they emptied the keyword arm, and after the filter got a
    /// single identity they would have emptied both. The search is already scoped to the game.
    /// </summary>
    [Fact]
    public async Task Handle_DoesNotPassTheKbCardIdsAsADocumentFilter()
    {
        SetupGameCoreData("Catan");
        SetupRagAccess([KbCardId]);
        SetupHybridSearch(new HybridSearchResult
        {
            ChunkId = "chunk-1",
            Content = "Players roll two D6 dice on their turn.",
            PdfDocumentId = Guid.NewGuid().ToString(),
            GameId = GameId,
            ChunkIndex = 0,
            HybridScore = 0.85f,
            Mode = SearchMode.Hybrid
        });
        _llmMock
            .Setup(l => l.GenerateJsonAsync<AiToolkitSuggestionDto>(
                It.IsAny<string>(), It.IsAny<string>(),
                RequestSource.RagPipeline, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiToolkitSuggestionDto(
                ToolkitName: "Catan Toolkit",
                DiceTools: [new("Dadi", DiceType.D6, 2, null, false, null)],
                CounterTools: [],
                TimerTools: [],
                ScoringTemplate: new(["VP"], "points", ScoreType.Points),
                TurnTemplate: new(TurnOrderType.RoundRobin, []),
                Overrides: new(false, false, false),
                Reasoning: "Players use 2xD6 as stated in the rules."));

        await _handler.Handle(new GenerateToolkitFromKbCommand(GameId, UserId), TestContext.Current.CancellationToken);

        // the search ran …
        _hybridSearchMock.Verify(
            s => s.SearchAsync(
                It.IsAny<string>(), GameId, It.IsAny<PdfViewer>(), SearchMode.Hybrid, It.IsAny<int>(),
                It.IsAny<List<Guid>?>(), It.IsAny<float>(), It.IsAny<float>(), It.IsAny<double>(),
                It.IsAny<GameBookRole>(), It.IsAny<QueryEmbedding?>(), It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
        // … and never with a document filter
        _hybridSearchMock.Verify(
            s => s.SearchAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<PdfViewer>(), It.IsAny<SearchMode>(), It.IsAny<int>(),
                It.Is<List<Guid>?>(ids => ids != null), It.IsAny<float>(), It.IsAny<float>(), It.IsAny<double>(),
                It.IsAny<GameBookRole>(), It.IsAny<QueryEmbedding?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_LlmReturnsNull_RetriesAndThrowsIfBothFail()
    {
        SetupGameCoreData("Catan");
        SetupRagAccess([KbCardId]);
        SetupHybridSearch(new HybridSearchResult
        {
            ChunkId = "chunk-1",
            Content = "rule text",
            PdfDocumentId = KbCardId.ToString(),
            GameId = GameId,
            ChunkIndex = 0,
            HybridScore = 0.8f,
            Mode = SearchMode.Hybrid
        });

        _llmMock
            .Setup(l => l.GenerateJsonAsync<AiToolkitSuggestionDto>(
                It.IsAny<string>(), It.IsAny<string>(),
                RequestSource.RagPipeline, It.IsAny<CancellationToken>()))
            .ReturnsAsync((AiToolkitSuggestionDto?)null);

        var command = new GenerateToolkitFromKbCommand(GameId, UserId);
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*LLM*");

        // Verify retry happened (LLM called twice — primary + retry)
        _llmMock.Verify(
            l => l.GenerateJsonAsync<AiToolkitSuggestionDto>(
                It.IsAny<string>(), It.IsAny<string>(),
                RequestSource.RagPipeline, It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [Fact]
    public async Task Handle_HighConfidence_SetsRequiresHumanReviewFalse()
    {
        SetupGameCoreData("Catan");
        SetupRagAccess([KbCardId]);

        // 8 unique chunks with high scores → confidence >= 0.6
        var chunks = Enumerable.Range(1, 8).Select(i => new HybridSearchResult
        {
            ChunkId = $"chunk-{i}",
            Content = $"rule text {i}",
            PdfDocumentId = KbCardId.ToString(),
            GameId = GameId,
            ChunkIndex = i - 1,
            HybridScore = 0.82f,
            Mode = SearchMode.Hybrid
        }).ToList();

        _hybridSearchMock
            .Setup(s => s.SearchAsync(
                It.IsAny<string>(), GameId, It.IsAny<PdfViewer>(), SearchMode.Hybrid, It.IsAny<int>(),
                It.IsAny<List<Guid>?>(), It.IsAny<float>(), It.IsAny<float>(),
                It.IsAny<double>(),
                It.IsAny<GameBookRole>(),
                It.IsAny<QueryEmbedding?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(chunks);

        _llmMock
            .Setup(l => l.GenerateJsonAsync<AiToolkitSuggestionDto>(
                It.IsAny<string>(), It.IsAny<string>(),
                RequestSource.RagPipeline, It.IsAny<CancellationToken>()))
            // Updated 2026-05-31 (B19-3c #1747): Overrides must be provided
            // (validator enforces it). High-confidence path requires schema-valid output.
            .ReturnsAsync(new AiToolkitSuggestionDto(
                "Catan", [], [], [], null, null,
                new AiOverrideSuggestion(false, false, false),
                "High coverage."));

        var result = await _handler.Handle(
            new GenerateToolkitFromKbCommand(GameId, UserId),
            TestContext.Current.CancellationToken);

        result.RequiresHumanReview.Should().BeFalse();
        result.ConfidenceScore.Should().BeGreaterThanOrEqualTo(0.6f);
    }

    // ---- Helpers ----

    private void SetupGameCoreData(string title)
    {
        var coreData = GameCoreData.Create(title, 1995, 3, 4, 90, 10);
        _gameCoreDataMock
            .Setup(r => r.GetCoreDataAsync(GameRef.Shared(GameId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(coreData);
    }

    private void SetupRagAccess(List<Guid> cardIds)
    {
        _ragAccessMock
            .Setup(r => r.GetAccessibleKbCardsAsync(UserId, GameId, UserRole.Admin, It.IsAny<CancellationToken>()))
            .ReturnsAsync(cardIds);
    }

    private void SetupHybridSearch(HybridSearchResult chunk)
    {
        _hybridSearchMock
            .Setup(s => s.SearchAsync(
                It.IsAny<string>(), GameId, It.IsAny<PdfViewer>(), SearchMode.Hybrid, It.IsAny<int>(),
                It.IsAny<List<Guid>?>(), It.IsAny<float>(), It.IsAny<float>(),
                It.IsAny<double>(),
                It.IsAny<GameBookRole>(),
                It.IsAny<QueryEmbedding?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<HybridSearchResult> { chunk });
    }
}
