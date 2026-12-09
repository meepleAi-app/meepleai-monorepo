using Api.BoundedContexts.KnowledgeBase.Application.Models;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Enums;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Services;
using Api.SharedKernel.Domain.Enums;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

using SharedUserTier = Api.SharedKernel.Domain.ValueObjects.UserTier;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// #3390 Slice 2: <see cref="AskGroundedSessionQueryHandler"/> produces a grounded, non-streaming
/// answer for the in-session image/text path. Grounding is derived from the citation count
/// (Grounded iff citations > 0), mirroring the SSE text path's #3388 invariant.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "3390")]
public sealed class AskGroundedSessionQueryHandlerTests
{
    private static readonly Guid AskingUser = Guid.NewGuid();

    [Fact]
    public async Task Handle_WithCitations_ReturnsGroundedAnswerWithMappedCitations()
    {
        // Arrange — retrieval yields one Full-tier citation.
        var citations = new List<ChunkCitation>
        {
            new ChunkCitation(
                DocumentId: "doc-1",
                PageNumber: 4,
                RelevanceScore: 0.87f,
                SnippetPreview: "Victory points are scored at game end.",
                CopyrightTier: CopyrightTier.Full,
                IsPublic: true),
        };
        var handler = BuildHandler(citations, llmAnswer: "You score victory points at game end. [Page 4]");

        // Act
        var result = await handler.Handle(
            new AskGroundedSessionQuery(Guid.NewGuid(), "How do I score points?", GameStateContext: null, UserId: AskingUser, Viewer: PdfViewer.User(AskingUser)),
            TestContext.Current.CancellationToken);

        // Assert
        result.GroundingStatus.Should().Be(GroundingStatus.Grounded, "citations were produced");
        result.Citations.Should().ContainSingle();
        result.Citations[0].DocumentId.Should().Be("doc-1");
        result.Citations[0].PageNumber.Should().Be(4);
        result.Citations[0].SnippetPreview.Should().Be("Victory points are scored at game end.", "Full-tier keeps the preview");
        result.Answer.Should().Contain("[Page 4]");
        result.Confidence.Should().NotBeNull("ComputeConfidence returns a value when citations exist");
    }

    [Fact]
    public async Task Handle_NoCitations_ReturnsUngrounded()
    {
        // Arrange — retrieval yields nothing (query not covered by the rulebook).
        var handler = BuildHandler(new List<ChunkCitation>(), llmAnswer: "I couldn't find that in the rulebook.");

        // Act
        var result = await handler.Handle(
            new AskGroundedSessionQuery(Guid.NewGuid(), "What is the airspeed of a swallow?", GameStateContext: null, UserId: AskingUser, Viewer: PdfViewer.User(AskingUser)),
            TestContext.Current.CancellationToken);

        // Assert
        result.GroundingStatus.Should().Be(GroundingStatus.Ungrounded, "zero citations -> ungrounded (never fabricate grounded)");
        result.Citations.Should().BeEmpty();
        result.Confidence.Should().BeNull("ComputeConfidence returns null with no citations");
    }

    [Fact]
    public async Task Handle_GenerationFails_ThrowsSoCallerCanDegrade()
    {
        // Arrange — retrieval works but the LLM call fails.
        var handler = BuildHandler(
            new List<ChunkCitation>(),
            llmAnswer: null,
            llmSuccess: false);

        // Act
        var act = () => handler.Handle(
            new AskGroundedSessionQuery(Guid.NewGuid(), "Question", GameStateContext: null, UserId: AskingUser, Viewer: PdfViewer.User(AskingUser)),
            TestContext.Current.CancellationToken);

        // Assert — SessionTracking catches this to fall back to the multimodal-only path.
        await act.Should().ThrowAsync<GroundedSessionGenerationException>();
    }

    [Fact]
    public async Task Handle_SuccessButEmptyResponse_Throws()
    {
        // Arrange — provider returns Success=true but a blank body. Must be treated as a failure
        // so the caller degrades, not shipped as a blank "grounded" answer (would 500 downstream).
        var handler = BuildHandler(new List<ChunkCitation>(), llmAnswer: "   ", llmSuccess: true);

        // Act
        var act = () => handler.Handle(
            new AskGroundedSessionQuery(Guid.NewGuid(), "Question", GameStateContext: null, UserId: AskingUser, Viewer: PdfViewer.User(AskingUser)),
            TestContext.Current.CancellationToken);

        // Assert
        await act.Should().ThrowAsync<GroundedSessionGenerationException>();
    }

    [Fact]
    public async Task Handle_WithResponseInstructions_AddsThemToTheSystemPromptNotToTheRetrievalQuery()
    {
        // #4751: the caller's answer format (the Arbitro's VERDETTO/NOTA) is an instruction for the
        // generation step. The question is also the retrieval query: a format pasted into it would
        // be embedded and matched against the rulebook, and pull in chunks about the format.
        var retrievalQueries = new List<string>();
        var systemPrompts = new List<string>();
        var handler = BuildHandler(
            new List<ChunkCitation>(),
            llmAnswer: "VERDETTO: ok",
            retrievalQueries: retrievalQueries,
            systemPrompts: systemPrompts);

        await handler.Handle(
            new AskGroundedSessionQuery(
                Guid.NewGuid(), "Il ladro si sposta subito?", GameStateContext: null, UserId: Guid.Empty, Viewer: PdfViewer.PublicOnly,
                ResponseInstructions: "Rispondi con VERDETTO: e NOTA:"),
            TestContext.Current.CancellationToken);

        retrievalQueries.Should().ContainSingle().Which.Should().Be("Il ladro si sposta subito?");
        systemPrompts.Should().ContainSingle().Which.Should().EndWith("Rispondi con VERDETTO: e NOTA:");
    }

    [Fact]
    public async Task Handle_WithoutResponseInstructions_LeavesTheSystemPromptAsAssembled()
    {
        var systemPrompts = new List<string>();
        var handler = BuildHandler(new List<ChunkCitation>(), llmAnswer: "answer", systemPrompts: systemPrompts);

        await handler.Handle(
            new AskGroundedSessionQuery(Guid.NewGuid(), "Question", GameStateContext: null, UserId: AskingUser, Viewer: PdfViewer.User(AskingUser)),
            TestContext.Current.CancellationToken);

        systemPrompts.Should().ContainSingle().Which.Should().Be("You are a helpful board game tutor.");
    }

    [Fact]
    public async Task Handle_WhenTheGatewayRefusesTheCall_TheExceptionCarriesItsCode()
    {
        // #4751: a refusal by the gateway (daily cap, quota) has a code and a message of its own. The
        // exception used to carry only the text, so a caller could not tell it from «provider down».
        var handler = BuildHandler(
            new List<ChunkCitation>(),
            llmAnswer: null,
            llmSuccess: false,
            failureMetadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["error_code"] = "AI_DAILY_BUDGET_EXCEEDED",
            });

        var act = () => handler.Handle(
            new AskGroundedSessionQuery(Guid.NewGuid(), "Question", GameStateContext: null, UserId: AskingUser, Viewer: PdfViewer.User(AskingUser)),
            TestContext.Current.CancellationToken);

        var ex = (await act.Should().ThrowAsync<GroundedSessionGenerationException>()).Which;
        ex.ErrorCode.Should().Be("AI_DAILY_BUDGET_EXCEEDED");
    }

    [Fact]
    public async Task Handle_WhenTheFailureHasNoCode_TheExceptionHasNoCode()
    {
        var handler = BuildHandler(new List<ChunkCitation>(), llmAnswer: null, llmSuccess: false);

        var act = () => handler.Handle(
            new AskGroundedSessionQuery(Guid.NewGuid(), "Question", GameStateContext: null, UserId: AskingUser, Viewer: PdfViewer.User(AskingUser)),
            TestContext.Current.CancellationToken);

        var ex = (await act.Should().ThrowAsync<GroundedSessionGenerationException>()).Which;
        ex.ErrorCode.Should().BeNull();
    }

    [Fact]
    public async Task Handle_WhenTheRetrievalFailed_TheAnswerSaysSo_AsOpposedToFindingNothing()
    {
        // #4751: a retrieval that stopped on an error and one that found nothing both leave no citation; a caller
        // that tells the user why there is no passage must be able to tell them apart.
        var failed = await BuildHandler(new List<ChunkCitation>(), llmAnswer: "answer", retrievalFailed: true)
            .Handle(
                new AskGroundedSessionQuery(Guid.NewGuid(), "Question", GameStateContext: null, UserId: Guid.Empty, Viewer: PdfViewer.PublicOnly),
                TestContext.Current.CancellationToken);
        var empty = await BuildHandler(new List<ChunkCitation>(), llmAnswer: "answer")
            .Handle(
                new AskGroundedSessionQuery(Guid.NewGuid(), "Question", GameStateContext: null, UserId: Guid.Empty, Viewer: PdfViewer.PublicOnly),
                TestContext.Current.CancellationToken);

        failed.RetrievalFailed.Should().BeTrue();
        failed.Citations.Should().BeEmpty();
        empty.RetrievalFailed.Should().BeFalse();
        empty.Citations.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WhenTheLeakGuardReplacedTheAnswer_TheAnswerSaysSo()
    {
        // #4751: GroundedAnswerService replaces the whole text with the copyright fallback message when the answer
        // copies a run of a Protected passage. The caller must be able to tell that text is not the answer it
        // asked for: the Arbitro was saving it as the verdict.
        var protectedCitation = new ChunkCitation(
            "doc-1", 4, 0.87f, "preview", CopyrightTier.Protected, IsPublic: false);

        var sanitized = await BuildHandler(new List<ChunkCitation> { protectedCitation }, llmAnswer: "copied words", leak: true)
            .Handle(
                new AskGroundedSessionQuery(Guid.NewGuid(), "Question", GameStateContext: null, UserId: Guid.Empty, Viewer: PdfViewer.PublicOnly),
                TestContext.Current.CancellationToken);
        var clean = await BuildHandler(new List<ChunkCitation> { protectedCitation }, llmAnswer: "own words")
            .Handle(
                new AskGroundedSessionQuery(Guid.NewGuid(), "Question", GameStateContext: null, UserId: Guid.Empty, Viewer: PdfViewer.PublicOnly),
                TestContext.Current.CancellationToken);

        sanitized.CopyrightSanitized.Should().BeTrue();
        sanitized.Answer.Should().Be("[copyright fallback]");
        clean.CopyrightSanitized.Should().BeFalse();
        clean.Answer.Should().Be("own words");
    }

    private static AskGroundedSessionQueryHandler BuildHandler(
        IReadOnlyList<ChunkCitation> citations,
        string? llmAnswer,
        bool llmSuccess = true,
        List<string>? retrievalQueries = null,
        List<string>? systemPrompts = null,
        IReadOnlyDictionary<string, string>? failureMetadata = null,
        bool retrievalFailed = false,
        bool leak = false)
    {
        var assembled = new AssembledPrompt(
            SystemPrompt: "You are a helpful board game tutor.",
            UserPrompt: "Context...\n\nQuestion",
            Citations: citations.ToList(),
            EstimatedTokens: 100,
            RetrievalFailed: retrievalFailed);

        var ragPrompt = new Mock<IRagPromptAssemblyService>();
        ragPrompt
            .Setup(r => r.AssemblePromptAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<GameState?>(),
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ChatThread?>(),
                It.IsAny<SharedUserTier?>(), It.IsAny<string>(), It.IsAny<PdfViewer>(), It.IsAny<CancellationToken>(),
                It.IsAny<IRagDebugEventCollector?>(), It.IsAny<RetrievalProfile?>(), It.IsAny<RetrievalPolicy?>()))
            .Callback<string, string, GameState?, string, Guid, ChatThread?, SharedUserTier?, string, PdfViewer, CancellationToken,
                IRagDebugEventCollector?, RetrievalProfile?, RetrievalPolicy?>(
                (_, _, _, question, _, _, _, _, _, _, _, _, _) => retrievalQueries?.Add(question))
            .ReturnsAsync(assembled);

        var tierResolver = new Mock<ICopyrightTierResolver>();
        tierResolver
            .Setup(r => r.ResolveAsync(It.IsAny<IReadOnlyList<ChunkCitation>>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(citations);

        var llm = new Mock<ILlmService>();
        llm
            .Setup(l => l.GenerateCompletionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, RequestSource, CancellationToken>((system, _, _, _) => systemPrompts?.Add(system))
            .ReturnsAsync(llmSuccess
                ? LlmCompletionResult.CreateSuccess(llmAnswer ?? "answer")
                : LlmCompletionResult.CreateFailure("llm down") with
                {
                    Metadata = failureMetadata ?? new Dictionary<string, string>(StringComparer.Ordinal),
                });

        var leakGuard = new Mock<ICopyrightLeakGuard>();
        leakGuard
            .Setup(g => g.ScanAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<ChunkCitation>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(leak
                ? new CopyrightLeakResult(HasLeak: true, Matches: new[] { new LeakMatch("doc-1", 4, 12, 0, "copied words") })
                : new CopyrightLeakResult(HasLeak: false, Matches: Array.Empty<LeakMatch>()));

        var fallbackProvider = new Mock<ICopyrightFallbackMessageProvider>();
        fallbackProvider.Setup(f => f.GetMessage(It.IsAny<string>())).Returns("[copyright fallback]");

        // #3490: the handler delegates finalize to the shared GroundedAnswerService — use the REAL
        // service (with mocked leak guard / fallback) so the finalize logic stays exercised end-to-end.
        var groundedAnswerService = new GroundedAnswerService(
            leakGuard.Object,
            fallbackProvider.Object,
            Options.Create(new CopyrightLeakGuardOptions()),
            Api.Tests.BoundedContexts.KnowledgeBase.Application.Services.CitedPageTrustTestDoubles.AllPagesBelieved(),
            NullLogger<GroundedAnswerService>.Instance);

        return new AskGroundedSessionQueryHandler(
            ragPrompt.Object,
            tierResolver.Object,
            llm.Object,
            groundedAnswerService);
    }
}
