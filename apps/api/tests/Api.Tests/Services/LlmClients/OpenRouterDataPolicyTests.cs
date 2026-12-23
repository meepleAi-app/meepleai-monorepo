using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Api.BoundedContexts.Administration.Infrastructure.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.Services;
using Api.Services.LlmClients;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.Services.LlmClients;

/// <summary>
/// #5476 D1: ogni richiesta di generazione diretta a OpenRouter chiede solo endpoint a conservazione zero
/// (<c>provider.zdr</c>) che non trattengono i dati per sé (<c>provider.data_collection = deny</c>). Con le due
/// preferenze OpenRouter non instrada verso un endpoint che non le rispetta: se non ne trova, rifiuta la richiesta.
/// </summary>
/// <remarks>
/// Il criterio è il corpo che arriva al gestore HTTP, non il costruttore della richiesta: si chiama ogni metodo di
/// <see cref="ILlmClient"/> che manda un corpo. <see cref="EveryMethodOfTheInterface_IsCalledHereOrDeclaredWithoutBody"/>
/// tiene l'elenco completo: un metodo nuovo dell'interfaccia lo fa fallire finché qui non ha una riga. DeepSeek
/// condivide con OpenRouter la chat con strumenti (<see cref="OpenAiToolPayload"/>), quindi lo stesso elenco prova
/// anche il verso opposto: le preferenze di OpenRouter non vanno a DeepSeek.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5476")]
public sealed class OpenRouterDataPolicyTests
{
    private const string OpenRouterModel = "meta-llama/llama-3.3-70b-instruct";
    private const string DeepSeekModel = "deepseek-flash";

    private static readonly JsonElement ToolSchema =
        JsonDocument.Parse("""{"type":"object","properties":{"giocatore":{"type":"string"}}}""").RootElement;

    /// <summary>Ogni metodo dell'interfaccia che manda un corpo, con una chiamata che arriva alla richiesta HTTP.</summary>
    private static readonly IReadOnlyDictionary<string, Func<ILlmClient, string, CancellationToken, Task>> Calls =
        new Dictionary<string, Func<ILlmClient, string, CancellationToken, Task>>(StringComparer.Ordinal)
        {
            ["GenerateCompletionAsync(String, String, String, Double, Int32, CancellationToken)"] = (client, model, ct) =>
                client.GenerateCompletionAsync(model, "Sei l'arbitro.", "Quanti punti fa Marco?", 0.2, 100, ct),
            ["GenerateCompletionStreamAsync(String, String, String, Double, Int32, CancellationToken)"] = (client, model, ct) =>
                DrainAsync(client.GenerateCompletionStreamAsync(model, "Sei l'arbitro.", "Quanti punti fa Marco?", 0.2, 100, ct), ct),
            ["GenerateCompletionAsync(String, IReadOnlyList<LlmMessage>, Double, Int32, CancellationToken)"] = (client, model, ct) =>
                client.GenerateCompletionAsync(model, [LlmMessage.FromText("user", "Quanti punti fa Marco?")], 0.2, 100, ct),
            ["GenerateCompletionStreamAsync(String, IReadOnlyList<LlmMessage>, Double, Int32, CancellationToken)"] = (client, model, ct) =>
                DrainAsync(client.GenerateCompletionStreamAsync(model, [LlmMessage.FromText("user", "Quanti punti fa Marco?")], 0.2, 100, ct), ct),
            ["ChatAsync(String, IReadOnlyList<LlmChatMessage>, IReadOnlyList<LlmToolDefinition>, Double, Int32, CancellationToken)"] = (client, model, ct) =>
                client.ChatAsync(model, [new LlmChatMessage(LlmChatRoles.User, "Marco fa 5 punti")],
                    [new LlmToolDefinition("proponi_punteggio", "Propone un punteggio", ToolSchema)], 0.2, 100, ct),
        };

    /// <summary>I metodi dell'interfaccia che non mandano un corpo, con il motivo.</summary>
    private static readonly IReadOnlyDictionary<string, string> WithoutBody = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["SupportsModel(String)"] = "decide dal nome del modello, nessuna richiesta",
        ["CheckHealthAsync(CancellationToken)"] = "una GET senza corpo su /models (o sul saldo)",
    };

    public static TheoryData<string> CallNames() => new(Calls.Keys);

    [Theory]
    [MemberData(nameof(CallNames))]
    public async Task OpenRouter_EveryGenerationRequest_AsksForZeroRetentionAndNoDataCollection(string call)
    {
        var handler = new RecordingHandler();

        await Calls[call](CreateOpenRouterClient(handler), OpenRouterModel, TestContext.Current.CancellationToken);

        var request = handler.Requests.Should().ContainSingle("the call reaches OpenRouter once").Subject;
        request.Path.Should().Be("/api/v1/chat/completions");
        using var body = JsonDocument.Parse(request.Body);
        body.RootElement.TryGetProperty("provider", out var provider).Should().BeTrue("the routing preferences travel in provider");
        provider.GetProperty("zdr").ValueKind.Should().Be(JsonValueKind.True);
        provider.GetProperty("data_collection").GetString().Should().Be("deny");
    }

    [Theory]
    [MemberData(nameof(CallNames))]
    public async Task DeepSeek_NoRequest_CarriesTheOpenRouterPreferences(string call)
    {
        var handler = new RecordingHandler();

        await Calls[call](CreateDeepSeekClient(handler), DeepSeekModel, TestContext.Current.CancellationToken);

        var request = handler.Requests.Should().ContainSingle("the call reaches DeepSeek once").Subject;
        using var body = JsonDocument.Parse(request.Body);
        body.RootElement.TryGetProperty("provider", out _).Should().BeFalse(
            "provider is an OpenRouter routing field: DeepSeek has no use for it");
    }

    [Fact]
    public void EveryMethodOfTheInterface_IsCalledHereOrDeclaredWithoutBody()
    {
        var methods = typeof(ILlmClient).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => !m.IsSpecialName)
            .Select(Signature)
            .ToList();

        methods.Should().OnlyHaveUniqueItems("two methods with the same row would share one call");
        Calls.Keys.Intersect(WithoutBody.Keys, StringComparer.Ordinal).Should().BeEmpty("a method either sends a body or does not");
        methods.Except(Calls.Keys.Concat(WithoutBody.Keys), StringComparer.Ordinal).Should().BeEmpty(
            "a new method of ILlmClient needs a row here: in Calls if it sends a body to the provider, in WithoutBody if not");
        Calls.Keys.Concat(WithoutBody.Keys).Except(methods, StringComparer.Ordinal).Should().BeEmpty(
            "a row names a method the interface no longer has");
    }

    private static string Signature(MethodInfo method) =>
        $"{method.Name}({string.Join(", ", method.GetParameters().Select(p => TypeName(p.ParameterType)))})";

    private static string TypeName(Type type) =>
        type.IsGenericType
            ? $"{type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>"
            : type.Name;

    private static async Task DrainAsync(IAsyncEnumerable<StreamChunk> stream, CancellationToken ct)
    {
        await foreach (var _ in stream.WithCancellation(ct))
        {
        }
    }

    private static OpenRouterLlmClient CreateOpenRouterClient(RecordingHandler handler) =>
        new(Factory(handler), Credentials(OpenRouterLlmClient.ProviderKey), Mock.Of<ILlmCostCalculator>(),
            NullLogger<OpenRouterLlmClient>.Instance);

    private static DeepSeekLlmClient CreateDeepSeekClient(RecordingHandler handler) =>
        new(Factory(handler), Credentials(DeepSeekLlmClient.ProviderKey), Mock.Of<ILlmCostCalculator>(),
            NullLogger<DeepSeekLlmClient>.Instance);

    private static IHttpClientFactory Factory(RecordingHandler handler)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));
        return factory.Object;
    }

    private static IServiceScopeFactory Credentials(string providerKey)
    {
        var resolver = new Mock<IProviderCredentialResolver>();
        resolver.Setup(r => r.ResolveAsync(providerKey, It.IsAny<CancellationToken>())).ReturnsAsync("sk-test-fake-key");
        var services = new ServiceCollection();
        services.AddSingleton(resolver.Object);
        return services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
    }

    /// <summary>
    /// Registra ogni richiesta e risponde 400: non si ritenta, quindi ogni chiamata manda una sola richiesta, e il
    /// corpo è già stato letto quando il client interpreta la risposta.
    /// </summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<(string Path, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!.AbsolutePath, body));
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"error":{"message":"test"}}""", Encoding.UTF8, "application/json"),
            };
        }
    }
}
