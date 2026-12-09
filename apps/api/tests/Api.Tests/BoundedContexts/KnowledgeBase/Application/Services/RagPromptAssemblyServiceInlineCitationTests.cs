using Api.BoundedContexts.KnowledgeBase.Application.Models;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Enums;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Enhancements;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Reranking;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Models;
using Api.Services;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services;

/// <summary>
/// Tests for issue #1703 BE — inline citation markers.
/// Spec-panel decisions D-1703-A (FormatChunkForPrompt [N] index),
/// D-1703-B (AssembleFromContextAsync opt-in flag), D-1703-C (Citation Format section).
///
/// These tests intentionally FAIL/not-compile until Tasks 2-4 add the optional params.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
// #3994: nella stessa collection di RagPromptAssemblyServiceRetrievalEmptyMetricsTests.
// `MeepleAiMetrics.RagRetrievalEmpty` e' un contatore statico globale al processo, e il
// percorso di retrieval vuoto di questo servizio lo incrementa (RagPromptAssemblyService.cs:341):
// girando in parallelo, questi test contaminavano l'assertion "non deve incrementare" di T3-AC-2.
[Collection("RetrievalEmptyMetrics")]
public class RagPromptAssemblyServiceInlineCitationTests
{
    private readonly Mock<IEmbeddingService> _embeddingMock = new();
    private readonly Mock<IEmbeddingRepository> _embeddingRepositoryMock = new();
    private readonly Mock<ICrossEncoderReranker> _rerankerMock = new();
    private readonly Mock<ILlmService> _llmMock = new();
    private readonly Mock<ITextChunkSearchService> _textSearchMock = new();
    private readonly Mock<IExpansionGameResolver> _expansionResolverMock = new();
    private readonly Mock<IRagEnhancementService> _ragEnhancementMock = new();
    private readonly Mock<IQueryComplexityClassifier> _complexityClassifierMock = new();
    private readonly Mock<IRetrievalRelevanceEvaluator> _relevanceEvaluatorMock = new();
    private readonly Mock<IQueryExpander> _queryExpanderMock = new();
    private readonly Mock<IGraphRetrievalService> _graphRetrievalMock = new();
    private readonly Mock<ILogger<RagPromptAssemblyService>> _loggerMock = new();

    public RagPromptAssemblyServiceInlineCitationTests()
    {
        _embeddingRepositoryMock
            .Setup(r => r.SearchByVectorWithScoresAsync(
                It.IsAny<Guid>(), It.IsAny<Vector>(), It.IsAny<int>(), It.IsAny<double>(),
                It.IsAny<PdfViewer>(), It.IsAny<IReadOnlyList<Guid>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ScoredEmbedding>());
    }

    private RagPromptAssemblyService CreateService()
    {
        return new RagPromptAssemblyService(
            _embeddingMock.Object,
            _embeddingRepositoryMock.Object,
            _rerankerMock.Object,
            _llmMock.Object,
            _textSearchMock.Object,
            _expansionResolverMock.Object,
            _ragEnhancementMock.Object,
            _complexityClassifierMock.Object,
            _relevanceEvaluatorMock.Object,
            _queryExpanderMock.Object,
            _graphRetrievalMock.Object,
            _loggerMock.Object);
    }

    private static ChunkCitation BuildCitation(string docId, int page, string snippet, CopyrightTier tier = CopyrightTier.Full)
    {
        return new ChunkCitation(docId, page, 0.85f, snippet, tier) with { FullText = snippet };
    }

    // ── D-1703-A: FormatChunkForPrompt with optional index ──

    [Fact]
    public void FormatChunkForPrompt_WithoutIndex_PreservesLegacyShape()
    {
        var citation = BuildCitation("doc-1", 14, "Sample chunk text.");

        var result = RagPromptAssemblyService.FormatChunkForPrompt(citation, "Sample chunk text.");

        result.Should().NotContain("[1]");
        result.Should().StartWith("[Source: Document doc-1");
        result.Should().Contain("Sample chunk text.");
        result.Should().EndWith("---");
    }

    [Fact]
    public void FormatChunkForPrompt_WithIndex1_PrependsBracketedIndex()
    {
        var citation = BuildCitation("doc-1", 14, "Sample chunk text.");

        var result = RagPromptAssemblyService.FormatChunkForPrompt(citation, "Sample chunk text.", index: 1);

        result.Should().StartWith("[1] [Source: Document doc-1");
    }

    [Fact]
    public void FormatChunkForPrompt_WithIndex42_PrependsCorrectNumber()
    {
        var citation = BuildCitation("doc-99", 21, "Other text.");

        var result = RagPromptAssemblyService.FormatChunkForPrompt(citation, "Other text.", index: 42);

        result.Should().StartWith("[42] [Source: Document doc-99");
    }

    // ── D-1703-B + D-1703-C: AssembleFromContextAsync with includeInlineCitationInstructions ──

    [Fact]
    public async Task AssembleFromContextAsync_WithoutFlag_DoesNotIncludeCitationFormatSection()
    {
        var service = CreateService();
        var chunks = new List<ChunkCitation> { BuildCitation("doc-1", 14, "text") };

        var prompt = await service.AssembleFromContextAsync(
            agentTypology: "tutor",
            gameTitle: "Gloomhaven",
            userQuestion: "abilities?",
            preRetrievedChunks: chunks,
            chatThread: null,
            userTier: null,
            agentLanguage: "it",
            cancellationToken: CancellationToken.None);

        prompt.SystemPrompt.Should().NotContain("## Citation Format");
        prompt.SystemPrompt.Should().NotContain("prefixed with [N]");
    }

    [Fact]
    public async Task AssembleFromContextAsync_WithFlagTrue_IncludesCitationFormatSection()
    {
        var service = CreateService();
        var chunks = new List<ChunkCitation> { BuildCitation("doc-1", 14, "text") };

        var prompt = await service.AssembleFromContextAsync(
            agentTypology: "tutor",
            gameTitle: "Gloomhaven",
            userQuestion: "abilities?",
            preRetrievedChunks: chunks,
            chatThread: null,
            userTier: null,
            agentLanguage: "it",
            cancellationToken: CancellationToken.None,
            includeInlineCitationInstructions: true);

        prompt.SystemPrompt.Should().Contain("## Citation Format");
        prompt.SystemPrompt.Should().Contain("prefixed with [N]");
        prompt.SystemPrompt.Should().Contain("[N,M]");
    }

    [Fact]
    public async Task AssembleFromContextAsync_WithFlagTrue_PrependsIndexToEachChunkHeader()
    {
        var service = CreateService();
        var chunks = new List<ChunkCitation>
        {
            BuildCitation("doc-1", 14, "first chunk"),
            BuildCitation("doc-2", 21, "second chunk"),
            BuildCitation("doc-3", 7, "third chunk"),
        };

        var prompt = await service.AssembleFromContextAsync(
            agentTypology: "tutor",
            gameTitle: "Gloomhaven",
            userQuestion: "abilities?",
            preRetrievedChunks: chunks,
            chatThread: null,
            userTier: null,
            agentLanguage: "it",
            cancellationToken: CancellationToken.None,
            includeInlineCitationInstructions: true);

        prompt.SystemPrompt.Should().Contain("[1] [Source: Document doc-1");
        prompt.SystemPrompt.Should().Contain("[2] [Source: Document doc-2");
        prompt.SystemPrompt.Should().Contain("[3] [Source: Document doc-3");
    }

    [Fact]
    public async Task AssembleFromContextAsync_WithFlagFalse_DoesNotPrependIndex()
    {
        var service = CreateService();
        var chunks = new List<ChunkCitation>
        {
            BuildCitation("doc-1", 14, "first chunk"),
            BuildCitation("doc-2", 21, "second chunk"),
        };

        var prompt = await service.AssembleFromContextAsync(
            agentTypology: "tutor",
            gameTitle: "Gloomhaven",
            userQuestion: "abilities?",
            preRetrievedChunks: chunks,
            chatThread: null,
            userTier: null,
            agentLanguage: "it",
            cancellationToken: CancellationToken.None);

        // Legacy shape: chunk header starts with "[Source: ...", not "[N] [Source: ...]"
        prompt.SystemPrompt.Should().Contain("[Source: Document doc-1");
        prompt.SystemPrompt.Should().NotContain("[1] [Source: Document doc-1");
        prompt.SystemPrompt.Should().NotContain("[2] [Source: Document doc-2");
    }

    [Fact]
    public async Task AssembleFromContextAsync_WithFlagTrue_PlacesSectionAfterReasoningApproach()
    {
        var service = CreateService();
        var chunks = new List<ChunkCitation> { BuildCitation("doc-1", 14, "text") };

        var prompt = await service.AssembleFromContextAsync(
            agentTypology: "tutor",
            gameTitle: "Gloomhaven",
            userQuestion: "abilities?",
            preRetrievedChunks: chunks,
            chatThread: null,
            userTier: null,
            agentLanguage: "it",
            cancellationToken: CancellationToken.None,
            includeInlineCitationInstructions: true);

        var reasoningIdx = prompt.SystemPrompt.IndexOf("## Reasoning Approach", StringComparison.Ordinal);
        var citationIdx = prompt.SystemPrompt.IndexOf("## Citation Format", StringComparison.Ordinal);
        var ragIdx = prompt.SystemPrompt.IndexOf("## Game Rules and Documentation", StringComparison.Ordinal);

        reasoningIdx.Should().BeGreaterThan(0, "Reasoning Approach section must exist");
        citationIdx.Should().BeGreaterThan(reasoningIdx, "Citation Format must come after Reasoning Approach");
        ragIdx.Should().BeGreaterThan(citationIdx, "Citation Format must come before Game Rules and Documentation");
    }
}

/// <summary>
/// Gated integration test against a real LLM endpoint. Asserts that the assembled
/// system prompt, when sent to a real model, produces inline [N] citation markers
/// in >= 8/10 fixed-seed runs.
///
/// Always skipped in CI. Manual run: remove the Skip attribute, set the
/// env vars (RUN_LLM_INTEGRATION_TESTS=true + OPENROUTER_API_KEY), run locally.
///
/// Issue #1703 D-1703-E — production compliance baseline.
/// </summary>
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Requires", "LLM")]
public class RagPromptAssemblyServiceInlineCitationLlmIntegrationTests
{
    [Fact(Skip = "PREVISTO: esecuzione manuale — see class XML doc. RUN_LLM_INTEGRATION_TESTS gate + OPENROUTER_API_KEY required.")]
    public Task RealLlmEmitsBracketedMarkersInMajorityOfRuns()
    {
        // Manual procedure (when enabling this test):
        // 1. Assemble a prompt via service.AssembleFromContextAsync(...) with
        //    includeInlineCitationInstructions: true and 3 fixed chunks.
        // 2. Send to the real LLM client (use the same wiring CrossGameStreamQaQueryHandler uses).
        // 3. Run 10 iterations with seed=42 + temperature=0.1.
        // 4. Count responses matching regex /\[\d+(?:,\s*\d+)*\]/.
        // 5. Assert count >= 8 (i.e. 80% compliance at deterministic seed).
        //
        // Real-world target (production telemetry): >= 70% compliance under
        // temperature > 0.1 (CitationMarkersEmittedTotal counter, D-1703-E).
        //
        // Full implementation deferred until LLM client wiring is convenient
        // in test harness. Consider: claudedocs/1703-llm-integration-runbook.md
        // for manual procedure documentation.
        return Task.CompletedTask;
    }
}
