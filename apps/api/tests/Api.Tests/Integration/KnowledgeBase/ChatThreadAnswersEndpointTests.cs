using System.Net;
using System.Text.Json;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Models;
using Api.Services;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Api.Tests.Integration.KnowledgeBase.QaStreamTestKit;

namespace Api.Tests.Integration.KnowledgeBase;

/// <summary>
/// #5367 (D1, D2): the answers of the game chat are saved in the thread, and the server gives them back with where
/// in the manual they come from. First what is stored and read back; then what the stream saves, and when it saves
/// nothing; then the saved answer that «Continua» extends; last, the follow-up questions after an answer.
/// </summary>
/// <remarks>
/// It shares the host of <see cref="StreamQaSseContractCharacterizationTests"/>: the same asker, the same game and
/// the same scripted model, so a later test can save an answer through the stream and read it back through the same
/// route the browser uses.
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5367")]
public sealed class ChatThreadAnswersEndpointTests
    : IClassFixture<StreamQaSseContractHostFixture>, IAsyncLifetime
{
    private static readonly DateTime Asked = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Answered = new(2026, 12, 14, 10, 0, 7, DateTimeKind.Utc);

    private readonly StreamQaSseContractHostFixture _hostFixture;
    private HttpClient _client = null!;
    private string _token = null!;
    private Guid _userId;
    private Guid _gameId;

    public ChatThreadAnswersEndpointTests(StreamQaSseContractHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // 🔴 BeginTestAsync prima di ogni uso della factory, e i doppi con stato si azzerano qui:
        // vivono quanto la classe, non quanto il test.
        await _hostFixture.BeginTestAsync();
        _hostFixture.Llm.Reset();
        _hostFixture.Cache.Clear();
        _client = _hostFixture.Factory.CreateClient();

        (_userId, _token, _gameId) = await SeedAskerWithOwnedGameAsync(_hostFixture.Factory.Services, Ct);
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AnAnswerSavedWithReferences_IsReadBackWithThem()
    {
        var pdf = Guid.NewGuid();
        var threadId = await SaveThreadAsync(thread => thread.RecordExchange(
            "Il faro si attiva subito?", Asked, "No, dal turno dopo.", Answered,
            [new AnswerReference(pdf, 14), new AnswerReference(pdf, null)], null, null));

        var messages = MessagesOf(await GetThreadAsync(threadId));

        messages.Should().HaveCount(2);
        messages[0].GetProperty("references").GetArrayLength().Should().Be(0);
        var references = messages[1].GetProperty("references").EnumerateArray().ToList();
        references.Should().HaveCount(2);
        references[0].GetProperty("pdfId").GetGuid().Should().Be(pdf);
        references[0].GetProperty("page").GetInt32().Should().Be(14);
        references[1].GetProperty("pdfId").GetGuid().Should().Be(pdf);
        references[1].GetProperty("page").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task TheListOfTheGame_CarriesTheReferencesToo()
    {
        var pdf = Guid.NewGuid();
        var threadId = await SaveThreadAsync(thread => thread.RecordExchange(
            "Il faro si attiva subito?", Asked, "No, dal turno dopo.", Answered, [new AnswerReference(pdf, 14)], null, null));

        var response = await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(
                HttpMethod.Get, $"/api/v1/chat-threads?gameId={_gameId}", _token),
            Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        using var json = JsonDocument.Parse(body);
        var thread = json.RootElement.GetProperty("threads").EnumerateArray()
            .Single(t => t.GetProperty("id").GetGuid() == threadId);
        var answer = thread.GetProperty("messages").EnumerateArray().Last();
        var reference = answer.GetProperty("references").EnumerateArray().Should().ContainSingle().Which;
        reference.GetProperty("pdfId").GetGuid().Should().Be(pdf);
        reference.GetProperty("page").GetInt32().Should().Be(14);
    }

    [Fact]
    public async Task AMessageSavedBeforeReferences_IsReadWithNone()
    {
        var threadId = await InsertThreadWithMessagesJsonAsync(
            // As the repository wrote a thread before this task: no References key on any message.
            $$"""
            [
              {"Id":"{{Guid.NewGuid()}}","Content":"Come si conta il punteggio?","Role":"user","Timestamp":"2026-12-01T10:00:00Z","SequenceNumber":1,"IsDeleted":false,"IsInvalidated":false},
              {"Id":"{{Guid.NewGuid()}}","Content":"Si contano i punti dei colori completi.","Role":"assistant","Timestamp":"2026-12-01T10:00:05Z","SequenceNumber":2,"IsDeleted":false,"IsInvalidated":false,"Language":"it"}
            ]
            """);

        var messages = MessagesOf(await GetThreadAsync(threadId));

        messages.Should().HaveCount(2);
        messages.Should().AllSatisfy(m => m.GetProperty("references").GetArrayLength().Should().Be(0));
    }

    [Fact]
    public async Task AReferenceThatDoesNotHold_IsLeftOut_AndTheThreadIsStillRead()
    {
        var pdf = Guid.NewGuid();
        var threadId = await InsertThreadWithMessagesJsonAsync(
            $$"""
            [
              {"Id":"{{Guid.NewGuid()}}","Content":"Come si conta il punteggio?","Role":"user","Timestamp":"2026-12-01T10:00:00Z","SequenceNumber":1},
              {"Id":"{{Guid.NewGuid()}}","Content":"Si contano i punti dei colori completi.","Role":"assistant","Timestamp":"2026-12-01T10:00:05Z","SequenceNumber":2,
               "References":[null,{"PdfId":"{{Guid.Empty}}","Page":3},{"PdfId":"{{pdf}}","Page":5}]}
            ]
            """);

        var messages = MessagesOf(await GetThreadAsync(threadId));

        var reference = messages[1].GetProperty("references").EnumerateArray().Should().ContainSingle().Which;
        reference.GetProperty("pdfId").GetGuid().Should().Be(pdf);
        reference.GetProperty("page").GetInt32().Should().Be(5);
    }

    [Fact]
    public async Task AReferenceOnAQuestion_IsIgnored_AndTheThreadIsStillRead()
    {
        var pdf = Guid.NewGuid();
        var threadId = await InsertThreadWithMessagesJsonAsync(
            // Only an answer has references; a question that carries the key is not worth losing the thread for.
            $$"""
            [
              {"Id":"{{Guid.NewGuid()}}","Content":"Come si conta il punteggio?","Role":"user","Timestamp":"2026-12-01T10:00:00Z","SequenceNumber":1,
               "References":[{"PdfId":"{{pdf}}","Page":5}]},
              {"Id":"{{Guid.NewGuid()}}","Content":"Si contano i punti dei colori completi.","Role":"assistant","Timestamp":"2026-12-01T10:00:05Z","SequenceNumber":2}
            ]
            """);

        var messages = MessagesOf(await GetThreadAsync(threadId));

        messages.Should().HaveCount(2);
        messages.Should().AllSatisfy(m => m.GetProperty("references").GetArrayLength().Should().Be(0));
    }

    [Fact]
    public async Task TheKeyOfTheReferences_IsWrittenOnlyForTheAnswerThatHasThem()
    {
        var pdf = Guid.NewGuid();
        var threadId = await SaveThreadAsync(thread =>
        {
            thread.RecordExchange("Prima?", Asked, "Con riferimenti.", Answered, [new AnswerReference(pdf, 14)], null, null);
            thread.RecordExchange("Seconda?", Asked.AddMinutes(1), "Senza.", Answered.AddMinutes(1), [], null, null);
        });

        var stored = await StoredMessagesJsonAsync(threadId);

        // One answer has them. The question, and the answer with none, do not carry the key at all: a thread stays
        // as small as before this task unless it has something to say.
        (stored.Split("\"References\"").Length - 1).Should().Be(1, stored);
        MessagesOf(await GetThreadAsync(threadId))
            .Select(m => m.GetProperty("references").GetArrayLength())
            .Should().Equal(0, 1, 0, 0);
    }

    // ─── What the stream saves (#5367, A6) ─────────────────────────────────────

    [Fact]
    public async Task AnAnswerInTheAskersThread_IsSavedWithItsQuestion_AndTheReferencesItUses()
    {
        var pdfId = await SeedRulebookAsync();
        var threadId = await CreateThreadAsync(_token);
        _hostFixture.Llm.Script = Answer(SetupChunkText);

        var complete = CompleteOf(await StreamQaAsync(Question, threadId));

        // The answer quotes the setup passage: the reference is the one it uses, not every passage it was given.
        ReferencesOf(complete).Should().Equal((pdfId, (int?)SetupChunkPage));
        var thread = await GetThreadAsync(threadId);
        thread.GetProperty("messageCount").GetInt32().Should().Be(2);
        var messages = MessagesOf(thread);
        messages[0].GetProperty("role").GetString().Should().Be("user");
        messages[0].GetProperty("content").GetString().Should().Be(Question);
        messages[1].GetProperty("role").GetString().Should().Be("assistant");
        messages[1].GetProperty("content").GetString().Should().Be(SetupChunkText);
        ReferencesOf(messages[1]).Should().Equal((pdfId, (int?)SetupChunkPage));
        complete.GetProperty("answerMessageId").GetGuid().Should().Be(messages[1].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task AnAnswerWithoutInlineCitations_IsSavedWithTheFirstPassages()
    {
        var pdfId = await SeedRulebookAsync();
        var threadId = await CreateThreadAsync(_token);
        _hostFixture.Llm.Script = Answer("Five.");

        var complete = CompleteOf(await StreamQaAsync(Question, threadId));

        ReferencesOf(complete).Should().Equal((pdfId, (int?)SetupChunkPage), (pdfId, (int?)ScoringChunkPage));
        var answer = MessagesOf(await GetThreadAsync(threadId))[1];
        answer.GetProperty("content").GetString().Should().Be("Five.");
        ReferencesOf(answer).Should().Equal((pdfId, (int?)SetupChunkPage), (pdfId, (int?)ScoringChunkPage));
    }

    [Fact]
    public async Task ARefusal_IsSaved_WithoutReferences()
    {
        await SeedRulebookAsync();
        var threadId = await CreateThreadAsync(_token);
        var refusal = RulebookRefusal.TextFor("en");
        _hostFixture.Llm.Script = Answer(refusal);

        var complete = CompleteOf(await StreamQaAsync(Question, threadId));

        ReferencesOf(complete).Should().BeEmpty("a refusal says nothing about the manual");
        var messages = MessagesOf(await GetThreadAsync(threadId));
        messages.Should().HaveCount(2, "a refusal is an answer, and it is saved");
        messages[1].GetProperty("content").GetString().Should().Be(refusal);
        ReferencesOf(messages[1]).Should().BeEmpty();
        complete.GetProperty("answerMessageId").GetGuid().Should().Be(messages[1].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task AGatewayRefusal_SavesNothing()
    {
        await SeedRulebookAsync();
        var threadId = await CreateThreadAsync(_token);
        _hostFixture.Llm.Script =
        [
            new StreamChunk(null, ErrorCode: "LLM_BUDGET_EXHAUSTED", ErrorMessage: "Daily AI budget reached."),
        ];

        var events = await StreamQaAsync(Question, threadId);

        events[^1].GetProperty("data").GetProperty("errorCode").GetString().Should().Be("LLM_BUDGET_EXHAUSTED");
        (await GetThreadAsync(threadId)).GetProperty("messageCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task AStoppedAnswer_IsNotSaved()
    {
        await SeedRulebookAsync();
        var threadId = await CreateThreadAsync(_token);
        _hostFixture.Llm.Script = Answer("Each", " player", " draws");
        // The model stops after the first word and goes on only when the request is cancelled.
        _hostFixture.Llm.BeforeChunk = (index, ct) => index == 1 ? Task.Delay(TimeSpan.FromSeconds(30), ct) : Task.CompletedTask;

        using (var request = TestSessionHelper.CreateAuthenticatedRequest(
                   HttpMethod.Post, "/api/v1/agents/qa/stream?generateFollowUps=false", _token,
                   new { gameId = _gameId.ToString(), query = Question, chatId = threadId }))
        using (var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct))
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            await ReadUntilTheFirstTokenAsync(response);
        }

        // «Ferma»: the browser drops the request. The endpoint writes its log row only once the stream has ended.
        (await WaitForRequestLogAsync(_userId, "Cancelled", TimeSpan.FromSeconds(15)))
            .Should().BeTrue("the stream must have ended as cancelled before the thread is read");
        (await GetThreadAsync(threadId)).GetProperty("messageCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task AThreadOfAnotherUser_IsNeitherReadNorWritten()
    {
        await SeedRulebookAsync();
        string strangerToken;
        using (var scope = _hostFixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (_, strangerToken) = await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: Ct);
        }

        var theirs = await CreateThreadAsync(strangerToken);
        _hostFixture.Llm.Script = Answer("Five.");

        var complete = CompleteOf(await StreamQaAsync(Question, theirs));

        complete.TryGetProperty("answerMessageId", out _).Should().BeFalse("nothing was saved");
        (await GetThreadAsync(theirs, strangerToken)).GetProperty("messageCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task AReplayFromTheCache_IsSavedToo()
    {
        var pdfId = await SeedRulebookAsync();
        var first = await CreateThreadAsync(_token);
        var second = await CreateThreadAsync(_token);
        _hostFixture.Llm.Script = Answer("Five.");

        await StreamQaAsync(Question, first);
        var replay = await StreamQaAsync(Question, second);

        // A first question has no history: its key is the same in any thread, and the second comes from the cache.
        _hostFixture.Llm.StreamCalls.Should().Be(1, "the second answer comes from the cache");
        replay[0].GetProperty("data").GetProperty("message").GetString().Should().Be("Retrieved from cache");
        var complete = CompleteOf(replay);
        ReferencesOf(complete).Should().Equal((pdfId, (int?)SetupChunkPage), (pdfId, (int?)ScoringChunkPage));
        var messages = MessagesOf(await GetThreadAsync(second));
        messages.Should().HaveCount(2);
        messages[1].GetProperty("content").GetString().Should().Be("Five.");
        ReferencesOf(messages[1]).Should().Equal((pdfId, (int?)SetupChunkPage), (pdfId, (int?)ScoringChunkPage));
        complete.GetProperty("answerMessageId").GetGuid().Should().Be(messages[1].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task TheSecondQuestionOfAThread_SeesTheFirstExchangeOnce()
    {
        await SeedRulebookAsync();
        var threadId = await CreateThreadAsync(_token);
        const string firstAnswer = "Five cards each.";
        const string secondQuestion = "How many victory points is the longest road card worth?";
        _hostFixture.Llm.Script = Answer("Five cards", " each.");

        var firstReferences = ReferencesOf(CompleteOf(await StreamQaAsync(Question, threadId)));
        await StreamQaAsync(secondQuestion, threadId);

        // The question being asked is not in the thread yet, so it enters the prompt once, as the question; the
        // exchange before it enters once, as the history.
        var prompts = _hostFixture.Llm.UserPrompts;
        prompts.Should().HaveCount(2);
        OccurrencesOf(Question, prompts[1]).Should().Be(1, prompts[1]);
        OccurrencesOf(firstAnswer, prompts[1]).Should().Be(1, prompts[1]);
        OccurrencesOf(secondQuestion, prompts[1]).Should().Be(1, prompts[1]);

        // The thread was read with the first exchange, given the second and written again: the first answer keeps
        // the references it was saved with.
        firstReferences.Should().NotBeEmpty();
        var messages = MessagesOf(await GetThreadAsync(threadId));
        messages.Select(m => m.GetProperty("content").GetString())
            .Should().Equal(Question, firstAnswer, secondQuestion, firstAnswer);
        ReferencesOf(messages[1]).Should().Equal(firstReferences);
    }

    // ─── «Continua» prolunga la risposta salvata (#5367, A7) ───────────────────
    // The message to extend comes from the token: the chatId of the client does not count.

    [Fact]
    public async Task Continua_ExtendsTheSavedAnswer_InTheSameMessage()
    {
        await SeedRulebookAsync();
        var threadId = await CreateThreadAsync(_token);
        _hostFixture.Llm.Script = AnswerEndingWith("length", "Each player", " draws");
        var truncated = await StreamQaAsync(Question, threadId);
        var answerMessageId = AnswerMessageIdOf(CompleteOf(truncated));

        _hostFixture.Llm.Script = Answer(" five cards.");
        var complete = CompleteOf(await ContinueAsync(new
        {
            gameId = _gameId.ToString(),
            query = string.Empty,
            continuationToken = OfferedToken(truncated),
        }));

        AnswerMessageIdOf(complete).Should().Be(answerMessageId, "the client keeps rating the same message");
        var thread = await GetThreadAsync(threadId);
        thread.GetProperty("messageCount").GetInt32().Should().Be(2, "a continuation adds no message");
        var answer = MessagesOf(thread)[1];
        answer.GetProperty("id").GetGuid().Should().Be(answerMessageId);
        answer.GetProperty("content").GetString().Should().Be("Each player draws five cards.");
    }

    [Fact]
    public async Task Continua_WithAnotherThreadAsChatId_ExtendsTheThreadOfTheToken()
    {
        await SeedRulebookAsync();
        var first = await CreateThreadAsync(_token);
        var second = await CreateThreadAsync(_token);
        _hostFixture.Llm.Script = AnswerEndingWith("length", "Each player", " draws");
        var truncated = await StreamQaAsync(Question, first);
        var answerMessageId = AnswerMessageIdOf(CompleteOf(truncated));

        _hostFixture.Llm.Script = Answer(" five cards.");
        var complete = CompleteOf(await ContinueAsync(new
        {
            gameId = _gameId.ToString(),
            query = string.Empty,
            chatId = second,
            continuationToken = OfferedToken(truncated),
        }));

        AnswerMessageIdOf(complete).Should().Be(answerMessageId);
        var firstMessages = MessagesOf(await GetThreadAsync(first));
        firstMessages.Should().HaveCount(2);
        firstMessages[1].GetProperty("content").GetString().Should().Be("Each player draws five cards.");
        (await GetThreadAsync(second)).GetProperty("messageCount").GetInt32()
            .Should().Be(0, "the thread the client named is not the one of the token, and it stays as it was");
    }

    // #5399: the history of «Continua» is the thread of the token up to the question of the answer it extends. That
    // exchange is already saved, and the prompt carries its question and the partial answer on their own.

    private const string EarlierQuestion = "How many victory points is the longest road card worth?";
    private const string EarlierAnswer = "Two victory points.";

    [Fact]
    public async Task Continua_SeesTheExchangeItContinuesOnlyOnce()
    {
        await SeedRulebookAsync();
        var threadId = await CreateThreadAsync(_token);
        _hostFixture.Llm.Script = Answer(EarlierAnswer);
        await StreamQaAsync(EarlierQuestion, threadId);
        _hostFixture.Llm.Script = AnswerEndingWith("length", "Each player", " draws");
        var truncated = await StreamQaAsync(Question, threadId);

        // The chat sends the chatId of the thread it is in, the thread of the token too.
        _hostFixture.Llm.Script = Answer(" five cards.");
        await ContinueAsync(new
        {
            gameId = _gameId.ToString(),
            query = string.Empty,
            chatId = threadId,
            continuationToken = OfferedToken(truncated),
        });

        var prompts = _hostFixture.Llm.UserPrompts;
        prompts.Should().HaveCount(3);
        var continuation = prompts[2];
        OccurrencesOf(Question, continuation).Should().Be(1, continuation);
        OccurrencesOf(EarlierQuestion, continuation).Should().Be(1, continuation);
        OccurrencesOf(EarlierAnswer, continuation).Should().Be(1, continuation);
        OccurrencesOf("assistant: Each player draws", continuation)
            .Should().Be(0, "the partial answer is the text to continue, not a turn of the history: " + continuation);
        continuation.Should().Contain("Each player draws");
    }

    [Fact]
    public async Task Continua_WithAnotherThreadAsChatId_TakesTheHistoryOfTheThreadOfTheToken()
    {
        const string otherQuestion = "What ends the game?";
        const string otherAnswer = "The game ends when the deck runs out.";
        await SeedRulebookAsync();
        var first = await CreateThreadAsync(_token);
        var second = await CreateThreadAsync(_token);
        _hostFixture.Llm.Script = Answer(EarlierAnswer);
        await StreamQaAsync(EarlierQuestion, first);
        _hostFixture.Llm.Script = AnswerEndingWith("length", "Each player", " draws");
        var truncated = await StreamQaAsync(Question, first);
        _hostFixture.Llm.Script = Answer(otherAnswer);
        await StreamQaAsync(otherQuestion, second);

        _hostFixture.Llm.Script = Answer(" five cards.");
        await ContinueAsync(new
        {
            gameId = _gameId.ToString(),
            query = string.Empty,
            chatId = second,
            continuationToken = OfferedToken(truncated),
        });

        var prompts = _hostFixture.Llm.UserPrompts;
        prompts.Should().HaveCount(4);
        var continuation = prompts[3];
        OccurrencesOf(EarlierQuestion, continuation).Should().Be(1, continuation);
        OccurrencesOf(EarlierAnswer, continuation).Should().Be(1, continuation);
        continuation.Should().NotContain(otherQuestion, "the thread the client named is not the one of the token")
            .And.NotContain(otherAnswer);
    }

    [Fact]
    public async Task Continua_OfAnAnswerAskedOutsideAThread_SavesNothing()
    {
        await SeedRulebookAsync();
        var threadId = await CreateThreadAsync(_token);
        _hostFixture.Llm.Script = AnswerEndingWith("length", "Each player", " draws");
        var truncated = await QaStreamTestKit.StreamQaAsync(
            _client, _token, new { gameId = _gameId.ToString(), query = Question }, followUps: false, Ct);
        CompleteOf(truncated).TryGetProperty("answerMessageId", out _)
            .Should().BeFalse("asked outside a thread, nothing was saved");

        // The client names a thread of its own when it continues: a token of an answer that was not saved writes
        // nothing anywhere.
        _hostFixture.Llm.Script = Answer(" five cards.");
        var complete = CompleteOf(await ContinueAsync(new
        {
            gameId = _gameId.ToString(),
            query = string.Empty,
            chatId = threadId,
            continuationToken = OfferedToken(truncated),
        }));

        complete.TryGetProperty("answerMessageId", out _).Should().BeFalse("there was no saved answer to extend");
        (await GetThreadAsync(threadId)).GetProperty("messageCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Continua_CarriesTheOldAndTheNewReferences()
    {
        var pdfId = await SeedRulebookAsync();
        var threadId = await CreateThreadAsync(_token);
        _hostFixture.Llm.Script = AnswerEndingWith("length", SetupChunkText);
        var truncated = await StreamQaAsync(Question, threadId);
        ReferencesOf(CompleteOf(truncated)).Should().Equal((pdfId, (int?)SetupChunkPage));

        // The chat sends the chatId of the thread it is in, the thread of the token too.
        _hostFixture.Llm.Script = Answer(ScoringChunkText);
        var complete = CompleteOf(await ContinueAsync(new
        {
            gameId = _gameId.ToString(),
            query = string.Empty,
            chatId = threadId,
            continuationToken = OfferedToken(truncated),
        }));

        // The continuation replaces the answer on screen: its Complete says where the whole of it comes from.
        ReferencesOf(complete).Should().Equal((pdfId, (int?)SetupChunkPage), (pdfId, (int?)ScoringChunkPage));
        ReferencesOf(MessagesOf(await GetThreadAsync(threadId))[1])
            .Should().Equal((pdfId, (int?)SetupChunkPage), (pdfId, (int?)ScoringChunkPage));
    }

    // ─── Follow-ups after the answer (#5367, A10) ──────────────────────────────

    [Fact]
    public async Task AnAnswer_IsFollowedByAtMostThreeQuestions()
    {
        await SeedRulebookAsync();
        _hostFixture.Llm.Script = Answer("Five cards", " each.");
        // The model hands back five: the endpoint asks for three, and the stream carries no more than three.
        _hostFixture.Llm.FollowUps = ["Who starts?", "How many rounds?", "What ends the game?", "Who deals?", "Can I trade?"];

        var events = await QaStreamTestKit.StreamQaAsync(
            _client, _token, new { gameId = _gameId.ToString(), query = Question }, followUps: true, Ct);

        FollowUpQuestionsOf(events).Should().Equal("Who starts?", "How many rounds?", "What ends the game?");
    }

    [Fact]
    public async Task APrivateGameAnswer_IsFollowedByQuestionsToo()
    {
        var (_, token, privateGameId) = await SeedAskerWithPrivateGameAsync(_hostFixture.Factory.Services, Ct);
        _hostFixture.Llm.Script = Answer("Five cards", " each.");
        _hostFixture.Llm.FollowUps = ["Chi inizia?", "Quanti giri?"];

        var events = await QaStreamTestKit.StreamQaAsync(
            _client, token, new { gameId = privateGameId.ToString(), query = Question }, followUps: true, Ct);

        // The answer itself went through: a private game is asked about like a game of the catalog.
        TypesOf(events).Should().Contain((int)StreamingEventType.Complete).And.NotContain((int)StreamingEventType.Error);
        FollowUpQuestionsOf(events).Should().Equal("Chi inizia?", "Quanti giri?");
    }

    // ─── Aiutanti ───────────────────────────────────────────────────────────────

    /// <summary>A thread of the asker on the game, filled by <paramref name="fill"/> and saved the way a handler does.</summary>
    private async Task<Guid> SaveThreadAsync(Action<ChatThread> fill)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IChatThreadRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var thread = new ChatThread(Guid.NewGuid(), _userId, _gameId);
        fill(thread);
        await repository.AddAsync(thread, Ct);
        await unitOfWork.SaveChangesAsync(Ct);
        return thread.Id;
    }

    /// <summary>A thread whose messages are exactly <paramref name="messagesJson"/>, as an older version left it.</summary>
    private async Task<Guid> InsertThreadWithMessagesJsonAsync(string messagesJson)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var entity = new ChatThreadEntity
        {
            Id = Guid.NewGuid(),
            UserId = _userId,
            GameId = _gameId,
            Status = "active",
            CreatedAt = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc),
            LastMessageAt = new DateTime(2026, 12, 1, 10, 0, 5, DateTimeKind.Utc),
            MessagesJson = messagesJson,
        };
        db.ChatThreads.Add(entity);
        await db.SaveChangesAsync(Ct);
        return entity.Id;
    }

    private async Task<string> StoredMessagesJsonAsync(Guid threadId)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.ChatThreads.AsNoTracking()
            .Where(t => t.Id == threadId)
            .Select(t => t.MessagesJson)
            .SingleAsync(Ct);
    }

    /// <summary>The thread as the browser reads it, <c>GET /api/v1/chat-threads/{id}</c>.</summary>
    private async Task<JsonElement> GetThreadAsync(Guid id, string? token = null)
    {
        var response = await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, $"/api/v1/chat-threads/{id}", token ?? _token), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }

    private static List<JsonElement> MessagesOf(JsonElement thread) =>
        thread.GetProperty("messages").EnumerateArray().ToList();

    /// <summary>The rulebook of the game, public, uploaded by someone else (<see cref="QaStreamTestKit.SeedRulebookAsync"/>).</summary>
    private Task<Guid> SeedRulebookAsync() =>
        QaStreamTestKit.SeedRulebookAsync(_hostFixture.Factory.Services, _gameId, _userId, uploadedByAsker: false, Ct);

    /// <summary>A thread on the game, as the chat creates it at the first question: <c>POST /api/v1/chat-threads</c>.</summary>
    private async Task<Guid> CreateThreadAsync(string token)
    {
        var response = await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Post, "/api/v1/chat-threads", token, new { gameId = _gameId }),
            Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, body);

        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>A question to the game chat, in the thread <paramref name="chatId"/>, read to the end of the stream.</summary>
    private Task<List<JsonElement>> StreamQaAsync(string query, Guid chatId) =>
        QaStreamTestKit.StreamQaAsync(
            _client, _token, new { gameId = _gameId.ToString(), query, chatId }, followUps: false, Ct);

    /// <summary>«Continua»: <paramref name="body"/> carries the token, an empty query and, maybe, a chatId.</summary>
    private Task<List<JsonElement>> ContinueAsync(object body) =>
        QaStreamTestKit.StreamQaAsync(_client, _token, body, followUps: false, Ct);

    /// <summary>The token of «Continua» that a truncated answer offers.</summary>
    private static string OfferedToken(IEnumerable<JsonElement> events) =>
        events.Should().ContainSingle(e => TypeOf(e) == (int)StreamingEventType.ContinuationAvailable).Subject
            .GetProperty("data").GetProperty("continuationToken").GetString()!;

    private static JsonElement CompleteOf(IEnumerable<JsonElement> events) =>
        events.Single(e => TypeOf(e) == (int)StreamingEventType.Complete).GetProperty("data");

    private static Guid AnswerMessageIdOf(JsonElement complete) => complete.GetProperty("answerMessageId").GetGuid();

    /// <summary>The questions of the one FollowUpQuestions event (type 8) of the stream.</summary>
    private static List<string> FollowUpQuestionsOf(IEnumerable<JsonElement> events) =>
        events.Should().ContainSingle(e => TypeOf(e) == (int)StreamingEventType.FollowUpQuestions).Subject
            .GetProperty("data").GetProperty("questions").EnumerateArray()
            .Select(q => q.GetString()!)
            .ToList();

    /// <summary>The references of a Complete event or of a message of the thread, as (PDF, page).</summary>
    private static List<(Guid PdfId, int? Page)> ReferencesOf(JsonElement owner) =>
        owner.GetProperty("references").EnumerateArray()
            .Select(r => (
                r.GetProperty("pdfId").GetGuid(),
                r.GetProperty("page").ValueKind == JsonValueKind.Null ? (int?)null : r.GetProperty("page").GetInt32()))
            .ToList();

    private static int OccurrencesOf(string text, string prompt)
    {
        var count = 0;
        for (var at = prompt.IndexOf(text, StringComparison.Ordinal); at >= 0;
             at = prompt.IndexOf(text, at + text.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    /// <summary>Reads the open stream until its first Token event, as a reader who stops right after it.</summary>
    private static async Task ReadUntilTheFirstTokenAsync(HttpResponseMessage response)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        await using var body = await response.Content.ReadAsStreamAsync(limit.Token);
        using var reader = new StreamReader(body);
        while (await reader.ReadLineAsync(limit.Token) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            using var evt = JsonDocument.Parse(line["data:".Length..].Trim());
            if (TypeOf(evt.RootElement) == (int)StreamingEventType.Token)
            {
                return;
            }
        }

        throw new InvalidOperationException("The stream ended before its first token.");
    }

    /// <summary>
    /// Whether the endpoint has written the request log row of <paramref name="userId"/> with <paramref name="status"/>
    /// within <paramref name="limit"/>. The row is the observable end of a stream: the test waits for it, not for
    /// a fixed time.
    /// </summary>
    private async Task<bool> WaitForRequestLogAsync(Guid userId, string status, TimeSpan limit)
    {
        var deadline = DateTime.UtcNow + limit;
        while (true)
        {
            using (var scope = _hostFixture.Factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
                if (await db.AiRequestLogs.AsNoTracking().AnyAsync(l => l.UserId == userId && l.Status == status, Ct))
                {
                    return true;
                }
            }

            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), Ct);
        }
    }
}
