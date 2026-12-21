using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Infrastructure.Entities;
using Api.Middleware.Exceptions;
using Api.Models;
using Api.Services;
using Api.SharedKernel.Domain.ValueObjects;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;
using FluentAssertions;
using Api.Tests.Constants;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Handlers;

/// <summary>
/// Comprehensive tests for StreamSetupGuideQueryHandler.
/// Tests streaming setup guide generation with progressive step delivery, LLM integration, and fallback behavior.
/// Coverage: validation, embedding, search, LLM generation, step parsing, default fallback, errors, cancellation.
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class StreamSetupGuideQueryHandlerTests
{
    private readonly Mock<IEmbeddingService> _embeddingServiceMock;
    private readonly Mock<IEmbeddingRepository> _embeddingRepositoryMock;
    private readonly Mock<ILlmService> _llmServiceMock;
    private readonly Mock<IPromptTemplateService> _promptTemplateServiceMock;
    // #4206: il cancello RAG. Di default concede, così i test esistenti restano sul loro soggetto.
    private readonly Mock<IRagAccessService> _ragAccessMock;
    private static readonly Guid TestUserId = Guid.NewGuid();
    private readonly IConfiguration _configuration;
    private readonly Mock<ILogger<StreamSetupGuideQueryHandler>> _loggerMock;
    private readonly FakeTimeProvider _fakeTimeProvider;
    private readonly StreamSetupGuideQueryHandler _handler;

    public StreamSetupGuideQueryHandlerTests()
    {
        _embeddingServiceMock = new Mock<IEmbeddingService>();
        _embeddingRepositoryMock = new Mock<IEmbeddingRepository>();
        // Default: no RAG context (empty search). Tests that exercise the LLM path
        // override this via SetupVectorSearchMock.
        _embeddingRepositoryMock
            .Setup(x => x.SearchByVectorAsync(
                It.IsAny<Guid>(),
                It.IsAny<Vector>(),
                It.IsAny<int>(),
                It.IsAny<double>(),
                It.IsAny<PdfViewer>(), It.IsAny<IReadOnlyList<Guid>?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Embedding>());
        _llmServiceMock = new Mock<ILlmService>();
        _promptTemplateServiceMock = new Mock<IPromptTemplateService>();
        _ragAccessMock = new Mock<IRagAccessService>();
        _ragAccessMock
            .Setup(s => s.CanAccessRagAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<UserRole>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _loggerMock = new Mock<ILogger<StreamSetupGuideQueryHandler>>();
        _fakeTimeProvider = new FakeTimeProvider();
        _fakeTimeProvider.SetUtcNow(new DateTimeOffset(2024, 1, 1, 12, 0, 0, TimeSpan.Zero));

        // Default: disable prompt database feature
        _configuration = CreateConfiguration(promptDatabaseEnabled: false);

        _handler = new StreamSetupGuideQueryHandler(
            _embeddingServiceMock.Object,
            _embeddingRepositoryMock.Object,
            _llmServiceMock.Object,
            _promptTemplateServiceMock.Object,
            _ragAccessMock.Object,
            _configuration,
            _loggerMock.Object,
            _fakeTimeProvider
        );
    }

    /// <summary>
    /// ADR-083 Fase 1 (#2504): configure pgvector to return setup chunks so the
    /// handler reaches the LLM path (instead of the default-steps fallback).
    /// </summary>
    private void SetupVectorSearchMock(string gameId, params string[] chunkTexts)
    {
        var embeddings = chunkTexts
            .Select((text, i) => new Embedding(
                Guid.NewGuid(),
                Guid.NewGuid(),
                text,
                new Vector(new float[] { 0.1f, 0.2f, 0.3f }),
                "test-model",
                chunkIndex: i,
                pageNumber: i + 1))
            .ToList();

        _embeddingRepositoryMock
            .Setup(x => x.SearchByVectorAsync(
                It.IsAny<Guid>(),
                It.IsAny<Vector>(),
                It.IsAny<int>(),
                It.IsAny<double>(),
                It.IsAny<PdfViewer>(), It.IsAny<IReadOnlyList<Guid>?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(embeddings);
    }
    [Fact]
    public async Task Handle_NonGuidGameId_FallsBackToDefaultSteps()
    {
        // ADR-083 Fase 1 (#2504): a non-GUID gameId fails the pgvector lookup guard
        // (Guid.TryParse in SearchSetupContextAsync) and falls back to the 5 default
        // steps. The RAG/LLM path for a valid gameId is covered by the
        // Handle_VectorSearchReturnsResults_* tests above.
        var gameId = "game123";
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        SetupSuccessfulLlmGeneration();

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert
        events.Should().NotBeEmpty();

        // State update events
        var stateUpdates = events.Where(e => e.Type == StreamingEventType.StateUpdate).ToList();
        stateUpdates.Should().NotBeEmpty();
        var firstState = stateUpdates[0].Data.Should().BeOfType<StreamingStateUpdate>().Which;
        firstState.message.Should().Be("Preparing setup guide...");

        // Setup step events
        var stepEvents = events.Where(e => e.Type == StreamingEventType.SetupStep).ToList();
        stepEvents.Should().NotBeEmpty();

        foreach (var stepEvent in stepEvents)
        {
            var step = stepEvent.Data.Should().BeOfType<StreamingSetupStep>().Which;
            step.step.Should().NotBeNull();
            (step.step.stepNumber > 0).Should().BeTrue();
            step.step.title.Should().NotBeEmpty();
            step.step.instruction.Should().NotBeEmpty();
        }

        // Complete event
        var completeEvent = events.LastOrDefault(e => e.Type == StreamingEventType.Complete);
        completeEvent.Should().NotBeNull();
        var complete = completeEvent.Data.Should().BeOfType<StreamingComplete>().Which;
        (complete.estimatedReadingTimeMinutes >= 5).Should().BeTrue();
    }

    [Fact]
    public async Task Handle_VectorSearchReturnsResults_CallsLlmWithRetrievedContext()
    {
        // ADR-083 Fase 1 (#2504): when pgvector returns setup chunks, the handler
        // must call the LLM with that retrieved context (not fall back to default steps).
        var gameId = Guid.NewGuid().ToString();
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        SetupEmbeddingMock();
        SetupVectorSearchMock(gameId, "Place the board in the center and shuffle the deck.");
        SetupLlmMock("STEP 1: Place the Board\nPut the game board in the center.");

        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // The LLM was called with the retrieved chunk text embedded in the user prompt.
        _llmServiceMock.Verify(
            x => x.GenerateCompletionAsync(
                It.IsAny<string>(),
                It.Is<string>(p => p.Contains("Place the board in the center")),
                It.IsAny<RequestSource>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        // #3388: grounding-contract — parsed steps carry the retrieved rulebook
        // reference, so the terminal Complete event must report "Grounded".
        var completeEvent = events.LastOrDefault(e => e.Type == StreamingEventType.Complete);
        completeEvent.Should().NotBeNull();
        var complete = completeEvent!.Data.Should().BeOfType<StreamingComplete>().Which;
        complete.GroundingStatus.Should().Be("Grounded");
    }

    [Fact]
    public async Task Handle_VectorSearchResults_WithPlayerCount_IncludesPlayerCountInstruction()
    {
        // ADR-083 Fase 1 (#2504): the player count must reach the LLM prompt so the
        // guide adapts to 4 players. Only reachable once the RAG context exists.
        var gameId = Guid.NewGuid().ToString();
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User", PlayerCount: 4);

        SetupEmbeddingMock();
        SetupVectorSearchMock(gameId, "Setup varies by the number of players.");
        SetupLlmMock("STEP 1: Setup\nPrepare for the players.");

        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        _llmServiceMock.Verify(
            x => x.GenerateCompletionAsync(
                It.IsAny<string>(),
                It.Is<string>(p => p.Contains("PLAYER COUNT: 4 players")),
                It.IsAny<RequestSource>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_LlmGeneratesSteps_QdrantRemoved_ReturnsDefaultSteps()
    {
        // Arrange — After legacy vector removal, SearchSetupContextAsync always returns false,
        // so the LLM is never called. Default steps are returned instead of LLM-parsed steps.
        var gameId = "game123";
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        SetupEmbeddingMock();
        SetupLlmMock("STEP 1: Place the Board\nPut the game board in the center.", totalTokens: 100);

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert — Default steps returned (5 steps, not LLM-parsed)
        var stepEvents = events.Where(e => e.Type == StreamingEventType.SetupStep).ToList();
        stepEvents.Count.Should().Be(5);

        var step1 = stepEvents[0].Data.Should().BeOfType<StreamingSetupStep>().Which.step;
        step1.stepNumber.Should().Be(1);
        step1.title.Should().Be("Prepare Components");

        var completeEvent = events.LastOrDefault(e => e.Type == StreamingEventType.Complete);
        completeEvent.Should().NotBeNull();
        var complete = completeEvent.Data.Should().BeOfType<StreamingComplete>().Which;
        complete.totalTokens.Should().Be(0); // No LLM call, so 0 tokens

        // #3388: grounding-contract — default fallback steps carry no rulebook
        // references (CreateDefaultSetupStepsStatic), so the terminal Complete event
        // must report "Ungrounded".
        complete.GroundingStatus.Should().Be("Ungrounded");
    }

    [Fact]
    public async Task Handle_OptionalSteps_QdrantRemoved_ReturnsDefaultStepsAllRequired()
    {
        // Arrange — After legacy vector removal, SearchSetupContextAsync always returns false,
        // so the LLM is never called. Default steps are returned (all non-optional).
        var gameId = "game123";
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        SetupEmbeddingMock();
        SetupLlmMock("STEP 1: Required\nThis is required.\n\nSTEP 2: [OPTIONAL] Advanced\nOptional step.");

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert — Default steps returned (5 steps, all non-optional)
        var stepEvents = events.Where(e => e.Type == StreamingEventType.SetupStep).ToList();
        stepEvents.Count.Should().Be(5);

        // All default steps are non-optional
        foreach (var stepEvent in stepEvents)
        {
            var step = stepEvent.Data.Should().BeOfType<StreamingSetupStep>().Which.step;
            step.isOptional.Should().BeFalse();
        }
    }
    [Fact]
    public async Task Handle_EmbeddingFails_ReturnsDefaultSteps()
    {
        // Arrange
        var gameId = "game123";
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        _embeddingServiceMock
            .Setup(x => x.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<EmbeddingPurpose>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmbeddingResult
            {
                Success = false,
                ErrorMessage = "Embedding service error"
            });

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert
        // When embedding fails, handler returns default steps with Success=true (graceful degradation)
        // So we check for the initial "Preparing" state update instead
        var stateUpdate = events.FirstOrDefault(e => e.Type == StreamingEventType.StateUpdate);
        stateUpdate.Should().NotBeNull();
        var stateData = stateUpdate.Data.Should().BeOfType<StreamingStateUpdate>().Which;
        stateData.message.Should().Be("Preparing setup guide...");

        var stepEvents = events.Where(e => e.Type == StreamingEventType.SetupStep).ToList();
        stepEvents.Count.Should().Be(5); // Default has 5 steps

        var step1 = stepEvents[0].Data.Should().BeOfType<StreamingSetupStep>().Which.step;
        step1.title.Should().Be("Prepare Components");

        // Should NOT call LLM
        _llmServiceMock.Verify(
            x => x.GenerateCompletionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Handle_NoVectorResults_ReturnsDefaultSteps()
    {
        // Arrange — legacy vector path; handler always gets no vector results
        var gameId = "game123";
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        SetupEmbeddingMock();

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert
        var stepEvents = events.Where(e => e.Type == StreamingEventType.SetupStep).ToList();
        stepEvents.Count.Should().Be(5); // Default steps

        // Should NOT call LLM when no vector results
        _llmServiceMock.Verify(
            x => x.GenerateCompletionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Handle_LlmFails_ReturnsDefaultSteps()
    {
        // Arrange
        var gameId = "game123";
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        SetupEmbeddingMock();

        _llmServiceMock
            .Setup(x => x.GenerateCompletionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(LlmCompletionResult.CreateFailure("LLM service error"));

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert
        var stepEvents = events.Where(e => e.Type == StreamingEventType.SetupStep).ToList();
        stepEvents.Count.Should().Be(5); // Default steps
    }

    [Fact]
    public async Task Handle_LlmReturnsEmptyResponse_ReturnsDefaultSteps()
    {
        // Arrange
        var gameId = "game123";
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        SetupEmbeddingMock();
        SetupLlmMock(""); // Empty response

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert
        var stepEvents = events.Where(e => e.Type == StreamingEventType.SetupStep).ToList();
        stepEvents.Count.Should().Be(5); // Default steps
    }

    [Fact]
    public async Task Handle_ExceptionDuringGeneration_ReturnsDefaultSteps()
    {
        // Arrange — legacy vector path; embedding failure triggers graceful degradation
        var gameId = "game123";
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        _embeddingServiceMock
            .Setup(x => x.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<EmbeddingPurpose>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Unexpected error"));

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert
        var stepEvents = events.Where(e => e.Type == StreamingEventType.SetupStep).ToList();
        stepEvents.Count.Should().Be(5); // Default steps

        var completeEvent = events.LastOrDefault(e => e.Type == StreamingEventType.Complete);
        completeEvent.Should().NotBeNull();
    }
    [Fact]
    public async Task Handle_EmptyGameId_ReturnsError()
    {
        // Arrange
        var query = new StreamSetupGuideQuery("", TestUserId, "User");

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert
        events.Should().ContainSingle();
        events[0].Type.Should().Be(StreamingEventType.Error);
        var error = events[0].Data.Should().BeOfType<StreamingError>().Which;
        error.errorMessage.Should().Be("Game ID is required.");
        error.errorCode.Should().Be("EMPTY_GAME_ID");
    }

    [Fact]
    public async Task Handle_WhitespaceGameId_ReturnsError()
    {
        // Arrange
        var query = new StreamSetupGuideQuery("   ", TestUserId, "User");

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert
        events.Should().ContainSingle();
        events[0].Type.Should().Be(StreamingEventType.Error);
    }

    [Fact]
    public async Task Handle_NullGameId_ReturnsError()
    {
        // Arrange
        var query = new StreamSetupGuideQuery(null!, TestUserId, "User");

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert
        events.Should().ContainSingle();
        events[0].Type.Should().Be(StreamingEventType.Error);
    }
    [Fact]
    public async Task Handle_CancellationRequested_StopsStreaming()
    {
        // Arrange
        var gameId = "game123";
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        SetupSuccessfulLlmGeneration();

        using var cts = new CancellationTokenSource();

        // Act
        var events = new List<RagStreamingEvent>();
        var eventCount = 0;

        try
        {
            await foreach (var evt in _handler.Handle(query, cts.Token))
            {
                events.Add(evt);
                eventCount++;

                // Cancel after initial state update
                if (eventCount == 2)
                {
                    await cts.CancelAsync();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected
        }

        // Assert
        events.Count.Should().BeInRange(1, 5); // Should stop early
        cts.IsCancellationRequested.Should().BeTrue();
    }
    [Fact]
    public async Task Handle_PromptDatabaseEnabled_QdrantRemoved_ReturnsDefaultSteps()
    {
        // Arrange — After legacy vector removal, SearchSetupContextAsync always returns false,
        // so the LLM is never called and default steps are returned regardless of prompt config.
        var gameId = "game123";
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        var customPrompt = "Custom setup guide system prompt from database";
        _promptTemplateServiceMock
            .Setup(x => x.GetActivePromptAsync("setup-guide-system-prompt", It.IsAny<CancellationToken>()))
            .ReturnsAsync(customPrompt);

        SetupEmbeddingMock();
        SetupLlmMock("STEP 1: Test\nTest instruction");

        // Create handler with prompt database enabled
        var configWithPromptDb = CreateConfiguration(promptDatabaseEnabled: true);
        var handlerWithPromptDb = new StreamSetupGuideQueryHandler(
            _embeddingServiceMock.Object,
            _embeddingRepositoryMock.Object,
            _llmServiceMock.Object,
            _promptTemplateServiceMock.Object,
            _ragAccessMock.Object,
            configWithPromptDb,
            _loggerMock.Object,
            _fakeTimeProvider
        );

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in handlerWithPromptDb.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert — legacy vector removed, so search always fails → default steps, LLM never called
        var stepEvents = events.Where(e => e.Type == StreamingEventType.SetupStep).ToList();
        stepEvents.Count.Should().Be(5); // Default steps

        _llmServiceMock.Verify(
            x => x.GenerateCompletionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Handle_PromptDatabaseDisabled_QdrantRemoved_ReturnsDefaultSteps()
    {
        // Arrange — After legacy vector removal, SearchSetupContextAsync always returns false,
        // so the LLM is never called and default steps are returned.
        var gameId = "game123";
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        SetupEmbeddingMock();
        SetupLlmMock("STEP 1: Test\nTest instruction");

        // Use default handler (prompt database disabled in constructor)
        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert — legacy vector removed, so search always fails → default steps, LLM never called
        var stepEvents = events.Where(e => e.Type == StreamingEventType.SetupStep).ToList();
        stepEvents.Count.Should().Be(5); // Default steps

        _promptTemplateServiceMock.Verify(
            x => x.GetActivePromptAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never
        );

        _llmServiceMock.Verify(
            x => x.GenerateCompletionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Handle_PromptTemplateFails_QdrantRemoved_ReturnsDefaultSteps()
    {
        // Arrange — After legacy vector removal, SearchSetupContextAsync always returns false,
        // so the LLM is never called and default steps are returned regardless of prompt template failures.
        var gameId = "game123";
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        _promptTemplateServiceMock
            .Setup(x => x.GetActivePromptAsync("setup-guide-system-prompt", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Database error"));

        SetupEmbeddingMock();
        SetupLlmMock("STEP 1: Test\nTest instruction");

        // Create handler with prompt database enabled
        var configWithPromptDb = CreateConfiguration(promptDatabaseEnabled: true);
        var handlerWithPromptDb = new StreamSetupGuideQueryHandler(
            _embeddingServiceMock.Object,
            _embeddingRepositoryMock.Object,
            _llmServiceMock.Object,
            _promptTemplateServiceMock.Object,
            _ragAccessMock.Object,
            configWithPromptDb,
            _loggerMock.Object,
            _fakeTimeProvider
        );

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in handlerWithPromptDb.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert — legacy vector removed, so search always fails → default steps, LLM never called
        var stepEvents = events.Where(e => e.Type == StreamingEventType.SetupStep).ToList();
        stepEvents.Count.Should().Be(5); // Default steps

        _llmServiceMock.Verify(
            x => x.GenerateCompletionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }
    [Fact]
    public async Task Handle_EstimatedTimeCalculation_MinimumFiveMinutes()
    {
        // Arrange
        var gameId = "game123";
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        var llmResponse = "STEP 1: Quick Setup\nJust one step.";
        SetupEmbeddingMock();
        SetupLlmMock(llmResponse);

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert
        var completeEvent = events.LastOrDefault(e => e.Type == StreamingEventType.Complete);
        completeEvent.Should().NotBeNull();
        var complete = completeEvent.Data.Should().BeOfType<StreamingComplete>().Which;
        (complete.estimatedReadingTimeMinutes >= 5).Should().BeTrue(); // Minimum 5 minutes
    }

    [Fact]
    public async Task Handle_MultipleSteps_QdrantRemoved_DefaultStepsCalculateTimeCorrectly()
    {
        // Arrange — After legacy vector removal, SearchSetupContextAsync always returns false,
        // so the LLM is never called. Default steps (5) are returned.
        // 5 steps * 2 min/step = 10 minutes.
        var gameId = "game123";
        var query = new StreamSetupGuideQuery(gameId, TestUserId, "User");

        SetupEmbeddingMock();
        SetupLlmMock("STEP 1: First\nInstruction 1");

        // Act
        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(query, TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        // Assert — Default 5 steps returned
        var stepEvents = events.Where(e => e.Type == StreamingEventType.SetupStep).ToList();
        stepEvents.Count.Should().Be(5);

        var completeEvent = events.LastOrDefault(e => e.Type == StreamingEventType.Complete);
        completeEvent.Should().NotBeNull();
        var complete = completeEvent.Data.Should().BeOfType<StreamingComplete>().Which;
        complete.estimatedReadingTimeMinutes.Should().Be(10); // 5 steps * 2 min/step
    }

    private static IConfiguration CreateConfiguration(bool promptDatabaseEnabled)
    {
        var configBuilder = new ConfigurationBuilder();
        configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Features:PromptDatabase"] = promptDatabaseEnabled.ToString()
        });
        return configBuilder.Build();
    }

    private void SetupSuccessfulLlmGeneration()
    {
        var llmResponse = @"STEP 1: Prepare the Game
Organize all components.

STEP 2: Setup the Board
Place the board in the center.

STEP 3: Distribute Materials
Give each player their starting items.";

        SetupEmbeddingMock();
        SetupLlmMock(llmResponse);
    }

    // ─── #4206: la guida legge la KB del gioco, quindi passa dal cancello RAG ───────────────────

    [Fact]
    public async Task Handle_UserWithoutOwnership_IsDenied_BeforeAnySearchOrLlm()
    {
        var gameId = Guid.NewGuid();
        var deny = new Mock<IRagAccessService>();
        deny.Setup(s => s.CanAccessRagAsync(TestUserId, gameId, UserRole.User, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var handler = new StreamSetupGuideQueryHandler(
            _embeddingServiceMock.Object,
            _embeddingRepositoryMock.Object,
            _llmServiceMock.Object,
            _promptTemplateServiceMock.Object,
            deny.Object,
            _configuration,
            _loggerMock.Object,
            _fakeTimeProvider);
        SetupEmbeddingMock();
        SetupVectorSearchMock(gameId.ToString(), "Place the board in the middle of the table.");
        SetupLlmMock("STEP 1: Board\nPlace the board.");

        var events = new List<RagStreamingEvent>();
        var act = async () =>
        {
            await foreach (var evt in handler.Handle(
                new StreamSetupGuideQuery(gameId.ToString(), TestUserId, "User"), TestContext.Current.CancellationToken))
            {
                events.Add(evt);
            }
        };

        (await act.Should().ThrowAsync<RagOwnershipRequiredException>()).Which.GameId.Should().Be(gameId);
        events.Should().BeEmpty("il diniego arriva prima di qualunque evento, compreso lo stato iniziale");
        _embeddingServiceMock.VerifyNoOtherCalls();
        _embeddingRepositoryMock.VerifyNoOtherCalls();
        _llmServiceMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_UserWithAccess_GetsTheGuide_AndTheGateSeesTheirRole()
    {
        var gameId = Guid.NewGuid();
        SetupEmbeddingMock();
        SetupVectorSearchMock(gameId.ToString(), "Place the board in the middle of the table.");
        SetupLlmMock("STEP 1: Board\nPlace the board.");

        var events = new List<RagStreamingEvent>();
        await foreach (var evt in _handler.Handle(
            new StreamSetupGuideQuery(gameId.ToString(), TestUserId, "Admin"), TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        events.Should().Contain(e => e.Type == StreamingEventType.Complete);
        _ragAccessMock.Verify(
            s => s.CanAccessRagAsync(TestUserId, gameId, UserRole.Admin, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private void SetupEmbeddingMock()
    {
        var embedding = new float[] { 0.1f, 0.2f, 0.3f };
        _embeddingServiceMock
            .Setup(x => x.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<EmbeddingPurpose>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmbeddingResult
            {
                Success = true,
                Embeddings = new List<float[]> { embedding }
            });
    }


    private void SetupLlmMock(string response, int totalTokens = 50)
    {
        _llmServiceMock
            .Setup(x => x.GenerateCompletionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(LlmCompletionResult.CreateSuccess(
                response,
                new LlmUsage(30, totalTokens - 30, totalTokens),
                null,
                null
            ));
    }

}

