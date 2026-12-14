using System.Net;
using System.Text.Json;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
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
/// in the manual they come from. This class starts with what is stored and read back; the saving from the stream
/// belongs to the tasks that follow, which add their tests here.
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
    private async Task<JsonElement> GetThreadAsync(Guid id)
    {
        var response = await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, $"/api/v1/chat-threads/{id}", _token), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }

    private static List<JsonElement> MessagesOf(JsonElement thread) =>
        thread.GetProperty("messages").EnumerateArray().ToList();
}
