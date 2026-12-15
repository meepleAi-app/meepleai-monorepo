using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Reranking;
using Api.Infrastructure;
using Api.Models;
using Api.Services;
using Api.Services.LlmClients;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Xunit;
using static Api.Tests.Integration.KnowledgeBase.QaStreamTestKit;

namespace Api.Tests.Integration.KnowledgeBase;

/// <summary>
/// La fixture di <see cref="StreamQaSseContractCharacterizationTests"/>: host per classe, database
/// per test (#4050). I doppi stanno ai MARGINI del sistema — embedding, reranker, LLM, cache — e
/// tutto il resto gira davvero: cancello d'accesso, controllo dei documenti pronti, i due bracci
/// del recupero su pgvector e full-text, la fusione, il tier di copyright, la serializzazione SSE.
/// È questo che permette al test di restare lo stesso quando la fetta 5 sposta l'handler sulla
/// pipeline unica.
/// </summary>
public sealed class StreamQaSseContractHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "qa_stream_sse")
{
    // #4389: il gettone di «Continua» su un Redis vero (vedi ContinuationTokensOnRealRedis).
    private readonly string _redisAddress = shared.RedisConnectionString;
    private StackExchange.Redis.IConnectionMultiplexer? _redis;

    private StackExchange.Redis.IConnectionMultiplexer Redis =>
        _redis ??= StackExchange.Redis.ConnectionMultiplexer.Connect(_redisAddress);

    internal ScriptedLlmService Llm { get; } = new();
    internal InMemoryAiResponseCache Cache { get; } = new();

    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ILlmService>();
            services.AddSingleton<ILlmService>(Llm);

            services.RemoveAll<IAiResponseCacheService>();
            services.AddSingleton<IAiResponseCacheService>(Cache);

            services.RemoveAll<ICrossEncoderReranker>();
            services.AddSingleton<ICrossEncoderReranker, PassThroughReranker>();

            // La factory registra un vettore nullo: il coseno con un vettore nullo non è definito,
            // e il braccio vettoriale non troverebbe niente. Qui la domanda punta sull'asse 0.
            services.RemoveAll<IEmbeddingService>();
            services.AddScoped<IEmbeddingService>(_ => QueryVectorEmbeddings.Create());
            ContinuationTokensOnRealRedis.Register(services, () => Redis);
        }));
}

/// <summary>
/// Fetta 5 di ADR-095 (#4168), caratterizzazione prima dello spostamento: il contratto SSE di
/// <c>POST /api/v1/agents/qa/stream</c> com'è OGGI, scritto prima che l'handler passi sulla
/// pipeline unica e verde prima e dopo il passaggio. Senza, un cambio che l'utente vede — l'ordine
/// degli eventi, la forma di una citazione, il replay dalla cache — passerebbe con tutti i test verdi.
/// </summary>
/// <remarks>
/// <para>
/// Fissa ciò che il client legge (<c>chatClient.qaStream</c> e <c>ChatThreadView.runQaStream</c>):
/// l'involucro <c>{type, data, timestamp}</c> con <c>type</c> numerico, l'ordine dei tipi, le chiavi
/// di ciascun <c>data</c>. Sui valori fissa solo quelli che hanno un significato per il client
/// (messaggi di stato, codici d'errore, testo dei token); i contatori di <c>Complete</c> no, perché
/// <c>completionTokens</c> oggi conta i chunk e non i token, ed è un difetto da correggere, non un
/// contratto. Le chiavi in più restano ammesse: il filo è additivo (D-4 di SP-C). Con una eccezione, voluta
/// (#5367, D5): una citazione dice dove nel manuale, mai cosa c'è scritto, quindi non ha la chiave <c>text</c>.
/// </para>
/// <para>
/// Fuori dall'ambito: le domande di follow-up (evento 8), che non vengono dall'handler ma
/// dall'endpoint, con una seconda chiamata LLM. Le richieste passano <c>generateFollowUps=false</c>.
/// </para>
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "4168")]
public sealed class StreamQaSseContractCharacterizationTests
    : IClassFixture<StreamQaSseContractHostFixture>, IAsyncLifetime
{
    private const int StateUpdate = (int)StreamingEventType.StateUpdate;
    private const int Citations = (int)StreamingEventType.Citations;
    private const int Complete = (int)StreamingEventType.Complete;
    private const int Error = (int)StreamingEventType.Error;
    private const int Token = (int)StreamingEventType.Token;
    private const int InlineCitation = (int)StreamingEventType.InlineCitation;
    private const int ContinuationAvailable = (int)StreamingEventType.ContinuationAvailable;

    private readonly StreamQaSseContractHostFixture _hostFixture;
    private HttpClient _client = null!;
    private string _token = null!;
    private Guid _userId;
    private Guid _gameId;
    private Guid _pdfId;

    public StreamQaSseContractCharacterizationTests(StreamQaSseContractHostFixture hostFixture)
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
    public async Task FreshAnswer_StreamsTheEventsInContractOrder()
    {
        await SeedRulebookAsync(uploadedByAsker: false);
        _hostFixture.Llm.Script = Answer("Yes,", " at the", " start.");

        var events = await StreamQaAsync(Question);

        TypesOf(events).Should().Equal(StateUpdate, Citations, StateUpdate, Token, Token, Token, Complete);
        events.Should().AllSatisfy(e => KeysOf(e).Should().BeEquivalentTo("type", "data", "timestamp"));

        events[0].GetProperty("data").GetProperty("message").GetString().Should().Be("Searching knowledge base...");
        events[2].GetProperty("data").GetProperty("message").GetString().Should().Be("Generating answer...");
        string.Concat(events.Where(e => TypeOf(e) == Token)
                .Select(e => e.GetProperty("data").GetProperty("token").GetString()))
            .Should().Be("Yes, at the start.");

        var complete = events[^1].GetProperty("data");
        KeysOf(complete).Should().Contain(["totalTokens", "confidence", "groundingStatus"]);
        complete.GetProperty("groundingStatus").GetString().Should().Be("Grounded");
        complete.GetProperty("confidence").GetDouble().Should().BeInRange(0, 1);
    }

    [Fact]
    public async Task Citations_HaveTheShapeTheChatReads_WithoutTheRulebookText_AndNoRegionsOnAProtectedRulebook()
    {
        await SeedRulebookAsync(uploadedByAsker: false);
        _hostFixture.Llm.Script = Answer("Five.");

        var events = await StreamQaAsync(Question);

        var citations = CitationsOf(events);
        citations.Should().NotBeEmpty();
        citations.Should().AllSatisfy(c =>
        {
            KeysOf(c).Should().Contain(["source", "page", "line", "score"]);
            // #5367 (D5): una citazione dice dove, mai cosa c'è scritto. Il testo del manuale non viaggia sul filo.
            KeysOf(c).Should().NotContain("text");
            KeysOf(c).Should().NotContain(["regions", "charStart", "charEnd"],
                "le regioni sono riservate al tier Full: disegnarle su un manuale protetto è una fuga (DA-4)");
            c.GetProperty("source").GetString().Should().Be($"PDF:{_pdfId}");
            c.GetProperty("line").GetInt32().Should().Be(0);
            c.GetProperty("score").ValueKind.Should().Be(JsonValueKind.Number);
        });

        citations[0].GetProperty("page").GetInt32().Should().Be(SetupChunkPage);
        events.Single(e => TypeOf(e) == Citations).GetRawText()
            .Should().NotContain(SetupChunkText).And.NotContain(ScoringChunkText);
    }

    [Fact]
    public async Task Citations_CarryRegions_WhenTheAskerUploadedTheRulebookAndOwnsTheGame()
    {
        await SeedRulebookAsync(uploadedByAsker: true);
        _hostFixture.Llm.Script = Answer("Five.");

        var events = await StreamQaAsync(Question);

        var first = CitationsOf(events)[0];
        KeysOf(first).Should().NotContain("text", "le regioni dicono dove sta il passo, non cosa dice (#5367)");
        first.GetProperty("charStart").GetInt32().Should().Be(100);
        first.GetProperty("charEnd").GetInt32().Should().Be(100 + SetupChunkText.Length);
        var region = first.GetProperty("regions").EnumerateArray().Should().ContainSingle().Which;
        KeysOf(region).Should().BeEquivalentTo("page", "x", "y", "width", "height");
        region.GetProperty("page").GetInt32().Should().Be(SetupChunkPage);
    }

    [Fact]
    public async Task AnswerQuotingTheRulebook_AddsInlineCitationsAfterComplete()
    {
        await SeedRulebookAsync(uploadedByAsker: false);
        _hostFixture.Llm.Script = Answer(SetupChunkText);

        var events = await StreamQaAsync(Question);

        TypesOf(events).TakeLast(2).Should().Equal(Complete, InlineCitation);
        var match = events[^1].GetProperty("data").GetProperty("citations").EnumerateArray()
            .Should().ContainSingle().Which;
        KeysOf(match).Should().BeEquivalentTo(
            "startOffset", "endOffset", "snippetIndex", "pageNumber", "pdfDocumentId", "confidence");
        match.GetProperty("pdfDocumentId").GetString().Should().Be(_pdfId.ToString());
        match.GetProperty("pageNumber").GetInt32().Should().Be(SetupChunkPage);
    }

    /// <summary>
    /// #5367 (D5): il testo del manuale esce dal filo, non dal server. Il matcher in linea lo legge per posizionare le
    /// citazioni nella risposta, e il registro che il drill admin mostra lo conserva fra i passaggi recuperati. Se uno
    /// dei due lo perdesse, togliere il testo dalla chat avrebbe tolto anche il resto.
    /// </summary>
    [Fact]
    public async Task TheRulebookText_StaysOnTheServer_ForTheMatcherAndTheAdminDrill()
    {
        await SeedRulebookAsync(uploadedByAsker: false);
        _hostFixture.Llm.Script = Answer(SetupChunkText);

        var events = await StreamQaAsync(Question);

        TypesOf(events).Should().Contain(InlineCitation, "il matcher ha confrontato la risposta col testo del passaggio");
        CitationsOf(events).Should().AllSatisfy(c => KeysOf(c).Should().NotContain("text"));

        var chunks = await TheLoggedChunksAsync();
        chunks.Select(c => c.GetProperty("text").GetString()).Should().Contain(SetupChunkText);
    }

    [Fact]
    public async Task TruncatedAnswer_OffersAContinuationAfterComplete()
    {
        await SeedRulebookAsync(uploadedByAsker: false);
        _hostFixture.Llm.Script = AnswerEndingWith("length", "Each player", " draws");

        var events = await StreamQaAsync(Question);

        TypesOf(events).TakeLast(2).Should().Equal(Complete, ContinuationAvailable);
        var data = events[^1].GetProperty("data");
        KeysOf(data).Should().BeEquivalentTo("continuationToken", "reason");
        data.GetProperty("reason").GetString().Should().Be("max_tokens_reached");

        // #4389: il contratto del gettone è cambiato apposta. Era il base64 di un JSON con gameId,
        // originalQuery, partialAnswer e threadId, che la rotta decodificava senza verifiche; ora è un
        // id opaco, e ciò che serve a proseguire sta sul server. Il client lo rimanda com'è.
        var token = data.GetProperty("continuationToken").GetString();
        token.Should().MatchRegex("^[0-9a-f]{64}$");
        token.Should().NotContain("Each player draws");
    }

    [Fact]
    public async Task RepeatedQuestion_IsReplayedFromTheCache_WithoutRegionsAndWithoutCallingTheLlm()
    {
        await SeedRulebookAsync(uploadedByAsker: true);
        _hostFixture.Llm.Script = Answer("Five cards", " each.");

        var first = await StreamQaAsync(Question);
        CitationsOf(first)[0].TryGetProperty("regions", out _).Should().BeTrue("la prima risposta è fresca e il tier è Full");

        var replay = await StreamQaAsync(Question);

        _hostFixture.Llm.StreamCalls.Should().Be(1, "la seconda risposta viene dalla cache");
        TypesOf(replay).Should().Equal(StateUpdate, Citations, Token, Token, Token, Complete);
        replay[0].GetProperty("data").GetProperty("message").GetString().Should().Be("Retrieved from cache");
        // La cache è indicizzata per (gioco, domanda), non per utente: le regioni di una risposta
        // Full non si riservono a chi potrebbe non averne diritto.
        CitationsOf(replay).Should().AllSatisfy(c => KeysOf(c).Should().NotContain(["regions", "charStart", "charEnd"]));
        // #5367 (D5): anche la risposta dalla cache dice dove, non cosa. La cache tiene il testo, il filo no.
        CitationsOf(replay).Should().AllSatisfy(c => KeysOf(c).Should().NotContain("text"));
        // Il replay simula lo streaming parola per parola.
        string.Concat(replay.Where(e => TypeOf(e) == Token)
                .Select(e => e.GetProperty("data").GetProperty("token").GetString()))
            .Should().Be("Five cards each.");
        replay[^1].GetProperty("data").GetProperty("groundingStatus").GetString().Should().Be("Grounded");
    }

    [Fact]
    public async Task GatewayRefusal_EndsTheStreamWithTheGatewayCode_AndNoComplete()
    {
        await SeedRulebookAsync(uploadedByAsker: false);
        _hostFixture.Llm.Script =
        [
            new StreamChunk(null, ErrorCode: "LLM_BUDGET_EXHAUSTED", ErrorMessage: "Daily AI budget reached."),
        ];

        var events = await StreamQaAsync(Question);

        TypesOf(events).Should().Equal(StateUpdate, Citations, StateUpdate, Error);
        var error = events[^1].GetProperty("data");
        KeysOf(error).Should().BeEquivalentTo("errorMessage", "errorCode");
        error.GetProperty("errorCode").GetString().Should().Be("LLM_BUDGET_EXHAUSTED");
        error.GetProperty("errorMessage").GetString().Should().Be("Daily AI budget reached.");
        _hostFixture.Cache.Count.Should().Be(0, "un rifiuto non è una risposta da riservire");
    }

    [Fact]
    public async Task BlankQuestion_IsRejectedBeforeAnyRetrieval()
    {
        await SeedRulebookAsync(uploadedByAsker: false);

        var events = await StreamQaAsync("   ");

        TypesOf(events).Should().Equal(Error);
        events[0].GetProperty("data").GetProperty("errorCode").GetString().Should().Be("INVALID_QUERY");
        _hostFixture.Llm.StreamCalls.Should().Be(0);
    }

    // ─── Seed e richiesta ───────────────────────────────────────────────────────

    /// <summary>Un manuale indicizzato del gioco, come lo scrive <see cref="QaStreamTestKit"/>.</summary>
    private async Task SeedRulebookAsync(bool uploadedByAsker) =>
        _pdfId = await QaStreamTestKit.SeedRulebookAsync(
            _hostFixture.Factory.Services, _gameId, _userId, uploadedByAsker, Ct);

    private Task<List<JsonElement>> StreamQaAsync(string query) =>
        QaStreamTestKit.StreamQaAsync(
            _client, _token, new { gameId = _gameId.ToString(), query }, followUps: false, Ct);

    private static List<JsonElement> CitationsOf(IEnumerable<JsonElement> events) =>
        events.Single(e => TypeOf(e) == Citations)
            .GetProperty("data").GetProperty("citations").EnumerateArray().ToList();

    /// <summary>
    /// I passaggi che la rotta ha registrato per la richiesta dell'utente (<c>ai_request_logs.ChunksJson</c>, ciò che
    /// il drill admin rilegge). La rotta registra dopo aver chiuso lo stream: la riga è l'osservabile da aspettare.
    /// </summary>
    private async Task<List<JsonElement>> TheLoggedChunksAsync()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            using (var scope = _hostFixture.Factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
                var logged = await db.AiRequestLogs.AsNoTracking()
                    .Where(l => l.UserId == _userId && l.Endpoint == "qa-stream")
                    .Select(l => l.ChunksJson)
                    .SingleOrDefaultAsync(Ct);
                if (logged is not null)
                {
                    using var chunks = JsonDocument.Parse(logged);
                    return chunks.RootElement.EnumerateArray().Select(c => c.Clone()).ToList();
                }
            }

            DateTime.UtcNow.Should().BeBefore(deadline, "la rotta registra la richiesta quando ha finito con lo stream");
            await Task.Delay(TimeSpan.FromMilliseconds(100), Ct);
        }
    }
}

/// <summary>
/// Un LLM a copione: lo stream restituisce i chunk di <see cref="Script"/>, conta le chiamate e tiene il prompt utente
/// di ciascuna.
/// </summary>
internal sealed class ScriptedLlmService : ILlmService
{
    private readonly object _promptsLock = new();
    private readonly List<string> _userPrompts = [];
    private int _streamCalls;

    public IReadOnlyList<StreamChunk> Script { get; set; } = [];

    public int StreamCalls => Volatile.Read(ref _streamCalls);

    /// <summary>
    /// #5367: atteso prima di ogni chunk, con l'indice del chunk e l'annullamento della richiesta. Serve a fermare lo
    /// stream a metà: un'attesa sull'annullamento finisce quando il client se ne va.
    /// </summary>
    public Func<int, CancellationToken, Task>? BeforeChunk { get; set; }

    /// <summary>
    /// #5367: le domande che il modello restituisce quando gli si chiede il JSON dei follow-up
    /// (<c>GenerateFollowUpQuestionsQueryHandler</c>). Con null, o per ogni altro tipo di JSON, il modello non risponde.
    /// </summary>
    public IReadOnlyList<string>? FollowUps { get; set; }

    /// <summary>#5367: il <c>userPrompt</c> di ogni chiamata a <see cref="GenerateCompletionStreamAsync"/>, in ordine.</summary>
    public IReadOnlyList<string> UserPrompts
    {
        get
        {
            lock (_promptsLock)
            {
                return [.. _userPrompts];
            }
        }
    }

    public void Reset()
    {
        Script = [];
        BeforeChunk = null;
        FollowUps = null;
        lock (_promptsLock)
        {
            _userPrompts.Clear();
        }

        Interlocked.Exchange(ref _streamCalls, 0);
    }

    public async IAsyncEnumerable<StreamChunk> GenerateCompletionStreamAsync(
        string systemPrompt, string userPrompt,
        RequestSource source = RequestSource.Manual,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        Interlocked.Increment(ref _streamCalls);
        lock (_promptsLock)
        {
            _userPrompts.Add(userPrompt);
        }

        var index = 0;
        foreach (var chunk in Script)
        {
            ct.ThrowIfCancellationRequested();
            if (BeforeChunk is { } beforeChunk)
            {
                await beforeChunk(index, ct);
            }

            await Task.Yield();
            yield return chunk;
            index++;
        }
    }

    public Task<LlmCompletionResult> GenerateCompletionAsync(
        string systemPrompt, string userPrompt,
        RequestSource source = RequestSource.Manual, CancellationToken ct = default)
        => Task.FromResult(LlmCompletionResult.CreateFailure("Not scripted"));

    public Task<T?> GenerateJsonAsync<T>(
        string systemPrompt, string userPrompt,
        RequestSource source = RequestSource.Manual, CancellationToken ct = default) where T : class
    {
        // Due tipi si chiamano FollowUpQuestionsDto, e questo file ha `using Api.Models;`: quello che il gestore chiede
        // al modello è l'altro, e si scrive col nome completo (A-13).
        if (typeof(T) == typeof(Api.BoundedContexts.KnowledgeBase.Application.Queries.FollowUpQuestionsDto)
            && FollowUps is { } followUps)
        {
            var dto = new Api.BoundedContexts.KnowledgeBase.Application.Queries.FollowUpQuestionsDto
            {
                Questions = [.. followUps],
            };
            return Task.FromResult<T?>(dto as T);
        }

        return Task.FromResult<T?>(null);
    }

    public Task<LlmCompletionResult> GenerateMultimodalCompletionAsync(
        IReadOnlyList<LlmMessage> messages,
        RequestSource source = RequestSource.Manual, CancellationToken ct = default)
        => Task.FromResult(LlmCompletionResult.CreateFailure("Not scripted"));

    public async IAsyncEnumerable<StreamChunk> GenerateMultimodalCompletionStreamAsync(
        IReadOnlyList<LlmMessage> messages,
        RequestSource source = RequestSource.Manual,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.CompletedTask;
        yield break;
    }

    public Task<LlmCompletionResult> GenerateCompletionWithModelAsync(
        string explicitModel, string systemPrompt, string userPrompt,
        RequestSource source = RequestSource.Manual, int? maxTokens = null, CancellationToken ct = default)
        => Task.FromResult(LlmCompletionResult.CreateFailure("Not scripted"));
}

/// <summary>
/// Una cache in memoria che passa per JSON come la cache vera passa per Redis: un campo che non
/// sopravvive alla serializzazione non sopravvive nemmeno qui.
/// </summary>
internal sealed class InMemoryAiResponseCache : IAiResponseCacheService
{
    private readonly ConcurrentDictionary<string, string> _entries = new(StringComparer.Ordinal);

    public int Count => _entries.Count;

    public void Clear() => _entries.Clear();

    public Task<T?> GetAsync<T>(string cacheKey, CancellationToken ct = default) where T : class =>
        Task.FromResult(_entries.TryGetValue(cacheKey, out var json) ? JsonSerializer.Deserialize<T>(json) : null);

    public Task SetAsync<T>(string cacheKey, T response, int ttlSeconds = 86400, CancellationToken ct = default)
        where T : class
    {
        _entries[cacheKey] = JsonSerializer.Serialize(response);
        return Task.CompletedTask;
    }

    public string GenerateQaCacheKey(string gameId, string query) => $"qa:{gameId}:{query}";

    public string GenerateExplainCacheKey(string gameId, string topic) => $"explain:{gameId}:{topic}";

    public string GenerateSetupCacheKey(string gameId) => $"setup:{gameId}";

    public Task InvalidateGameAsync(string gameId, CancellationToken ct = default)
    {
        foreach (var key in _entries.Keys.Where(k => k.Contains(gameId, StringComparison.Ordinal)))
            _entries.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task InvalidateEndpointAsync(string gameId, AiCacheEndpoint endpoint, CancellationToken ct = default) =>
        InvalidateGameAsync(gameId, ct);

    public Task InvalidateByCacheTagAsync(string tag, CancellationToken ct = default) => Task.CompletedTask;

    public Task<CacheStats> GetCacheStatsAsync(string? gameId = null, CancellationToken ct = default) =>
        Task.FromResult(new CacheStats());

    public Task RecordCacheAccessAsync(string gameId, string questionHash, bool isHit, CancellationToken ct = default) =>
        Task.CompletedTask;
}

/// <summary>Un reranker che non riordina: lascia l'ordine della fusione e taglia ai primi K.</summary>
internal sealed class PassThroughReranker : ICrossEncoderReranker
{
    public Task<RerankResult> RerankAsync(
        string query, IReadOnlyList<RerankChunk> chunks, int? topK = null, CancellationToken cancellationToken = default)
    {
        var kept = chunks
            .Take(topK ?? chunks.Count)
            .Select(c => new RerankedChunk(c.Id, c.Content, c.OriginalScore, c.OriginalScore, c.Metadata))
            .ToList();
        return Task.FromResult(new RerankResult(kept, "pass-through", 0));
    }

    public Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
}

/// <summary>Embedding della domanda: un vettore unitario sull'asse 0, a 768 dimensioni come la colonna.</summary>
internal static class QueryVectorEmbeddings
{
    public const int Dimensions = 768;

    public static float[] Axis(float first, float second)
    {
        var vector = new float[Dimensions];
        vector[0] = first;
        vector[1] = second;
        return vector;
    }

    public static IEmbeddingService Create()
    {
        var success = EmbeddingResult.CreateSuccess(new List<float[]> { Axis(1f, 0f) });
        var mock = new Mock<IEmbeddingService>();
        mock.Setup(s => s.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(success);
        mock.Setup(s => s.GenerateEmbeddingAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(success);
        mock.Setup(s => s.GenerateEmbeddingAsync(
                It.IsAny<string>(), It.IsAny<EmbeddingPurpose>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(success);
        mock.Setup(s => s.GenerateEmbeddingAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<EmbeddingPurpose>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(success);
        return mock.Object;
    }
}
