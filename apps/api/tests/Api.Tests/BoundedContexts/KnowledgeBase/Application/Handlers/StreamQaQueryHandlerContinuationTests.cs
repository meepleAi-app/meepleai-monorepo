using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.Models;
using Api.Services;
using FluentAssertions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Handlers;

/// <summary>
/// #4389 sulla pipeline: quando una risposta riceve il gettone di «Continua», che cosa c'è dietro, e
/// da quale domanda parte la continuazione. Il gettone lo riscatta la rotta; qui arriva già
/// riscattato, come <see cref="AnswerContinuation"/>.
/// </summary>
public partial class StreamQaQueryHandlerTests
{
    private const string TruncatedQuestion = "How do I start the game?";

    private void TheModelCutsTheAnswerAfter(params string[] tokens) =>
        _llmServiceMock
            .Setup(x => x.GenerateAnswerStreamAsync(It.IsAny<LlmAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Returns(TruncatedStreamAsync(tokens));

    private static bool OffersAContinuation(IEnumerable<RagStreamingEvent> events) =>
        events.Any(e => e.Type == StreamingEventType.ContinuationAvailable);

    [Fact]
    public async Task ATruncatedAnswer_GetsAToken_BehindWhichAreTheAskerTheGameTheThreadTheQuestionAndTheText()
    {
        var gameId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var query = new StreamQaQuery(gameId.ToString(), TruncatedQuestion, TestUserId, "User", ThreadId: threadId);
        SetupHappyPathMocks(query.GameId, query.Query);
        TheModelCutsTheAnswerAfter("First", " you shuffle");

        var events = await CollectEventsAsync(query);

        var offered = events.Single(e => e.Type == StreamingEventType.ContinuationAvailable)
            .Data.Should().BeOfType<StreamingContinuation>().Which;
        offered.Reason.Should().Be("max_tokens_reached");
        var issued = _continuations.Issued.Should().ContainSingle().Subject;
        offered.ContinuationToken.Should().Be(issued.Token, "the client receives the id, the content stays on the server");
        issued.Grant.Should().Be(new ContinuationGrant(TestUserId, gameId, threadId, TruncatedQuestion, "First you shuffle"));
    }

    [Fact]
    public async Task AnAnswerThatEnds_GetsNoToken()
    {
        var gameId = Guid.NewGuid().ToString();
        var query = new StreamQaQuery(gameId, TruncatedQuestion, TestUserId, "User");
        SetupHappyPathMocks(gameId, query.Query);

        var events = await CollectEventsAsync(query);

        OffersAContinuation(events).Should().BeFalse();
        _continuations.Issued.Should().BeEmpty();
    }

    [Fact]
    public async Task ATruncatedAnswerWithNoText_GetsNoToken()
    {
        var gameId = Guid.NewGuid().ToString();
        var query = new StreamQaQuery(gameId, TruncatedQuestion, TestUserId, "User");
        SetupHappyPathMocks(gameId, query.Query);
        TheModelCutsTheAnswerAfter(" ");

        var events = await CollectEventsAsync(query);

        OffersAContinuation(events).Should().BeFalse("there is nothing to continue");
        _continuations.Issued.Should().BeEmpty();
    }

    [Fact]
    public async Task AContinuationCutShortAgain_GetsNoToken()
    {
        var gameId = Guid.NewGuid().ToString();
        var query = new StreamQaQuery(gameId, string.Empty, TestUserId, "User",
            ResponseStyle: "continuation", Continuation: new AnswerContinuation(TruncatedQuestion, "First you"));
        SetupHappyPathMocks(gameId, TruncatedQuestion);
        TheModelCutsTheAnswerAfter(" shuffle");

        var events = await CollectEventsAsync(query);

        events.Should().Contain(e => e.Type == StreamingEventType.Complete);
        OffersAContinuation(events).Should().BeFalse("one continuation per answer: a chain would be generation without limit");
        _continuations.Issued.Should().BeEmpty();
    }

    [Fact]
    public async Task WhenTheTokenCannotBeSaved_TheAnswerGoesOutWhole_WithoutContinuation()
    {
        var gameId = Guid.NewGuid().ToString();
        var query = new StreamQaQuery(gameId, TruncatedQuestion, TestUserId, "User");
        SetupHappyPathMocks(gameId, query.Query);
        TheModelCutsTheAnswerAfter("First", " you shuffle");
        _continuations.Unavailable = true;

        var events = await CollectEventsAsync(query);

        TokensOf(events).Should().Equal("First", " you shuffle");
        events.Should().Contain(e => e.Type == StreamingEventType.Complete);
        events.Should().NotContain(e => e.Type == StreamingEventType.Error, "losing «Continue» does not lose the answer");
        OffersAContinuation(events).Should().BeFalse("a «Continue» that would fail on use is not offered");
    }

    /// <summary>
    /// La continuazione risponde alla domanda della risposta tagliata: è quella che decide la lingua,
    /// che arriva al recupero e che il prompt porta come domanda. Prima arrivava una domanda vuota: la
    /// lingua la decideva l'interfaccia e il recupero cercava «». (Qui la fusione dà un passaggio solo
    /// e il reranker non è chiamato: che riceva la domanda lo dice il test HTTP.)
    /// </summary>
    [Fact]
    public async Task AContinuation_IsAnsweredForTheOriginalQuestion()
    {
        var gameId = Guid.NewGuid().ToString();
        var query = new StreamQaQuery(gameId, string.Empty, TestUserId, "User",
            ResponseStyle: "continuation", Continuation: new AnswerContinuation(TruncatedQuestion, "First you"));
        SetupHappyPathMocks(gameId, TruncatedQuestion);

        var events = await CollectEventsAsync(query);

        events.Should().NotContain(e => e.Type == StreamingEventType.Error);
        _languageDetectionMock.Verify(x => x.Detect(TruncatedQuestion, It.IsAny<string?>()), Times.AtLeastOnce);
        _keywordSearchServiceMock.Verify(
            x => x.SearchAsync(TruncatedQuestion, It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<List<string>?>(), It.IsAny<string>(), It.IsAny<double>(), It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
        var request = _llmServiceMock.Invocations
            .Where(i => i.Method.Name == nameof(ILlmService.GenerateAnswerStreamAsync))
            .Select(i => (LlmAnswerRequest)i.Arguments[0])
            .Should().ContainSingle().Subject;
        request.UserPrompt.Should().Contain($"QUESTION:\n{TruncatedQuestion}")
            .And.Contain("PREVIOUS PARTIAL ANSWER (continue from here):\nFirst you");
    }
}
