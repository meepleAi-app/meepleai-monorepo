using System.Net;
using System.Text;
using System.Text.Json;
using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.KnowledgeBase;

/// <summary>
/// La fixture di <see cref="ChatThreadIntentEndpointsIntegrationTests"/>: host per classe, database per test.
/// </summary>
public sealed class ChatThreadIntentHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "chat_thread_intent");

/// <summary>
/// #4998 — l'intento di un thread sulle due rotte che lo scrivono, la creazione e lo switch.
/// </summary>
/// <remarks>
/// <para>
/// La creazione accettava qualunque stringa, mentre lo switch accetta solo i tre intenti (#4885): un id ritirato
/// arrivava ancora nella colonna. Ora la creazione segue la regola dello switch. Il rifiuto è un errore di
/// validazione, quindi un 422, come ogni validatore di questo repository.
/// </para>
/// <para>
/// Lo switch su un thread chiuso rispondeva 500: il dominio lancia un'<c>InvalidOperationException</c> che il
/// middleware non riconosce. Ora è un 409, come la chiusura di un thread chiuso (#3224).
/// </para>
/// <para>
/// Ogni rotta è provata nelle due direzioni: il rifiuto, e la richiesta valida che riesce.
/// </para>
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "4998")]
public sealed class ChatThreadIntentEndpointsIntegrationTests
    : IClassFixture<ChatThreadIntentHostFixture>, IAsyncLifetime
{
    private readonly ChatThreadIntentHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    private string _token = null!;
    private Guid _gameId;

    public ChatThreadIntentEndpointsIntegrationTests(ChatThreadIntentHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    public async ValueTask InitializeAsync()
    {
        // 🔴 BeginTestAsync DEVE precedere l'uso di _factory.
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (_, _token) = await TestSessionHelper.CreateUserSessionAsync(db);
        _gameId = await TestSessionHelper.SeedSharedGameAsync(db, "Chat Thread Intent Game");

        _client = _factory.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        return ValueTask.CompletedTask;
    }

    private Task<HttpResponseMessage> SendAsync<T>(HttpMethod method, string url, T body) =>
        _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(method, url, _token, body));

    private async Task<Guid> CreateThreadAsync(string? agentType)
    {
        var created = await SendAsync(HttpMethod.Post, "/api/v1/chat-threads", new { gameId = _gameId, agentType });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>
    /// #3994: a thread is read by its owner and by an admin, and a superadmin counts as an admin everywhere. The exact
    /// comparison with UserRole.Admin gave the superadmin the 403 of a plain user. It lives here because this class
    /// already creates threads through the endpoint.
    /// </summary>
    [Theory]
    [Trait("Issue", "3994")]
    [InlineData("superadmin", HttpStatusCode.OK)]
    [InlineData("admin", HttpStatusCode.OK)]
    [InlineData("user", HttpStatusCode.Forbidden)]
    public async Task GetThread_OfAnotherUser_IsForAnAdmin_AndASuperAdminIsOne(string callerRole, HttpStatusCode expected)
    {
        var threadId = await CreateThreadAsync(agentType: null);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, token) = callerRole switch
        {
            "superadmin" => await TestSessionHelper.CreateSuperAdminSessionAsync(db),
            "admin" => await TestSessionHelper.CreateAdminSessionAsync(db),
            _ => await TestSessionHelper.CreateUserSessionAsync(db),
        };

        var response = await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, $"/api/v1/chat-threads/{threadId}", token));

        response.StatusCode.Should().Be(expected);
    }

    /// <summary>
    /// #5265: the UI saves the answer of the assistant through this route, and its validator capped every role at
    /// 2000 characters. A longer answer got a 422 and was never saved; on desktop its bubble disappeared. It lives
    /// here because this class already creates threads through the endpoint.
    /// </summary>
    [Fact]
    [Trait("Issue", "5265")]
    public async Task AddMessage_AnAnswerOf32000Characters_IsSavedWhole_AndLongerAnswersOrQuestionsAre422()
    {
        var threadId = await CreateThreadAsync(agentType: null);
        var url = $"/api/v1/chat-threads/{threadId}/messages";
        var answer = new string('r', 32_000);

        var saved = await SendAsync(HttpMethod.Post, url, new { content = answer, role = "assistant" });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());

        var tooLongAnswer = await SendAsync(HttpMethod.Post, url, new { content = new string('r', 32_001), role = "assistant" });
        tooLongAnswer.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var tooLongQuestion = await SendAsync(HttpMethod.Post, url, new { content = new string('q', 2001), role = "user" });
        tooLongQuestion.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // Read back through the route: the thread is rebuilt from the database, message by message.
        var read = await _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, $"/api/v1/chat-threads/{threadId}", _token));
        read.StatusCode.Should().Be(HttpStatusCode.OK, await read.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(await read.Content.ReadAsStringAsync());
        var messages = json.RootElement.GetProperty("messages").EnumerateArray().ToList();
        messages.Should().ContainSingle("the refused requests store nothing");
        messages[0].GetProperty("role").GetString().Should().Be("assistant");
        messages[0].GetProperty("content").GetString().Should().Be(answer, "the answer comes back whole");
    }

    private async Task<List<JsonElement>> ReadMessagesAsync(Guid threadId)
    {
        var read = await _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, $"/api/v1/chat-threads/{threadId}", _token));
        read.StatusCode.Should().Be(HttpStatusCode.OK, await read.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(await read.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("messages").EnumerateArray().Select(m => m.Clone()).ToList();
    }

    /// <summary>
    /// #5231: a question, its answer cut for length, then a later turn. Returns the thread and the id of the cut answer.
    /// </summary>
    private async Task<(Guid ThreadId, Guid AnswerId)> CreateThreadWithACutAnswerAsync(string cut)
    {
        var threadId = await CreateThreadAsync(agentType: null);
        var url = $"/api/v1/chat-threads/{threadId}/messages";
        foreach (var (content, role) in new[] { ("Come si conta il punteggio?", "user"), (cut, "assistant"), ("E alla fine?", "user"), ("Vince chi ha più punti.", "assistant") })
        {
            var added = await SendAsync(HttpMethod.Post, url, new { content, role });
            added.StatusCode.Should().Be(HttpStatusCode.OK, await added.Content.ReadAsStringAsync());
        }

        var messages = await ReadMessagesAsync(threadId);
        return (threadId, messages[1].GetProperty("id").GetGuid());
    }

    /// <summary>
    /// #5231: the text of «Continua» was never saved, and reloading the thread gave back only the first half. The UI
    /// now sends the whole answer on screen to this route, which replaces the answer in the same message. It lives
    /// here because this class already creates threads through the endpoint.
    /// </summary>
    [Fact]
    [Trait("Issue", "5231")]
    public async Task ReplaceAnswer_SavesTheWholeText_InTheSameMessage_AndARetryDoesNotDoubleIt()
    {
        const string cut = "Punteggio finale:\n- **10 punti";
        const string whole = "Punteggio finale:\n- **10 punti** per ogni colore completo.";
        var (threadId, answerId) = await CreateThreadWithACutAnswerAsync(cut);
        var url = $"/api/v1/chat-threads/{threadId}/messages/{answerId}/answer";

        var first = await SendAsync(HttpMethod.Put, url, new { content = whole });
        first.StatusCode.Should().Be(HttpStatusCode.NoContent, await first.Content.ReadAsStringAsync());
        var retried = await SendAsync(HttpMethod.Put, url, new { content = whole });
        retried.StatusCode.Should().Be(HttpStatusCode.NoContent, await retried.Content.ReadAsStringAsync());

        // Read back through the route: the thread is rebuilt from the database.
        var messages = await ReadMessagesAsync(threadId);
        messages.Should().HaveCount(4, "the answer is replaced, not added");
        messages[1].GetProperty("id").GetGuid().Should().Be(answerId, "the feedback on the answer starts from its id");
        messages[1].GetProperty("sequenceNumber").GetInt32().Should().Be(1);
        messages[1].GetProperty("content").GetString().Should().Be(whole, "the retry does not double the continuation");
        messages[3].GetProperty("isInvalidated").GetBoolean().Should().BeFalse("a continuation is not the edit of a question");
        messages[3].GetProperty("content").GetString().Should().Be("Vince chi ha più punti.");
    }

    [Fact]
    [Trait("Issue", "5231")]
    public async Task ReplaceAnswer_IsRefused_ForAnotherUser_AQuestion_AMissingMessage_AndATooLongText()
    {
        const string cut = "Punteggio finale:\n- **10 punti";
        var (threadId, answerId) = await CreateThreadWithACutAnswerAsync(cut);
        var answerUrl = $"/api/v1/chat-threads/{threadId}/messages/{answerId}/answer";
        var questionId = (await ReadMessagesAsync(threadId))[0].GetProperty("id").GetGuid();

        string otherToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (_, otherToken) = await TestSessionHelper.CreateUserSessionAsync(db);
        }

        var ofAnotherUser = await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Put, answerUrl, otherToken, new { content = "altro" }));
        ofAnotherUser.StatusCode.Should().Be(HttpStatusCode.Forbidden, await ofAnotherUser.Content.ReadAsStringAsync());

        var ofAQuestion = await SendAsync(HttpMethod.Put, $"/api/v1/chat-threads/{threadId}/messages/{questionId}/answer", new { content = "altro" });
        ofAQuestion.StatusCode.Should().Be(HttpStatusCode.Conflict, await ofAQuestion.Content.ReadAsStringAsync());

        var missing = await SendAsync(HttpMethod.Put, $"/api/v1/chat-threads/{threadId}/messages/{Guid.NewGuid()}/answer", new { content = "altro" });
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound, await missing.Content.ReadAsStringAsync());

        var missingThread = await SendAsync(HttpMethod.Put, $"/api/v1/chat-threads/{Guid.NewGuid()}/messages/{answerId}/answer", new { content = "altro" });
        missingThread.StatusCode.Should().Be(HttpStatusCode.NotFound, await missingThread.Content.ReadAsStringAsync());

        var tooLong = await SendAsync(HttpMethod.Put, answerUrl, new { content = new string('r', 32_001) });
        tooLong.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await tooLong.Content.ReadAsStringAsync());

        var empty = await SendAsync(HttpMethod.Put, answerUrl, new { content = "  " });
        empty.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await empty.Content.ReadAsStringAsync());

        var messages = await ReadMessagesAsync(threadId);
        messages[0].GetProperty("content").GetString().Should().Be("Come si conta il punteggio?");
        messages[1].GetProperty("content").GetString().Should().Be(cut, "a refused request leaves the answer as it was");
    }

    private async Task<int> ThreadCountAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.ChatThreads.CountAsync();
    }

    private async Task<string?> StoredAgentTypeAsync(Guid threadId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.ChatThreads.AsNoTracking().Where(t => t.Id == threadId).Select(t => t.AgentType).SingleAsync();
    }

    [Fact]
    public async Task Create_WithARetiredId_IsRefused_AndWithAnIntent_StoresItNormalized()
    {
        var refused = await SendAsync(HttpMethod.Post, "/api/v1/chat-threads", new { gameId = _gameId, agentType = "arbitro" });

        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync());
        (await ThreadCountAsync()).Should().Be(0, "a refused creation stores nothing");

        var threadId = await CreateThreadAsync(" Tutor ");

        (await StoredAgentTypeAsync(threadId)).Should().Be("tutor", "creation stores the intent as the switch does");
    }

    [Fact]
    public async Task SwitchIntent_OnAClosedThread_Is409_AndOnAnOpenThread_ReturnsTheNewIntent()
    {
        var threadId = await CreateThreadAsync("tutor");
        var closed = await SendAsync(HttpMethod.Post, $"/api/v1/chat-threads/{threadId}/close", new { });
        closed.StatusCode.Should().Be(HttpStatusCode.OK, await closed.Content.ReadAsStringAsync());

        var refused = await SendAsync(HttpMethod.Patch, $"/api/v1/chat-threads/{threadId}/agent", new { agentType = "secca" });

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, await refused.Content.ReadAsStringAsync());
        (await StoredAgentTypeAsync(threadId)).Should().Be("tutor", "a refused switch leaves the intent as it was");

        var reopened = await SendAsync(HttpMethod.Post, $"/api/v1/chat-threads/{threadId}/reopen", new { });
        reopened.StatusCode.Should().Be(HttpStatusCode.OK, await reopened.Content.ReadAsStringAsync());

        var switched = await SendAsync(HttpMethod.Patch, $"/api/v1/chat-threads/{threadId}/agent", new { agentType = "secca" });

        switched.StatusCode.Should().Be(HttpStatusCode.OK, await switched.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(await switched.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("agentType").GetString().Should().Be("secca");
        (await StoredAgentTypeAsync(threadId)).Should().Be("secca");
    }

    /// <summary>
    /// #5367: the web puts the answer of the rename in place of the thread it holds. It came without the intent, so a
    /// «Tutor» conversation read «Stile: Auto» after «Rinomina» while the server kept answering in Tutor. It lives here
    /// because the other two routes that answer with the intent are tested here.
    /// </summary>
    [Fact]
    [Trait("Issue", "5367")]
    public async Task Rename_AnswersWithTheIntentOfTheThread()
    {
        var threadId = await CreateThreadAsync("tutor");

        var renamed = await SendAsync(HttpMethod.Patch, $"/api/v1/chat-threads/{threadId}", new { title = "Seguaci" });

        renamed.StatusCode.Should().Be(HttpStatusCode.OK, await renamed.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(await renamed.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("title").GetString().Should().Be("Seguaci");
        json.RootElement.GetProperty("agentType").GetString()
            .Should().Be("tutor", "a rename does not change the intent");
        (await StoredAgentTypeAsync(threadId)).Should().Be("tutor");
    }

    private async Task<HttpResponseMessage> SendJsonAsync(string method, string url, string? json)
    {
        using var request = TestSessionHelper.CreateAuthenticatedRequest(new HttpMethod(method), url, _token);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return await _client.SendAsync(request);
    }

    /// <summary>
    /// #5401 (#2568): every route on a thread answers 404 for a thread that is not there. This was green before the
    /// fix too. Most endpoints read the thread before sending the command, and the handlers' own
    /// <c>InvalidOperationException</c> became a 404 only because the middleware matches «not found» in its text. The
    /// <c>PUT</c> and the <c>DELETE</c> of a message have no read in the endpoint, so for them the 404 comes from the
    /// handler alone: with any other text it was a 500. The handlers now throw <c>NotFoundException</c>, a 404 by its
    /// type, and this pins the contract so that a return to the text match shows up here.
    /// </summary>
    [Theory]
    [Trait("Issue", "5401")]
    [InlineData("GET", "", null)]
    [InlineData("PATCH", "", """{"title":"Seguaci"}""")]
    [InlineData("PATCH", "/agent", """{"agentType":"tutor"}""")]
    [InlineData("POST", "/close", null)]
    [InlineData("POST", "/reopen", null)]
    [InlineData("GET", "/export", null)]
    [InlineData("POST", "/messages", """{"content":"Come si conta il punteggio?","role":"user"}""")]
    [InlineData("PUT", "/messages/{messageId}", """{"content":"Come si conta il punteggio?"}""")]
    [InlineData("PUT", "/messages/{messageId}/answer", """{"content":"Vince chi ha più punti."}""")]
    [InlineData("DELETE", "/messages/{messageId}", null)]
    public async Task AThreadThatIsNotThere_Is404_OnEveryThreadRoute(string method, string path, string? json)
    {
        var url = $"/api/v1/chat-threads/{Guid.NewGuid()}{path.Replace("{messageId}", Guid.NewGuid().ToString(), StringComparison.Ordinal)}";

        var response = await SendJsonAsync(method, url, json);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// #5401: the deletion of a thread is idempotent. A thread that is not there answers 204, as one that was just
    /// deleted, so the second of two tabs that delete the same conversation gets no error.
    /// </summary>
    [Fact]
    [Trait("Issue", "5401")]
    public async Task DeletingAThreadThatIsNotThere_Is204()
    {
        var response = await SendJsonAsync("DELETE", $"/api/v1/chat-threads/{Guid.NewGuid()}", json: null);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// #5401 (#2568): a message that is not there, in a thread of the caller, is a 404 on the <c>PUT</c> and the
    /// <c>DELETE</c> of a message, and the refused request leaves the thread as it was. This was green before the fix
    /// too: the handlers threw a <c>KeyNotFoundException</c>, which the middleware also maps to 404. The type they throw
    /// now, <c>NotFoundException("ChatMessage", id)</c>, is pinned by the unit tests of the two handlers, not here.
    /// </summary>
    [Theory]
    [Trait("Issue", "5401")]
    [InlineData("PUT", """{"content":"Come si conta il punteggio?"}""")]
    [InlineData("DELETE", null)]
    public async Task AMessageThatIsNotThere_Is404(string method, string? json)
    {
        var threadId = await CreateThreadAsync(agentType: null);
        var added = await SendAsync(HttpMethod.Post, $"/api/v1/chat-threads/{threadId}/messages", new { content = "Chi inizia?", role = "user" });
        added.StatusCode.Should().Be(HttpStatusCode.OK, await added.Content.ReadAsStringAsync());

        var response = await SendJsonAsync(method, $"/api/v1/chat-threads/{threadId}/messages/{Guid.NewGuid()}", json);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync());
        var messages = await ReadMessagesAsync(threadId);
        messages.Should().ContainSingle("a refused request leaves the thread as it was");
        messages[0].GetProperty("content").GetString().Should().Be("Chi inizia?");
        messages[0].GetProperty("isDeleted").GetBoolean().Should().BeFalse();
    }
}
