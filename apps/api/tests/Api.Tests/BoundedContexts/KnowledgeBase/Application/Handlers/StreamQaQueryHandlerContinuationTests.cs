using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Infrastructure.Entities;
using Api.Middleware.Exceptions;
using Api.Models;
using Api.Services;
using Api.SharedKernel.Domain.ValueObjects;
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

    // #5245: a truncated answer went into the shared cache, and from there it reached the next asker cut in
    // half and without «Continua», for 24 hours. It is not cached; an answer that ends still is.

    [Fact]
    public async Task ATruncatedAnswer_IsNotCached()
    {
        var gameId = Guid.NewGuid().ToString();
        var query = new StreamQaQuery(gameId, TruncatedQuestion, TestUserId, "User");
        SetupHappyPathMocks(gameId, query.Query);
        TheModelCutsTheAnswerAfter("First", " you shuffle");

        var events = await CollectEventsAsync(query);

        OffersAContinuation(events).Should().BeTrue();
        _cacheMock.Verify(
            x => x.SetAsync(It.IsAny<string>(), It.IsAny<QaResponse>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "the next asker would get the first half, with no «Continua»");
    }

    [Fact]
    public async Task AnAnswerThatEnds_IsCached()
    {
        var gameId = Guid.NewGuid().ToString();
        var query = new StreamQaQuery(gameId, TruncatedQuestion, TestUserId, "User");
        SetupHappyPathMocks(gameId, query.Query);

        await CollectEventsAsync(query);

        _cacheMock.Verify(
            x => x.SetAsync(It.IsAny<string>(), It.IsAny<QaResponse>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Once);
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
            x => x.SearchAsync(TruncatedQuestion, It.IsAny<Guid>(), It.IsAny<PdfViewer>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<List<string>?>(), It.IsAny<string>(), It.IsAny<double>(), It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
        var request = _llmServiceMock.Invocations
            .Where(i => i.Method.Name == nameof(ILlmService.GenerateAnswerStreamAsync))
            .Select(i => (LlmAnswerRequest)i.Arguments[0])
            .Should().ContainSingle().Subject;
        request.UserPrompt.Should().Contain($"QUESTION:\n{TruncatedQuestion}")
            .And.Contain("PREVIOUS PARTIAL ANSWER (continue from here):\nFirst you");
    }

    // ─── #4389, fase 3: la continuazione non consuma la quota ───────────────────
    //
    // Per l'utente è una risposta sola, tagliata da noi: la domanda che continua è già stata contata.
    // Il verso opposto, una domanda normale che conta dal modello e dalla cache, lo fissano
    // Handle_AnAnswerFromTheModel_IsCountedOnce_BeforeCompleteIsSent e Handle_AnAnswerFromTheCache_IsCountedToo.

    private static StreamQaQuery AContinuationOf(string gameId) =>
        new(gameId, string.Empty, TestUserId, "User",
            ResponseStyle: "continuation", Continuation: new AnswerContinuation(TruncatedQuestion, "First you"));

    [Fact]
    public async Task AContinuationFromTheModel_IsNotCounted()
    {
        var gameId = Guid.NewGuid().ToString();
        SetupHappyPathMocks(gameId, TruncatedQuestion);
        var tiers = APlanWith(used: 2, max: 3);

        var events = await EventsOfAsync(HandlerOnThePlan(tiers), AContinuationOf(gameId));

        events.Should().Contain(e => e.Type == StreamingEventType.Token, "the model wrote the second half");
        events.Should().Contain(e => e.Type == StreamingEventType.Complete);
        NothingWasCounted(tiers);
    }

    /// <summary>
    /// #5247: a continuation does not go through the cache, neither to read nor to write. Its sequel is joined to the
    /// text already shown (the unfinished line replaced), and one served from the cache would lose the replacement.
    /// It was, until then, the case where a cached second half was not counted; it is still not counted.
    /// </summary>
    [Fact]
    public async Task AContinuation_IsNotServedFromTheCache_NorCached_NorCounted()
    {
        var gameId = Guid.NewGuid().ToString();
        SetupHappyPathMocks(gameId, TruncatedQuestion);
        _cacheMock
            .Setup(x => x.GetAsync<QaResponse>(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QaResponse(
                answer: "shuffle the deck.",
                snippets: new List<Snippet> { new("Cached snippet", "PDF:123", 1, 0, 0.9f) },
                promptTokens: 50,
                completionTokens: 20,
                totalTokens: 70,
                confidence: 0.85,
                metadata: null));
        var tiers = APlanWith(used: 2, max: 3);

        var events = await EventsOfAsync(HandlerOnThePlan(tiers), AContinuationOf(gameId));

        events.Should().Contain(e => e.Type == StreamingEventType.Complete);
        _llmServiceMock.Verify(
            x => x.GenerateAnswerStreamAsync(It.IsAny<LlmAnswerRequest>(), It.IsAny<CancellationToken>()), Times.Once,
            "the second half comes from the model");
        _cacheMock.Verify(x => x.GetAsync<QaResponse>(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _cacheMock.Verify(
            x => x.SetAsync(It.IsAny<string>(), It.IsAny<QaResponse>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
        NothingWasCounted(tiers);
    }

    [Fact]
    public async Task AContinuationThatRewritesTheUnfinishedLine_AsksToReplaceIt_BeforeTheFirstToken()
    {
        // #5247: the model writes the unfinished line again, as the prompt asks; the client replaces it whole.
        var gameId = Guid.NewGuid().ToString();
        SetupHappyPathMocks(gameId, TruncatedQuestion);
        _llmServiceMock
            .Setup(x => x.GenerateAnswerStreamAsync(It.IsAny<LlmAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Returns(StreamTokensAsync(["- **10", " punti**", " per ogni colore."]));
        var query = new StreamQaQuery(gameId, string.Empty, TestUserId, "User",
            ResponseStyle: "continuation",
            Continuation: new AnswerContinuation(TruncatedQuestion, "Punteggio finale:\n- **10 punti"));

        var events = await CollectEventsAsync(query);

        var firstReplace = events.FindIndex(e => e.Type == StreamingEventType.ContinuationReplace);
        firstReplace.Should().BeGreaterThanOrEqualTo(0);
        firstReplace.Should().BeLessThan(events.FindIndex(e => e.Type == StreamingEventType.Token));
        events[firstReplace].Data.Should().Be(new StreamingContinuationReplace("- **10 punti"));
        string.Concat(events.Where(e => e.Type == StreamingEventType.Token).Select(e => ((StreamingToken)e.Data!).token))
            .Should().Be("- **10 punti** per ogni colore.");
    }

    /// <summary>
    /// La quota finita non ferma la continuazione: resta soggetta al possesso, al tetto globale del
    /// gateway e al limite delle risposte aperte (#4388), non al piano.
    /// </summary>
    [Fact]
    public async Task AContinuation_GoesOn_WhenThePlanIsUsedUp()
    {
        var gameId = Guid.NewGuid().ToString();
        SetupHappyPathMocks(gameId, TruncatedQuestion);
        var tiers = APlanWith(used: 3, max: 3);

        var events = await EventsOfAsync(HandlerOnThePlan(tiers), AContinuationOf(gameId));

        events.Should().NotContain(e => e.Type == StreamingEventType.Error);
        events.Should().Contain(e => e.Type == StreamingEventType.Token);
        events.Should().Contain(e => e.Type == StreamingEventType.Complete);
        _llmServiceMock.Verify(
            x => x.GenerateAnswerStreamAsync(It.IsAny<LlmAnswerRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>Il salto è della quota, non dell'accesso: chi non può più interrogare il gioco non continua.</summary>
    [Fact]
    public async Task AContinuation_IsStillRefused_WithoutAccessToTheGame()
    {
        var gameId = Guid.NewGuid();
        var denied = new Mock<IRagAccessService>();
        denied
            .Setup(s => s.CanAccessRagAsync(TestUserId, gameId, It.IsAny<UserRole>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var handler = CreateHandlerWith(denied.Object, tiers: APlanWith(used: 0, max: 3).Object);

        var act = async () => await EventsOfAsync(handler, AContinuationOf(gameId.ToString()));

        await act.Should().ThrowAsync<RagOwnershipRequiredException>();
        _llmServiceMock.Verify(
            x => x.GenerateAnswerStreamAsync(It.IsAny<LlmAnswerRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ─── #5367: «Continua» prolunga la risposta salvata ─────────────────────────
    //
    // Il gettone nomina il thread e il messaggio della risposta tagliata, se si è salvata: è lì che la continuazione
    // scrive la risposta intera. Il client non sceglie il messaggio.

    [Fact]
    public async Task Handle_ATruncatedAnswerSavedInTheThread_IssuesAGrantWithItsMessageId()
    {
        var gameId = Guid.NewGuid();
        var threadId = AnEmptyThreadOfTheAsker(gameId);
        var query = new StreamQaQuery(gameId.ToString(), TruncatedQuestion, TestUserId, "User", ThreadId: threadId);
        SetupHappyPathMocks(query.GameId, query.Query);
        TheModelCutsTheAnswerAfter("First", " you shuffle");
        _answerRecorder.NextAnswerId = AnswerId;

        var events = await CollectEventsAsync(query);

        CompleteOf(events).AnswerMessageId.Should().Be(AnswerId, "the truncated answer was saved");
        var issued = _continuations.Issued.Should().ContainSingle().Subject;
        issued.Grant.AnswerMessageId.Should().Be(AnswerId, "the continuation extends the message the answer was saved in");
        issued.Grant.ThreadId.Should().Be(threadId);
        issued.Grant.Should().Be(
            new ContinuationGrant(TestUserId, gameId, threadId, TruncatedQuestion, "First you shuffle", AnswerId));
    }

    [Fact]
    public async Task Handle_AContinuationOfASavedAnswer_RecordsTheWholeAnswerInTheSameMessage()
    {
        var gameId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var query = new StreamQaQuery(gameId.ToString(), string.Empty, TestUserId, "User",
            ResponseStyle: "continuation",
            Continuation: new AnswerContinuation(TruncatedQuestion, "First you", threadId, AnswerId));
        SetupHappyPathMocks(query.GameId, TruncatedQuestion);
        SetupLlmStreamingMock([" shuffle the deck."]);

        var events = await CollectEventsAsync(query);

        var continued = _answerRecorder.Continuations.Should().ContainSingle().Subject;
        continued.AnswerMessageId.Should().Be(AnswerId);
        continued.WholeAnswer.Should().Be("First you shuffle the deck.", "the message keeps the whole answer, as on screen");
        continued.ThreadId.Should().Be(threadId, "the thread comes from the token, not from the client");
        continued.UserId.Should().Be(TestUserId);
        continued.GameId.Should().Be(gameId);
        _answerRecorder.Answers.Should().BeEmpty("a continuation adds no exchange: it extends the answer it continues");
        CompleteOf(events).AnswerMessageId.Should().Be(AnswerId, "the client keeps rating the same message");
    }

    /// <summary>
    /// Il client ferma il seguito e lo stream del modello finisce senza lanciare: nessuno lo legge più, e il messaggio
    /// salvato tiene il testo che aveva. Se la continuazione lo riscrivesse con la sola metà che il client ha ricevuto
    /// prima di «Ferma», la risposta salvata perderebbe ciò che il client aveva già a schermo.
    /// </summary>
    [Fact]
    public async Task Handle_AContinuationStoppedByTheClient_DoesNotOverwriteTheSavedAnswer()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(gameId.ToString(), string.Empty, TestUserId, "User",
            ResponseStyle: "continuation",
            Continuation: new AnswerContinuation(TruncatedQuestion, "First you", Guid.NewGuid(), AnswerId));
        SetupHappyPathMocks(query.GameId, TruncatedQuestion);
        using var clientGone = new CancellationTokenSource();
        _llmServiceMock
            .Setup(x => x.GenerateAnswerStreamAsync(It.IsAny<LlmAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Returns(StreamThatEndsWhenTheClientLeavesAsync(clientGone));
        var events = new List<RagStreamingEvent>();

        await foreach (var evt in _handler.Handle(query, clientGone.Token))
        {
            events.Add(evt);
        }

        clientGone.IsCancellationRequested.Should().BeTrue("the test makes sense only if the client left");
        events.Should().Contain(
            e => e.Type == StreamingEventType.Complete,
            "the stream ended with no fault, so the pipeline reached the point where it decides whether to save");
        _answerRecorder.Continuations.Should().BeEmpty("the saved answer is not overwritten by a sequel nobody read to the end");
    }

    /// <summary>
    /// La lettura dei riferimenti fallisce dopo l'ultimo token del seguito: la continuazione si salva lo stesso, con
    /// il testo intero e nessun riferimento nuovo, e il Complete porta il messaggio del gettone. L'errore nel log
    /// nomina il thread dove si salva, quello del gettone, non il <c>chatId</c> del client.
    /// </summary>
    [Fact]
    public async Task Handle_AContinuation_WhenTheReferencesCannotBeRead_RecordsTheWholeAnswerWithoutNewReferences()
    {
        var gameId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var clientChatId = AnEmptyThreadOfTheAsker(gameId);
        var query = new StreamQaQuery(gameId.ToString(), string.Empty, TestUserId, "User",
            ThreadId: clientChatId,
            ResponseStyle: "continuation",
            Continuation: new AnswerContinuation(TruncatedQuestion, "First you", threadId, AnswerId));
        SetupHappyPathMocks(query.GameId, TruncatedQuestion);
        SetupLlmStreamingMock([" shuffle the deck."]);
        var outage = ThePdfsCannotBeRead();

        var events = await CollectEventsAsync(query);

        _pdfDocumentRepositoryMock.Verify(
            r => r.FindIdsVisibleToAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<PdfViewer>(), It.IsAny<CancellationToken>()),
            Times.Once,
            "the passage names a PDF, so the read that fails is tried");
        events.Should().NotContain(
            e => e.Type == StreamingEventType.Error,
            "a fault after the tokens would take off the screen a sequel already read");
        var continued = _answerRecorder.Continuations.Should().ContainSingle().Subject;
        continued.AnswerMessageId.Should().Be(AnswerId);
        continued.ThreadId.Should().Be(threadId);
        continued.WholeAnswer.Should().Be("First you shuffle the deck.", "the message keeps the whole answer, as on screen");
        continued.References.Should().BeEmpty("the sequel's own references could not be read");
        var complete = CompleteOf(events);
        complete.AnswerMessageId.Should().Be(AnswerId, "the client keeps rating the same message");
        complete.References.Should().NotBeNull().And.BeEmpty();
        TheOutageWasLoggedOnce(outage, query.GameId, threadId.ToString());
        TheOutageNeverNamed(clientChatId.ToString());
    }

    [Fact]
    public async Task Handle_AContinuationWithoutASavedAnswer_RecordsNothing()
    {
        // The answer was cut in a thread, but not saved there (a thread that did not take it, a failed save): the
        // token names the thread and no message.
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(gameId.ToString(), string.Empty, TestUserId, "User",
            ResponseStyle: "continuation",
            Continuation: new AnswerContinuation(TruncatedQuestion, "First you", Guid.NewGuid(), AnswerMessageId: null));
        SetupHappyPathMocks(query.GameId, TruncatedQuestion);
        SetupLlmStreamingMock([" shuffle the deck."]);

        var events = await CollectEventsAsync(query);

        string.Concat(TokensOf(events)).Should().Be(" shuffle the deck.", "the continuation goes out all the same");
        _answerRecorder.Continuations.Should().BeEmpty("there is no saved answer to extend");
        _answerRecorder.Answers.Should().BeEmpty();
        CompleteOf(events).AnswerMessageId.Should().BeNull();
    }

    // ─── #5399: cronologia e intento vengono dal thread del gettone ─────────────
    //
    // La continuazione nasce dal contesto della risposta che prolunga: il thread del gettone, letto fino alla domanda di
    // quella risposta. Il chatId della richiesta non conta, come per il salvataggio.

    /// <summary>
    /// A thread of the asker on the game, on <paramref name="intent"/>, that the repository returns and whose history
    /// joins the prompt as «History of the <paramref name="intent"/> thread».
    /// </summary>
    private ChatThread AThreadOfTheAskerOn(string gameId, string intent)
    {
        var thread = CreateChatThread(Guid.NewGuid(), gameId, messageCount: 1);
        thread.SwitchAgent(intent);
        _chatThreadRepositoryMock
            .Setup(r => r.GetByIdAsync(thread.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(thread);
        _chatContextServiceMock.Setup(x => x.ShouldIncludeChatHistory(thread)).Returns(true);
        _chatContextServiceMock
            .Setup(x => x.BuildChatHistoryContext(thread, It.IsAny<Guid?>()))
            .Returns($"History of the {intent} thread");
        _chatContextServiceMock
            .Setup(x => x.EnrichPromptWithHistory(It.IsAny<string>(), It.IsAny<string>()))
            .Returns<string, string>((prompt, history) => $"{history}\n{prompt}");
        return thread;
    }

    /// <summary>The request of the one model call the test made.</summary>
    private LlmAnswerRequest TheOneModelRequest() =>
        _llmServiceMock.Invocations
            .Where(i => i.Method.Name == nameof(ILlmService.GenerateAnswerStreamAsync))
            .Select(i => (LlmAnswerRequest)i.Arguments[0])
            .Should().ContainSingle("the question went all the way to the model").Subject;

    [Fact]
    public async Task Handle_AContinuation_TakesHistoryAndIntentFromTheThreadOfTheToken_NotFromTheChatId()
    {
        var gameId = Guid.NewGuid().ToString();
        var tutor = AThreadOfTheAskerOn(gameId, "tutor");
        var secca = AThreadOfTheAskerOn(gameId, "secca");
        var query = new StreamQaQuery(gameId, string.Empty, TestUserId, "User",
            ThreadId: secca.Id,
            ResponseStyle: "continuation",
            Continuation: new AnswerContinuation(TruncatedQuestion, "First you", tutor.Id, AnswerId));
        SetupHappyPathMocks(gameId, TruncatedQuestion);

        await CollectEventsAsync(query);

        var request = TheOneModelRequest();
        request.SystemPrompt.Should().Contain(AnswerIntent.DefaultInstructionFor("tutor")!)
            .And.NotContain(AnswerIntent.DefaultInstructionFor("secca")!);
        request.UserPrompt.Should().Contain("History of the tutor thread")
            .And.NotContain("History of the secca thread");
        _chatContextServiceMock.Verify(
            x => x.BuildChatHistoryContext(tutor, AnswerId), Times.Once,
            "the history stops before the question of the answer being continued");
        _chatThreadRepositoryMock.Verify(
            r => r.GetByIdAsync(secca.Id, It.IsAny<CancellationToken>()), Times.Never,
            "the thread of the chatId is not read");
    }

    /// <summary>
    /// #5399: the thread of the token is the <c>chatId</c> the client sent for the first half, which nobody checked when
    /// the token was issued. Now history and intent are read from it, so it goes through the same rule as the thread of
    /// a question: a thread of another user, or of another game, gives neither.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Handle_AContinuationWhoseTokenNamesAThreadNotOfTheAskerOnTheGame_HasNoHistoryNorItsIntent(
        bool ofAnotherUser, bool onAnotherGame)
    {
        var gameId = Guid.NewGuid().ToString();
        var foreign = CreateChatThread(
            Guid.NewGuid(),
            onAnotherGame ? Guid.NewGuid().ToString() : gameId,
            messageCount: 1,
            ownerId: ofAnotherUser ? Guid.NewGuid() : null,
            agentType: "tutor");
        _chatThreadRepositoryMock
            .Setup(r => r.GetByIdAsync(foreign.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(foreign);
        _chatContextServiceMock.Setup(x => x.ShouldIncludeChatHistory(foreign)).Returns(true);
        _chatContextServiceMock
            .Setup(x => x.BuildChatHistoryContext(foreign, It.IsAny<Guid?>()))
            .Returns("Someone else's conversation");
        var query = new StreamQaQuery(gameId, string.Empty, TestUserId, "User",
            ResponseStyle: "continuation",
            Continuation: new AnswerContinuation(TruncatedQuestion, "First you", foreign.Id, AnswerId));
        SetupHappyPathMocks(gameId, TruncatedQuestion);

        await CollectEventsAsync(query);

        var request = TheOneModelRequest();
        request.UserPrompt.Should().NotContain("Someone else's conversation");
        request.SystemPrompt.Should().NotContain(AnswerIntent.DefaultInstructionFor("tutor")!);
        _chatContextServiceMock.Verify(
            x => x.BuildChatHistoryContext(It.IsAny<ChatThread>(), It.IsAny<Guid?>()), Times.Never);
        // The thread was looked up: without it the «never» above would hold also if the token's thread were not read.
        _chatThreadRepositoryMock.Verify(
            r => r.GetByIdAsync(foreign.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_AContinuationWithoutAThreadInTheToken_HasNoHistory_EvenWithAChatId()
    {
        // The first half was asked outside a thread: no history and the intent auto. So is the second half.
        var gameId = Guid.NewGuid().ToString();
        var secca = AThreadOfTheAskerOn(gameId, "secca");
        var query = new StreamQaQuery(gameId, string.Empty, TestUserId, "User",
            ThreadId: secca.Id,
            ResponseStyle: "continuation",
            Continuation: new AnswerContinuation(TruncatedQuestion, "First you", ThreadId: null, AnswerMessageId: null));
        SetupHappyPathMocks(gameId, TruncatedQuestion);

        await CollectEventsAsync(query);

        var request = TheOneModelRequest();
        request.SystemPrompt.Should().NotContain(AnswerIntent.DefaultInstructionFor("secca")!)
            .And.NotContain(AnswerIntent.DefaultInstructionFor("tutor")!);
        request.UserPrompt.Should().NotContain("History of the secca thread")
            .And.Contain("PREVIOUS PARTIAL ANSWER (continue from here):\nFirst you");
        _chatThreadRepositoryMock.Verify(
            r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "the token names no thread, and the chatId does not count");
    }
}
