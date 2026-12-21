using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Infrastructure.Persistence;
using Api.Models;
using Api.Services;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.BoundedContexts.DocumentProcessing.TestHelpers;
using Api.Tests.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Handlers;

/// <summary>
/// #5367 (D1, D2, D3) sulla pipeline: quando la risposta della chat del gioco va salvata nel thread, con quali
/// riferimenti, e che cosa ne porta il Complete. Il registro è il doppio <see cref="RecordingChatAnswerRecorder"/>: se
/// il thread può ricevere lo scambio (di chi chiede, sullo stesso gioco, aperto) lo decide il registro vero, provato a
/// parte. Qui si prova quando la pipeline glielo chiede, e con che cosa.
/// </summary>
public partial class StreamQaQueryHandlerTests
{
    private static readonly Guid AnswerId = Guid.Parse("5367a6a6-0000-4000-8000-000000000001");

    private static readonly string[] AnswerWithContextTokens = ["Answer", " with", " context"];

    [Fact]
    public async Task Handle_InTheAskersThread_RecordsQuestionAndAnswer()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        SetupHappyPathMocks(query.GameId, query.Query);
        TheProfileIsTheSeeds();
        TheAskerCanReadEveryPdf();
        var askedAt = _fakeTimeProvider.GetUtcNow().UtcDateTime;
        _llmServiceMock
            .Setup(x => x.GenerateAnswerStreamAsync(It.IsAny<LlmAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Returns(AnAnswerThatTakesAsync(TimeSpan.FromSeconds(7), AnswerWithContextTokens));
        _answerRecorder.NextAnswerId = AnswerId;

        var events = await CollectEventsAsync(query);

        var recorded = _answerRecorder.Answers.Should().ContainSingle().Subject;
        recorded.ThreadId.Should().Be(query.ThreadId!.Value);
        recorded.UserId.Should().Be(TestUserId);
        recorded.GameId.Should().Be(gameId);
        recorded.Question.Should().Be(query.Query);
        recorded.Answer.Should().Be("Answer with context");
        recorded.AskedAt.Should().Be(askedAt, "the question is dated when it was asked, not when its answer ended");
        recorded.AnsweredAt.Should().Be(askedAt.AddSeconds(7));
        recorded.ProfileVersionId.Should().Be(AnswerPipelineTestDoubles.SeedVersionId);
        recorded.Language.Should().Be("en");
        var cited = Guid.Parse(FirstCitation(events).source["PDF:".Length..]);
        recorded.References.Should().Equal(new AnswerReference(cited, 1));

        var complete = CompleteOf(events);
        complete.AnswerMessageId.Should().Be(AnswerId);
        complete.References.Should().Equal(new StreamingAnswerReference(cited, 1));
    }

    [Fact]
    public async Task Handle_WithoutAThread_RecordsNothing_AndCompleteHasNoMessageId()
    {
        var gameId = Guid.NewGuid().ToString();
        var query = new StreamQaQuery(gameId, "How do I win?", TestUserId, "User");
        SetupHappyPathMocks(gameId, query.Query);
        _answerRecorder.NextAnswerId = AnswerId;

        var events = await CollectEventsAsync(query);

        _answerRecorder.Answers.Should().BeEmpty();
        var complete = CompleteOf(events);
        complete.AnswerMessageId.Should().BeNull();
        complete.References.Should().NotBeNull("the game chat says where in the manual an answer comes from, saved or not");
    }

    [Fact]
    public async Task Handle_WhenTheGatewayRefuses_RecordsNothing()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        SetupHappyPathMocks(query.GameId, query.Query);
        _llmServiceMock
            .Setup(x => x.GenerateAnswerStreamAsync(It.IsAny<LlmAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Returns(RefusedStreamAsync());
        _answerRecorder.NextAnswerId = AnswerId;

        var events = await CollectEventsAsync(query);

        events[^1].Data.Should().BeOfType<StreamingError>().Which.errorCode.Should().Be("AI_BUDGET_DAILY_EXHAUSTED");
        _answerRecorder.Answers.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WhenNothingIsFound_RecordsNothing()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        _cacheMock
            .Setup(x => x.GetAsync<QaResponse>(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QaResponse?)null);
        _embeddingServiceMock
            .Setup(x => x.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<EmbeddingPurpose>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmbeddingResult { Success = true, Embeddings = new List<float[]> { new[] { 0.1f, 0.2f } } });
        _keywordSearchServiceMock
            .Setup(x => x.SearchAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<PdfViewer>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<List<string>?>(), It.IsAny<string>(), It.IsAny<double>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<KeywordSearchResult>());
        _answerRecorder.NextAnswerId = AnswerId;

        var events = await CollectEventsAsync(query);

        events[^1].Data.Should().BeOfType<StreamingError>().Which.errorCode.Should().Be("NO_RESULTS");
        _answerRecorder.Answers.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WhenTheQuotaIsUsedUp_RecordsNothing()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        SetupHappyPathMocks(query.GameId, query.Query);
        _answerRecorder.NextAnswerId = AnswerId;

        var events = await EventsOfAsync(HandlerOnThePlan(APlanWith(used: 3, max: 3)), query);

        events.Should().ContainSingle().Which.Data.Should().BeOfType<StreamingError>()
            .Which.errorCode.Should().Be(AnswerQuota.StreamErrorCode);
        _answerRecorder.Answers.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WhenTheClientGoesAwayMidAnswer_RecordsNothing()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        SetupHappyPathMocks(query.GameId, query.Query);
        _answerRecorder.NextAnswerId = AnswerId;

        var tokensRead = await ReadUntilTheClientLeavesAsync(query, leaveAtToken: 1);

        tokensRead.Should().Be(1);
        _answerRecorder.Answers.Should().BeEmpty("«Ferma» saves nothing: the question goes back to the field");
    }

    /// <summary>
    /// Il client se n'è andato e lo stream del modello finisce senza lanciare: nessuno sta più leggendo, e lo scambio
    /// che il client ha tolto dallo schermo non si salva. Qui è la guardia dell'annullamento di
    /// <c>RecordInThreadAsync</c> a decidere: il ciclo del modello non lancia, e la pipeline arriva al Complete.
    /// </summary>
    [Fact]
    public async Task Handle_WhenTheClientGoesAwayAndTheStreamJustEnds_RecordsNothing()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        SetupHappyPathMocks(query.GameId, query.Query);
        using var clientGone = new CancellationTokenSource();
        _llmServiceMock
            .Setup(x => x.GenerateAnswerStreamAsync(It.IsAny<LlmAnswerRequest>(), It.IsAny<CancellationToken>()))
            .Returns(StreamThatEndsWhenTheClientLeavesAsync(clientGone));
        _answerRecorder.NextAnswerId = AnswerId;
        var events = new List<RagStreamingEvent>();

        await foreach (var evt in _handler.Handle(query, clientGone.Token))
        {
            events.Add(evt);
        }

        clientGone.IsCancellationRequested.Should().BeTrue("the test makes sense only if the client left");
        events.Should().Contain(
            e => e.Type == StreamingEventType.Complete,
            "the stream ended with no fault, so the pipeline reached the point where it decides whether to save");
        _answerRecorder.Answers.Should().BeEmpty("«Ferma» saves nothing, even when the model's stream ends without a fault");
    }

    [Fact]
    public async Task Handle_ACachedAnswerStoppedAtItsLastWord_IsNotRecorded()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        TheCacheHas("A cached answer.", new Snippet("Cached snippet", $"PDF:{Guid.NewGuid()}", 1, 0, 0.9f));
        TheAskerCanReadEveryPdf();
        _answerRecorder.NextAnswerId = AnswerId;

        // Dalla cache la quota si conta anche così: la risposta è stata letta tutta. Ma il client è andato via, e
        // lo scambio che ha tolto dallo schermo non si salva.
        var tokensRead = await ReadUntilTheClientLeavesAsync(query, leaveAtToken: 3);

        tokensRead.Should().Be(3, "the test is about the last word of the cached answer");
        _answerRecorder.Answers.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ACachedAnswer_IsRecorded_WithTheFirstThreePassages()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        var rulebook = Guid.NewGuid();
        var appendix = Guid.NewGuid();
        TheCacheHas(
            "A cached answer.",
            new Snippet("one", $"PDF:{rulebook}", 4, 0, 0.9f),
            new Snippet("two", $"PDF:{rulebook}", 4, 0, 0.8f),
            new Snippet("three", $"PDF:{appendix}", 9, 0, 0.7f),
            new Snippet("four", $"PDF:{rulebook}", 12, 0, 0.6f));
        TheAskerCanReadEveryPdf();
        _answerRecorder.NextAnswerId = AnswerId;

        var events = await CollectEventsAsync(query);

        StatesOf(events).Should().Contain("Retrieved from cache");
        var recorded = _answerRecorder.Answers.Should().ContainSingle().Subject;
        recorded.Question.Should().Be(query.Query);
        recorded.Answer.Should().Be("A cached answer.");
        recorded.References.Should().Equal(
            new AnswerReference(rulebook, 4), new AnswerReference(appendix, 9), new AnswerReference(rulebook, 12));
        var complete = CompleteOf(events);
        complete.AnswerMessageId.Should().Be(AnswerId);
        complete.References.Should().Equal(
            new StreamingAnswerReference(rulebook, 4),
            new StreamingAnswerReference(appendix, 9),
            new StreamingAnswerReference(rulebook, 12));
    }

    [Fact]
    public async Task Handle_ARefusal_IsRecorded_WithoutReferences()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        SetupHappyPathMocks(query.GameId, query.Query);
        SetupLlmStreamingMock([RulebookRefusal.TextFor("en")]);
        TheAskerCanReadEveryPdf();
        _answerRecorder.NextAnswerId = AnswerId;

        var events = await CollectEventsAsync(query);

        var recorded = _answerRecorder.Answers.Should().ContainSingle("a refusal is an answer: it is saved").Subject;
        recorded.Answer.Should().Be(RulebookRefusal.TextFor("en"));
        recorded.References.Should().BeEmpty("a refusal does not say where in the manual, there is nothing there");
        var complete = CompleteOf(events);
        complete.AnswerMessageId.Should().Be(AnswerId);
        complete.References.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_References_LeaveOutPdfsTheAskerCannotRead()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        SetupHappyPathMocks(query.GameId, query.Query);
        var stranger = Guid.NewGuid();
        ThePdfsAre(id => new PdfDocumentBuilder().WithId(id).WithUploadedBy(stranger).Build());
        _answerRecorder.NextAnswerId = AnswerId;

        var events = await CollectEventsAsync(query);

        _pdfDocumentRepositoryMock.Verify(
            r => r.FindIdsVisibleToAsync(
                It.IsAny<IEnumerable<Guid>>(), It.Is<PdfViewer>(v => v.UserId == TestUserId), It.IsAny<CancellationToken>()),
            Times.AtLeastOnce,
            "the passage names a PDF, and whether the asker reads it is asked");
        _answerRecorder.Answers.Should().ContainSingle().Which.References.Should().BeEmpty(
            "another user's PDF that is not public is not the asker's to open");
        CompleteOf(events).References.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_References_KeepTheAskersOwnPdfThatIsNotPublic()
    {
        // #5398: the visibility rule went into the query, and the pipeline passes who reads. The asker's own upload is
        // theirs to open: references asked for nobody would leave it out, and the other test sees only an argument.
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        SetupHappyPathMocks(query.GameId, query.Query);
        ThePdfsAre(id => new PdfDocumentBuilder().WithId(id).WithUploadedBy(TestUserId).Build());
        _answerRecorder.NextAnswerId = AnswerId;

        var events = await CollectEventsAsync(query);

        var cited = Guid.Parse(FirstCitation(events).source["PDF:".Length..]);
        _answerRecorder.Answers.Should().ContainSingle().Which.References.Should().Equal(
            [new AnswerReference(cited, 1)], "a PDF the asker uploaded is theirs to open, public or not");
        CompleteOf(events).References.Should().Equal(new StreamingAnswerReference(cited, 1));
    }

    [Fact]
    public async Task Handle_References_LeaveOutAnIdThatIsNotAPdf()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        // Without its vector document the passage keeps the vector id as its source (Issue #W): no PDF has that id.
        SetupHappyPathMocks(query.GameId, query.Query);
        var asked = new List<Guid>();
        _pdfDocumentRepositoryMock
            .Setup(r => r.FindIdsVisibleToAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<PdfViewer>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<Guid>, PdfViewer, CancellationToken>((ids, _, _) => asked.AddRange(ids))
            .ReturnsAsync(new HashSet<Guid>());
        _answerRecorder.NextAnswerId = AnswerId;

        var events = await CollectEventsAsync(query);

        asked.Should().Contain(Guid.Parse(FirstCitation(events).source["PDF:".Length..]));
        _answerRecorder.Answers.Should().ContainSingle().Which.References.Should().BeEmpty();
        CompleteOf(events).References.Should().BeEmpty();
    }

    /// <summary>
    /// #5398: a fresh answer reads no whole PDF row. It read the rows of the game's PDFs for the readiness and those of
    /// the PDFs its passages name for the references, extracted text included, to keep a few columns of them, the second
    /// time between the last token and the Complete. Now the repository reads those columns only.
    /// </summary>
    [Fact]
    public async Task Handle_AFreshAnswer_ReadsNoWholePdfRow()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        SetupHappyPathMocks(query.GameId, query.Query);
        TheAskerCanReadEveryPdf();
        _answerRecorder.NextAnswerId = AnswerId;

        var events = await CollectEventsAsync(query);

        CompleteOf(events).References.Should().NotBeNullOrEmpty("the passage names a PDF the asker reads: its references were read");
        _pdfDocumentRepositoryMock.Invocations.Select(i => i.Method.Name).Should().NotContain(
            [
                nameof(IPdfDocumentRepository.GetByIdsAsync),
                nameof(IPdfDocumentRepository.FindByGameIdAsync),
                nameof(IPdfDocumentRepository.FindByPrivateGameIdAsync),
                nameof(IPdfDocumentRepository.FindIdsWithSearchableIndexAsync),
            ],
            "those load whole rows, or ask in a query of their own what the readiness query brings");
        _pdfDocumentRepositoryMock.Verify(
            r => r.GetReadinessRowsAsync(gameId, null, It.IsAny<CancellationToken>()), Times.Once,
            "the readiness of the game's PDFs is one read of the columns of the rule");
    }

    [Fact]
    public async Task Handle_WhenTheReferencesCannotBeRead_CompletesAndRecordsWithoutThem()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        SetupHappyPathMocks(query.GameId, query.Query);
        var outage = ThePdfsCannotBeRead();
        _answerRecorder.NextAnswerId = AnswerId;

        var events = await CollectEventsAsync(query);

        ItCompletesAndRecordsWithoutReferences(query, events, outage, expectedAnswer: "This is the answer.");
    }

    [Fact]
    public async Task Handle_ACachedAnswer_WhenTheReferencesCannotBeRead_CompletesAndRecordsWithoutThem()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        TheCacheHas("A cached answer.", new Snippet("Cached snippet", $"PDF:{Guid.NewGuid()}", 1, 0, 0.9f));
        var outage = ThePdfsCannotBeRead();
        _answerRecorder.NextAnswerId = AnswerId;

        var events = await CollectEventsAsync(query);

        StatesOf(events).Should().Contain("Retrieved from cache");
        ItCompletesAndRecordsWithoutReferences(query, events, outage, expectedAnswer: "A cached answer.");
    }

    [Fact]
    public async Task Handle_WhenTheClientGoesAwayWhileTheReferencesAreRead_TheCancellationGoesUp()
    {
        var gameId = Guid.NewGuid();
        var query = new StreamQaQuery(
            gameId.ToString(), "How do I win?", TestUserId, "User", ThreadId: AnEmptyThreadOfTheAsker(gameId));
        SetupHappyPathMocks(query.GameId, query.Query);
        using var client = new CancellationTokenSource();
        _pdfDocumentRepositoryMock
            .Setup(r => r.FindIdsVisibleToAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<PdfViewer>(), It.IsAny<CancellationToken>()))
            .Returns(async (IEnumerable<Guid> _, PdfViewer _, CancellationToken ct) =>
            {
                // Il client se ne va mentre si legge: è la lettura stessa ad annullarsi, come fa EF.
                await client.CancelAsync();
                ct.ThrowIfCancellationRequested();
                return (IReadOnlySet<Guid>)new HashSet<Guid>();
            });
        _answerRecorder.NextAnswerId = AnswerId;
        var events = new List<RagStreamingEvent>();

        var read = async () =>
        {
            await foreach (var evt in _handler.Handle(query, client.Token))
            {
                events.Add(evt);
            }
        };

        await read.Should().ThrowAsync<OperationCanceledException>(
            "a client that went away is not a fault of the database: the cancellation goes up as before");
        events.Should().NotContain(e => e.Type == StreamingEventType.Complete);
        _answerRecorder.Answers.Should().BeEmpty();
        _loggerMock.Verify(
            l => l.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Never);
    }

    // ─── Aiutanti ───────────────────────────────────────────────────────────────

    /// <summary>La lettura dei PDF fallisce, come quando Postgres non risponde. Restituisce il guasto.</summary>
    private Exception ThePdfsCannotBeRead()
    {
        var outage = new TimeoutException("Postgres did not answer in time");
        _pdfDocumentRepositoryMock
            .Setup(r => r.FindIdsVisibleToAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<PdfViewer>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(outage);
        return outage;
    }

    /// <summary>
    /// La lettura dei riferimenti è fallita dopo l'ultimo token: lo stream finisce lo stesso con il Complete, senza
    /// riferimenti, e lo scambio si salva con la risposta intera e nessun riferimento: è ciò che l'utente ha visto.
    /// Il guasto è un errore nel log, che nomina il gioco e il thread.
    /// </summary>
    private void ItCompletesAndRecordsWithoutReferences(
        StreamQaQuery query, List<RagStreamingEvent> events, Exception outage, string expectedAnswer)
    {
        _pdfDocumentRepositoryMock.Verify(
            r => r.FindIdsVisibleToAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<PdfViewer>(), It.IsAny<CancellationToken>()),
            Times.Once,
            "the passage names a PDF, so the read that fails is tried");
        string.Concat(TokensOf(events)).Should().Be(expectedAnswer, "the test is about a fault after the answer has been read");
        events.Should().NotContain(
            e => e.Type == StreamingEventType.Error,
            "a fault after the tokens would take off the screen an answer already read, and already counted");
        var complete = CompleteOf(events);
        complete.AnswerMessageId.Should().Be(AnswerId, "the answer is saved: it can be rated, and the next question sees it");
        complete.References.Should().NotBeNull().And.BeEmpty(
            "the Complete of the game chat always says where in the manual, here nowhere that is known");
        var recorded = _answerRecorder.Answers.Should().ContainSingle(
            "the thread keeps what the user saw: the whole answer, without references").Subject;
        recorded.Answer.Should().Be(expectedAnswer);
        recorded.References.Should().BeEmpty();
        TheOutageWasLoggedOnce(outage, query.GameId, query.ThreadId!.Value.ToString());
    }

    /// <summary>Il guasto della lettura dei PDF è un solo errore nel log, con la sua eccezione, e nomina <paramref name="named"/>.</summary>
    private void TheOutageWasLoggedOnce(Exception outage, params string[] named) =>
        _loggerMock.Verify(
            l => l.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => named.All(name => state.ToString()!.Contains(name, StringComparison.Ordinal))),
                outage,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);

    /// <summary>Nessun errore nel log nomina <paramref name="name"/>.</summary>
    private void TheOutageNeverNamed(string name) =>
        _loggerMock.Verify(
            l => l.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains(name, StringComparison.Ordinal)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Never);

    /// <summary>Un thread di chi chiede sul gioco, senza messaggi: lo legge la pipeline per la cronologia.</summary>
    private Guid AnEmptyThreadOfTheAsker(Guid gameId)
    {
        var threadId = Guid.NewGuid();
        _chatThreadRepositoryMock
            .Setup(r => r.GetByIdAsync(threadId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateChatThread(threadId, gameId.ToString(), messageCount: 0));
        return threadId;
    }

    /// <summary>La versione pubblicata è quella del seed, con il suo id noto.</summary>
    private void TheProfileIsTheSeeds() =>
        _profileReaderMock
            .Setup(x => x.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublishedAgentProfile(AnswerPipelineTestDoubles.SeedVersionId, 2, SeedProfileContent()));

    /// <summary>
    /// Ogni id chiesto è un PDF che <paramref name="pdfOf"/> costruisce, e il doppio risponde come il repository: con
    /// quelli che il lettore che gli si passa può leggere (<see cref="PdfVisibility.IsVisibleTo"/>, la regola che la
    /// query applica; #5398, l'SQL è provato in <c>PdfDocumentRepositoryProjectionTests</c>).
    /// </summary>
    private void ThePdfsAre(Func<Guid, PdfDocument> pdfOf) =>
        _pdfDocumentRepositoryMock
            .Setup(r => r.FindIdsVisibleToAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<PdfViewer>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<Guid> ids, PdfViewer viewer, CancellationToken _) => ids
                .Select(pdfOf)
                .Where(pdf => PdfVisibility.IsVisibleTo(pdf.IsPublic, pdf.UploadedByUserId, viewer))
                .Select(pdf => pdf.Id)
                .ToHashSet());

    /// <summary>Ogni id chiesto è un PDF pubblico, di qualcun altro.</summary>
    private void TheAskerCanReadEveryPdf() =>
        ThePdfsAre(id =>
        {
            var pdf = new PdfDocumentBuilder().WithId(id).WithUploadedBy(Guid.NewGuid()).Build();
            pdf.MakePublic();
            return pdf;
        });

    private void TheCacheHas(string answer, params Snippet[] snippets) =>
        _cacheMock
            .Setup(x => x.GetAsync<QaResponse>(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QaResponse(answer, snippets, 50, 20, 70, 0.85, null));

    /// <summary>
    /// Legge lo stream come il client che preme «Ferma» al token numero <paramref name="leaveAtToken"/>: annulla e
    /// lascia che lo stream finisca come vuole, chiudendosi o lanciando l'annullamento.
    /// </summary>
    /// <returns>Quanti token il client ha letto.</returns>
    private async Task<int> ReadUntilTheClientLeavesAsync(StreamQaQuery query, int leaveAtToken)
    {
        using var client = new CancellationTokenSource();
        var tokensRead = 0;
        try
        {
            await foreach (var evt in _handler.Handle(query, client.Token))
            {
                if (evt.Type == StreamingEventType.Token && ++tokensRead == leaveAtToken)
                {
                    await client.CancelAsync();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Uscire con l'annullamento va bene: conta che non si sia salvato niente.
        }

        client.IsCancellationRequested.Should().BeTrue("the test makes sense only if the client left");
        return tokensRead;
    }

    private static List<string> StatesOf(IEnumerable<RagStreamingEvent> events) =>
        events.Where(e => e.Type == StreamingEventType.StateUpdate)
            .Select(e => e.Data.Should().BeOfType<StreamingStateUpdate>().Which.message)
            .ToList();

    /// <summary>Una risposta che il modello scrive in <paramref name="took"/>, sull'orologio finto.</summary>
    private async IAsyncEnumerable<StreamChunk> AnAnswerThatTakesAsync(TimeSpan took, params string[] tokens)
    {
        foreach (var token in tokens)
        {
            await Task.Yield();
            yield return new StreamChunk(Content: token);
        }

        _fakeTimeProvider.Advance(took);
        yield return new StreamChunk(
            Content: null,
            Usage: new LlmUsage(10, tokens.Length, 10 + tokens.Length),
            Cost: new LlmCost { InputCost = 0m, OutputCost = 0m, ModelId = "test-model", Provider = "Test" },
            IsFinal: true);
    }
}
