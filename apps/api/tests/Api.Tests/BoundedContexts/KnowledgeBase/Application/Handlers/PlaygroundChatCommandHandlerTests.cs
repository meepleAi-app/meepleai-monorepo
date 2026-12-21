using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Domain.Models;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Reranking;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using AgentDefinitionEntity = Api.BoundedContexts.KnowledgeBase.Domain.Entities.AgentDefinition;
using Api.Models;
using Api.Services;
using Api.Services.LlmClients;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using FluentAssertions;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Handlers;

/// <summary>
/// Unit tests for PlaygroundChatCommandHandler
/// Issue #4392: Backend Integration - SSE Endpoint with real AgentDefinition
/// </summary>
[Trait("Category", TestCategories.Unit)]
public sealed class PlaygroundChatCommandHandlerTests
{
    private readonly Mock<IAgentDefinitionRepository> _mockAgentDefinitionRepository;
    private readonly Mock<ILlmService> _mockLlmService;
    private readonly Mock<IHybridSearchService> _mockHybridSearchService;
    private readonly Mock<ILlmCostCalculator> _mockCostCalculator;
    private readonly Mock<IRagExecutionRepository> _mockRagExecutionRepository;
    private readonly Mock<ICrossEncoderReranker> _mockReranker;
    private readonly Mock<ILogger<PlaygroundChatCommandHandler>> _mockLogger;
    private readonly PlaygroundChatCommandHandler _handler;

    public PlaygroundChatCommandHandlerTests()
    {
        _mockAgentDefinitionRepository = new Mock<IAgentDefinitionRepository>();
        // #4166: il Playground chiama il gateway, non più i client tramite LlmProviderFactory.
        _mockLlmService = new Mock<ILlmService>();

        _mockHybridSearchService = new Mock<IHybridSearchService>();
        _mockCostCalculator = new Mock<ILlmCostCalculator>();
        _mockRagExecutionRepository = new Mock<IRagExecutionRepository>();
        _mockReranker = new Mock<ICrossEncoderReranker>();
        SetupPassthroughReranker(_mockReranker);
        _mockLogger = new Mock<ILogger<PlaygroundChatCommandHandler>>();

        // Set up cost calculator to return valid result (avoids NRE in cost logging)
        _mockCostCalculator
            .Setup(c => c.CalculateCost(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns(LlmCostCalculation.Empty);

        _handler = new PlaygroundChatCommandHandler(
            _mockAgentDefinitionRepository.Object,
            _mockLlmService.Object,
            _mockHybridSearchService.Object,
            _mockCostCalculator.Object,
            _mockRagExecutionRepository.Object,
            _mockReranker.Object,
            _mockLogger.Object
        );
    }

    /// <summary>
    /// Default reranker mock: preserves input order and returns the top-K (Issue #2708 wiring).
    /// </summary>
    private static void SetupPassthroughReranker(Mock<ICrossEncoderReranker> mock)
    {
        mock
            .Setup(r => r.RerankAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<RerankChunk>>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, IReadOnlyList<RerankChunk> chunks, int? topK, CancellationToken _) =>
                new RerankResult(
                    chunks.Take(topK ?? chunks.Count)
                        .Select((c, i) => new RerankedChunk(c.Id, c.Content, c.OriginalScore, 0.9 - (i * 0.1)))
                        .ToList(),
                    "test-model", 1.0));
    }

    [Fact]
    public async Task Should_Stream_Tokens_When_AgentDefinition_Exists()
    {
        // Arrange
        var agentDefId = Guid.NewGuid();
        var agentDef = CreateActiveAgentDefinition(agentDefId, "Game Tutor");
        var command = new PlaygroundChatCommand(agentDefId, "What is Catan?");

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(agentDefId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(agentDef);

        var chunks = new[]
        {
            new StreamChunk("Catan "),
            new StreamChunk("is "),
            new StreamChunk("a popular board game where players collect resources and build settlements.")
        };

        SetupLlmClientStream(chunks);

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var @event in _handler.Handle(command, CancellationToken.None))
        {
            events.Add(@event);
        }

        // Assert
        events.Should().NotBeEmpty();
        events.Should().Contain(e => e.Type == StreamingEventType.StateUpdate);
        events.Should().Contain(e => e.Type == StreamingEventType.Token);
        events.Should().Contain(e => e.Type == StreamingEventType.Complete);

        var tokenEvents = events.Where(e => e.Type == StreamingEventType.Token).ToList();
        tokenEvents.Count.Should().Be(3);
    }

    [Fact]
    public async Task Should_Return_Error_When_AgentDefinition_Not_Found()
    {
        // Arrange
        var agentDefId = Guid.NewGuid();
        var command = new PlaygroundChatCommand(agentDefId, "Test question");

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(agentDefId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((AgentDefinitionEntity?)null);

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var @event in _handler.Handle(command, CancellationToken.None))
        {
            events.Add(@event);
        }

        // Assert - StateUpdate("Loading...") + Error
        events.Count.Should().Be(2);
        events[0].Type.Should().Be(StreamingEventType.StateUpdate);

        var errorEvent = events[1];
        errorEvent.Type.Should().Be(StreamingEventType.Error);

        var error = errorEvent.Data.Should().BeOfType<StreamingError>().Which;
        error.errorMessage.Should().ContainEquivalentOf(agentDefId.ToString());
        error.errorCode.Should().Be("AGENT_NOT_FOUND");
    }

    [Fact]
    public async Task Should_Return_Error_When_AgentDefinition_Is_Inactive()
    {
        // Arrange
        var agentDefId = Guid.NewGuid();
        var agentDef = CreateInactiveAgentDefinition(agentDefId, "Disabled Agent");
        var command = new PlaygroundChatCommand(agentDefId, "Test question");

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(agentDefId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(agentDef);

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var @event in _handler.Handle(command, CancellationToken.None))
        {
            events.Add(@event);
        }

        // Assert - StateUpdate("Loading...") + Error
        events.Count.Should().Be(2);
        events[0].Type.Should().Be(StreamingEventType.StateUpdate);
        var error = events[1].Data.Should().BeOfType<StreamingError>().Which;
        error.errorCode.Should().Be("AGENT_INACTIVE");
    }

    [Fact]
    public async Task Should_Include_StateUpdate_With_Agent_Name()
    {
        // Arrange
        var agentDefId = Guid.NewGuid();
        var agentDef = CreateActiveAgentDefinition(agentDefId, "Chess Master AI");
        var command = new PlaygroundChatCommand(agentDefId, "Teach me chess");

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(agentDefId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(agentDef);

        SetupLlmClientStream(new[] { new StreamChunk("Chess is a strategy game.") });

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var @event in _handler.Handle(command, CancellationToken.None))
        {
            events.Add(@event);
        }

        // Assert
        var stateEvents = events.Where(e => e.Type == StreamingEventType.StateUpdate).ToList();
        (stateEvents.Count >= 1).Should().BeTrue();

        // StateUpdate should mention the agent name or model
        var agentLoadedEvent = stateEvents.Last();
        var stateUpdate = agentLoadedEvent.Data.Should().BeOfType<StreamingStateUpdate>().Which;
        (stateUpdate.message.Contains("Chess Master AI", StringComparison.OrdinalIgnoreCase)
            || stateUpdate.message.Contains("gpt-4", StringComparison.OrdinalIgnoreCase)).Should().BeTrue($"Expected state update to mention agent name or model, got: {stateUpdate.message}");
    }

    [Fact]
    public async Task Should_Include_PlaygroundComplete_With_Metadata()
    {
        // Arrange
        var agentDefId = Guid.NewGuid();
        var agentDef = CreateActiveAgentDefinition(agentDefId, "Test Agent");
        var command = new PlaygroundChatCommand(agentDefId, "Test question");

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(agentDefId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(agentDef);

        // #4166: il nome del provider arriva dal chunk finale del gateway (il costo della chiamata)
        SetupLlmClientStream(new[]
        {
            new StreamChunk("Response text here"),
            new StreamChunk(null, new LlmUsage(10, 5, 15), new LlmCost { InputCost = 0m, OutputCost = 0m, ModelId = "gpt-4", Provider = "TestProvider" }, true),
        });

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var @event in _handler.Handle(command, CancellationToken.None))
        {
            events.Add(@event);
        }

        // Assert
        var completeEvent = events.Last();
        completeEvent.Type.Should().Be(StreamingEventType.Complete);

        var complete = completeEvent.Data.Should().BeOfType<PlaygroundStreamingComplete>().Which;
        complete.agentConfig.Should().NotBeNull();
        complete.agentConfig.AgentName.Should().Be("Test Agent");
        complete.agentConfig.Model.Should().Be("gpt-4");
        complete.agentConfig.Provider.Should().Be("TestProvider");
        complete.latencyBreakdown.Should().NotBeNull();
        (complete.latencyBreakdown.totalMs >= 0).Should().BeTrue();
    }

    [Fact]
    public async Task Should_Include_FollowUpQuestions_For_Long_Responses()
    {
        // Arrange
        var agentDefId = Guid.NewGuid();
        var agentDef = CreateActiveAgentDefinition(agentDefId, "Verbose Agent");
        var command = new PlaygroundChatCommand(agentDefId, "Explain board games");

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(agentDefId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(agentDef);

        // Generate a response longer than 50 chars to trigger follow-up questions
        var longResponse = new string('A', 60);
        SetupLlmClientStream(new[] { new StreamChunk(longResponse) });

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var @event in _handler.Handle(command, CancellationToken.None))
        {
            events.Add(@event);
        }

        // Assert
        events.Should().Contain(e => e.Type == StreamingEventType.FollowUpQuestions);
        var fuqEvent = events.First(e => e.Type == StreamingEventType.FollowUpQuestions);
        var fuq = fuqEvent.Data.Should().BeOfType<StreamingFollowUpQuestions>().Which;
        fuq.questions.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Should_Skip_Empty_Token_Chunks()
    {
        // Arrange
        var agentDefId = Guid.NewGuid();
        var agentDef = CreateActiveAgentDefinition(agentDefId, "TestAgent");
        var command = new PlaygroundChatCommand(agentDefId, "Test");

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(agentDefId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(agentDef);

        var chunks = new[]
        {
            new StreamChunk("Valid"),
            new StreamChunk(""),
            new StreamChunk(null),
            new StreamChunk("Token")
        };

        SetupLlmClientStream(chunks);

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var @event in _handler.Handle(command, CancellationToken.None))
        {
            events.Add(@event);
        }

        // Assert
        var tokenEvents = events.Where(e => e.Type == StreamingEventType.Token).ToList();
        tokenEvents.Count.Should().Be(2);
    }

    [Fact]
    public async Task Should_Throw_When_Command_Is_Null()
    {
        // Act & Assert
        Func<Task> act = async () =>
        {
            await foreach (var _ in _handler.Handle(null!, CancellationToken.None))
            {
                // Should not reach here
            }
        };
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task Should_Use_System_Prompt_From_AgentDefinition()
    {
        // Arrange
        var agentDefId = Guid.NewGuid();
        var agentDef = CreateActiveAgentDefinition(agentDefId, "Custom Agent",
            systemPrompt: "You are a chess expert. Only discuss chess.");
        var command = new PlaygroundChatCommand(agentDefId, "Tell me about chess");

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(agentDefId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(agentDef);

        SetupLlmClientStream(new[] { new StreamChunk("Chess is a two-player strategy game") });

        // Act
        await foreach (var _ in _handler.Handle(command, CancellationToken.None))
        {
            // Consume events
        }

        // Assert - verify the system prompt from AgentDefinition was passed to LLM client
        _mockLlmService.Verify(c => c.GenerateCompletionStreamWithModelAsync(
            "gpt-4",
            "You are a chess expert. Only discuss chess.",
            "Tell me about chess",
            RequestSource.AdminOperation,
            It.Is<double?>(d => d.HasValue && Math.Abs(d.Value - 0.7) < 0.01),
            2048,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_Use_Fallback_System_Prompt_When_No_Template()
    {
        // Arrange
        var agentDefId = Guid.NewGuid();
        var agentDef = CreateActiveAgentDefinition(agentDefId, "Bare Agent", systemPrompt: null);
        var command = new PlaygroundChatCommand(agentDefId, "Hello");

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(agentDefId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(agentDef);

        SetupLlmClientStream(new[] { new StreamChunk("Hi!") });

        // Act
        await foreach (var _ in _handler.Handle(command, CancellationToken.None))
        {
            // Consume events
        }

        // Assert - fallback prompt should contain the agent name
        _mockLlmService.Verify(c => c.GenerateCompletionStreamWithModelAsync(
            "gpt-4",
            It.Is<string>(p => p.Contains("Bare Agent", StringComparison.OrdinalIgnoreCase)),
            "Hello",
            RequestSource.AdminOperation,
            It.Is<double?>(d => d.HasValue && Math.Abs(d.Value - 0.7) < 0.01),
            2048,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_Track_Token_Usage_From_Final_Chunk()
    {
        // Arrange
        var agentDefId = Guid.NewGuid();
        var agentDef = CreateActiveAgentDefinition(agentDefId, "Token Tracker");
        var command = new PlaygroundChatCommand(agentDefId, "Count tokens");

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(agentDefId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(agentDef);

        var chunks = new[]
        {
            new StreamChunk("Word1 "),
            new StreamChunk("Word2 "),
            new StreamChunk(null, new LlmUsage(100, 50, 150), null, true)
        };

        SetupLlmClientStream(chunks);

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var @event in _handler.Handle(command, CancellationToken.None))
        {
            events.Add(@event);
        }

        // Assert
        var completeEvent = events.Last();
        var complete = completeEvent.Data.Should().BeOfType<PlaygroundStreamingComplete>().Which;
        complete.promptTokens.Should().Be(100);
        complete.completionTokens.Should().Be(50);
        complete.totalTokens.Should().Be(150);
    }

    [Fact]
    public async Task Should_Not_Persist_To_ChatThread()
    {
        // Playground is ephemeral - no persistence
        // Arrange
        var agentDefId = Guid.NewGuid();
        var agentDef = CreateActiveAgentDefinition(agentDefId, "Ephemeral Agent");
        var command = new PlaygroundChatCommand(agentDefId, "Test");

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(agentDefId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(agentDef);

        SetupLlmClientStream(new[] { new StreamChunk("Response") });

        // Act
        await foreach (var _ in _handler.Handle(command, CancellationToken.None))
        {
        }

        // Assert - handler has no ChatThreadRepository dependency, so nothing persisted
        // Validated by verifying the LLM client was called once
        _mockLlmService.Verify(
            c => c.GenerateCompletionStreamWithModelAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<RequestSource>(),
                It.IsAny<double?>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Should_Emit_Citations_When_GameId_Provided()
    {
        // Arrange
        var agentDefId = Guid.NewGuid();
        var gameId = Guid.NewGuid();
        var agentDef = CreateActiveAgentDefinition(agentDefId, "RAG Agent");
        var command = new PlaygroundChatCommand(agentDefId, "How do I set up the game?", gameId);

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(agentDefId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(agentDef);

        // limit is now the wider rerank candidate pool (20), not the final top-K (Issue #2708).
        _mockHybridSearchService
            .Setup(s => s.SearchAsync(
                It.IsAny<string>(), gameId, It.IsAny<PdfViewer>(), SearchMode.Hybrid, 20,
                null, 0.7f, 0.3f, It.IsAny<double>(), It.IsAny<GameBookRole>(), It.IsAny<QueryEmbedding?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<HybridSearchResult>
            {
                new()
                {
                    ChunkId = "chunk-1",
                    Content = "Place the board in the center of the table.",
                    PdfDocumentId = Guid.NewGuid().ToString(),
                    GameId = gameId,
                    ChunkIndex = 0,
                    PageNumber = 3,
                    HybridScore = 0.85f,
                    Mode = SearchMode.Hybrid
                }
            });

        SetupLlmClientStream(new[] { new StreamChunk("Set up by placing the board in the center.") });

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var @event in _handler.Handle(command, CancellationToken.None))
        {
            events.Add(@event);
        }

        // Assert
        events.Should().Contain(e => e.Type == StreamingEventType.Citations);
        var citationsEvent = events.First(e => e.Type == StreamingEventType.Citations);
        var citations = citationsEvent.Data.Should().BeOfType<StreamingCitations>().Which;
        citations.citations.Should().ContainSingle();
        citations.citations[0].text.Should().ContainEquivalentOf("Place the board");

        // Verify confidence is set from RAG results
        var completeEvent = events.Last();
        var complete = completeEvent.Data.Should().BeOfType<PlaygroundStreamingComplete>().Which;
        complete.confidence.Should().NotBeNull();
        (complete.confidence > 0).Should().BeTrue();
    }

    [Fact]
    public async Task Should_Rerank_CandidatePool_To_FinalTopK_PreservingChunkIndex()
    {
        // Arrange — a 20-chunk candidate pool that the cross-encoder narrows to the final top-5.
        var agentDefId = Guid.NewGuid();
        var gameId = Guid.NewGuid();
        var agentDef = CreateActiveAgentDefinition(agentDefId, "RAG Agent");
        var command = new PlaygroundChatCommand(agentDefId, "How do I set up the game?", gameId);

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(agentDefId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(agentDef);

        var pool = Enumerable.Range(0, 20)
            .Select(i => new HybridSearchResult
            {
                ChunkId = $"chunk-{i}",
                Content = $"passage {i}",
                PdfDocumentId = Guid.NewGuid().ToString(),
                GameId = gameId,
                ChunkIndex = i,
                PageNumber = 1,
                HybridScore = 0.90f - (i * 0.01f),
                Mode = SearchMode.Hybrid
            })
            .ToList();

        _mockHybridSearchService
            .Setup(s => s.SearchAsync(
                It.IsAny<string>(), gameId, It.IsAny<PdfViewer>(), SearchMode.Hybrid, 20,
                null, 0.7f, 0.3f, It.IsAny<double>(), It.IsAny<GameBookRole>(), It.IsAny<QueryEmbedding?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(pool);

        // Reranker REVERSES the pool and returns the top-5 — proves the final order follows the
        // cross-encoder, not the raw RRF order, and that the pool was actually narrowed.
        _mockReranker
            .Setup(r => r.RerankAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<RerankChunk>>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, IReadOnlyList<RerankChunk> chunks, int? topK, CancellationToken _) =>
                new RerankResult(
                    chunks.Reverse().Take(topK ?? chunks.Count)
                        .Select((c, i) => new RerankedChunk(c.Id, c.Content, c.OriginalScore, 1.0 - (i * 0.1)))
                        .ToList(),
                    "test-model", 1.0));

        SetupLlmClientStream(new[] { new StreamChunk("ok") });

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var @event in _handler.Handle(command, CancellationToken.None))
        {
            events.Add(@event);
        }

        // Assert — 20-chunk pool reranked and narrowed to the final top-5, in reranker order.
        var citations = events.First(e => e.Type == StreamingEventType.Citations)
            .Data.Should().BeOfType<StreamingCitations>().Which.citations;
        citations.Should().HaveCount(5);
        citations.Select(c => c.text).Should().Equal("passage 19", "passage 18", "passage 17", "passage 16", "passage 15");
        // Snippet.line == HybridSearchResult.ChunkIndex — survives the rerank (a SearchResultDto
        // conversion would have dropped it).
        citations.Select(c => c.line).Should().Equal(19, 18, 17, 16, 15);

        // The reranker was invoked once with the final top-K (5), not the pool size.
        _mockReranker.Verify(
            r => r.RerankAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<RerankChunk>>(), It.Is<int?>(k => k == 5), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Should_Not_Search_When_No_GameId()
    {
        // Arrange
        var agentDefId = Guid.NewGuid();
        var agentDef = CreateActiveAgentDefinition(agentDefId, "Pure LLM Agent");
        var command = new PlaygroundChatCommand(agentDefId, "What is chess?");

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(agentDefId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(agentDef);

        SetupLlmClientStream(new[] { new StreamChunk("Chess is a strategy game.") });

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var @event in _handler.Handle(command, CancellationToken.None))
        {
            events.Add(@event);
        }

        // Assert - no citations, no search called
        events.Should().NotContain(e => e.Type == StreamingEventType.Citations);
        _mockHybridSearchService.Verify(
            s => s.SearchAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<PdfViewer>(), It.IsAny<SearchMode>(),
                It.IsAny<int>(), It.IsAny<List<Guid>?>(), It.IsAny<float>(),
                It.IsAny<float>(), It.IsAny<double>(), It.IsAny<GameBookRole>(), It.IsAny<QueryEmbedding?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    #region #5423 — the system message of the request

    // The playground sent a system message and the route had no field for it: it was dropped without an error, and
    // the agent's own prompt reached the model. These read the prompt the gateway receives.

    private const string RefereePrompt = "You are a strict rules referee. Answer in one sentence.";

    [Fact]
    public async Task ASystemMessage_ReplacesTheAgentsTemplate()
    {
        var prompts = ArrangeAgent(systemPrompt: "You are a chess expert. Only discuss chess.", out var agentDefId);

        await RunAsync(new PlaygroundChatCommand(agentDefId, "Tell me about chess", SystemMessage: RefereePrompt));

        prompts.Should().Equal(RefereePrompt);
    }

    [Fact]
    public async Task ASystemMessage_ReplacesTheFallback_OfAnAgentWithoutTemplate()
    {
        var prompts = ArrangeAgent(systemPrompt: null, out var agentDefId);

        await RunAsync(new PlaygroundChatCommand(agentDefId, "Hello", SystemMessage: RefereePrompt));

        prompts.Should().Equal(RefereePrompt);
    }

    [Fact]
    public async Task ASystemMessage_KeepsTheAgentsLanguageInstructionInFront()
    {
        var prompts = ArrangeAgent(systemPrompt: "You are a chess expert.", out var agentDefId, chatLanguage: "it");
        var instruction = PlaygroundChatCommandHandler.GetChatLanguageInstruction("it");
        instruction.Should().Contain("Italian", "the instruction is the agent's language, which the override keeps");

        await RunAsync(new PlaygroundChatCommand(agentDefId, "Tell me about chess", SystemMessage: RefereePrompt));

        prompts.Should().Equal(instruction + "\n\n" + RefereePrompt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ABlankSystemMessage_LeavesTheAgentsTemplate(string? systemMessage)
    {
        var prompts = ArrangeAgent(systemPrompt: "You are a chess expert.", out var agentDefId);

        await RunAsync(new PlaygroundChatCommand(agentDefId, "Tell me about chess", SystemMessage: systemMessage));

        prompts.Should().Equal("You are a chess expert.");
    }

    [Fact]
    public async Task InConsensus_EveryModelReceivesTheSystemMessage()
    {
        var prompts = ArrangeAgent(systemPrompt: "You are a chess expert.", out var agentDefId);

        await RunAsync(new PlaygroundChatCommand(
            agentDefId, "Tell me about chess", Strategy: "MultiModelConsensus", SystemMessage: RefereePrompt));

        prompts.Should().HaveCountGreaterThan(1, "consensus asks each of its models")
            .And.OnlyContain(p => p == RefereePrompt);
    }

    [Theory]
    [InlineData("You are a chess expert.", null, "agent")]
    [InlineData(null, null, "fallback")]
    [InlineData("You are a chess expert.", RefereePrompt, "override")]
    [InlineData(null, RefereePrompt, "override")]
    public async Task TheCompleteEvent_SaysWhereTheSystemPromptCameFrom(
        string? template, string? systemMessage, string source)
    {
        ArrangeAgent(systemPrompt: template, out var agentDefId);

        var events = await RunAsync(new PlaygroundChatCommand(agentDefId, "Hello", SystemMessage: systemMessage));

        var complete = events.Single(e => e.Type == StreamingEventType.Complete)
            .Data.Should().BeOfType<PlaygroundStreamingComplete>().Which;
        complete.promptTemplateInfo!.source.Should().Be(source);
        complete.dataFlowSteps!.Single(s => s.stepName == "System Prompt").details["source"].Should().Be(source);
    }

    #region #5460 — the model of the request, and no provider

    // The request carried a provider the handler never read: the panel showed «Override active» and the agent's usual
    // provider answered. The field is gone; the model id alone picks the provider, so these read the model.

    [Fact]
    public async Task AModelOverride_IsTheModelTheGatewayReceives()
    {
        ArrangeAgent(systemPrompt: "You are a chess expert.", out var agentDefId);
        var models = new List<string>();
        _mockLlmService
            .Setup(c => c.GenerateCompletionStreamWithModelAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RequestSource>(),
                It.IsAny<double?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .Callback((string model, string _, string _, RequestSource _, double? _, int? _, CancellationToken _) =>
                models.Add(model))
            .Returns(() => ToAsyncEnumerable(new[] { new StreamChunk("One sentence.") }));

        await RunAsync(new PlaygroundChatCommand(agentDefId, "Tell me about chess", ModelOverride: "openai/gpt-4o-mini"));

        models.Should().Equal("openai/gpt-4o-mini");
    }

    [Theory]
    [InlineData(null, "gpt-4", "agent")]
    [InlineData("gpt-4", "gpt-4", "agent")] // the agent's own model, named again, is not an override
    [InlineData("openai/gpt-4o-mini", "openai/gpt-4o-mini", "override")]
    public async Task TheAgentConfigStep_SaysWhereTheModelCameFrom_AndNamesNoProvider(
        string? modelOverride, string model, string source)
    {
        ArrangeAgent(systemPrompt: "You are a chess expert.", out var agentDefId);

        var events = await RunAsync(new PlaygroundChatCommand(agentDefId, "Hello", ModelOverride: modelOverride));

        var details = events.Single(e => e.Type == StreamingEventType.Complete)
            .Data.Should().BeOfType<PlaygroundStreamingComplete>().Which
            .dataFlowSteps!.Single(s => s.stepName == "Agent Config").details;
        details.Should().Contain("modelSource", source);
        details.Should().NotContainKey("provider", "the request names no provider: the model id picks it");
        details["model"].Should().Be(model);
    }

    #endregion

    /// <summary>An active agent the repository returns, and the system prompts the gateway receives, one per call.</summary>
    private List<string> ArrangeAgent(string? systemPrompt, out Guid agentDefId, string? chatLanguage = null)
    {
        var id = Guid.NewGuid();
        agentDefId = id;
        var agentDef = CreateActiveAgentDefinition(id, "Referee", systemPrompt);
        if (chatLanguage is not null)
        {
            agentDef.SetChatLanguage(chatLanguage);
        }

        _mockAgentDefinitionRepository
            .Setup(r => r.GetByIdAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(agentDef);

        var prompts = new List<string>();
        _mockLlmService
            .Setup(c => c.GenerateCompletionStreamWithModelAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RequestSource>(),
                It.IsAny<double?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .Callback((string _, string system, string _, RequestSource _, double? _, int? _, CancellationToken _) =>
                prompts.Add(system))
            .Returns(() => ToAsyncEnumerable(new[] { new StreamChunk("One sentence.") }));
        return prompts;
    }

    private async Task<List<RagStreamingEvent>> RunAsync(PlaygroundChatCommand command)
    {
        var events = new List<RagStreamingEvent>();
        await foreach (var @event in _handler.Handle(command, CancellationToken.None))
        {
            events.Add(@event);
        }

        return events;
    }

    #endregion

    #region Helpers

    private void SetupLlmClientStream(StreamChunk[] chunks)
    {
        _mockLlmService
            .Setup(c => c.GenerateCompletionStreamWithModelAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<RequestSource>(),
                It.IsAny<double?>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .Returns(() => ToAsyncEnumerable(chunks));
    }

    private static AgentDefinitionEntity CreateActiveAgentDefinition(
        Guid id, string name, string? systemPrompt = null)
    {
        var prompts = new List<AgentPromptTemplate>();
        if (systemPrompt != null)
        {
            prompts.Add(AgentPromptTemplate.Create("system", systemPrompt));
        }

        var agent = AgentDefinitionEntity.Create(
            name: name,
            description: $"Test agent: {name}",
            config: AgentDefinitionConfig.Create("gpt-4", 2048, 0.7f),
            prompts: prompts);
        agent.Activate(); // Create() defaults to inactive; activate for "active" helper
        return agent;
    }

    private static AgentDefinitionEntity CreateInactiveAgentDefinition(Guid id, string name)
    {
        var agentDef = AgentDefinitionEntity.Create(
            name: name,
            description: $"Inactive test agent: {name}",
            config: AgentDefinitionConfig.Create("gpt-4", 2048, 0.7f));

        // Create() sets IsActive=false by default, so agent is already inactive.
        // Activate then Deactivate to ensure the domain event fires correctly.
        agentDef.Activate();
        agentDef.Deactivate();
        return agentDef;
    }

    private static async IAsyncEnumerable<T> ToAsyncEnumerable<T>(IEnumerable<T> items)
    {
        foreach (var item in items)
        {
            await Task.Yield();
            yield return item;
        }
    }

    #endregion
}
