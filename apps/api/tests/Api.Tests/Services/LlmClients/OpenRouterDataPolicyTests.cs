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
/// #5476 D1: ogni richiesta di generazione che l'API manda a OpenRouter porta le due preferenze di instradamento,
/// <c>provider.zdr = true</c> e <c>provider.data_collection = deny</c>. Questi test fissano che le porti, non cosa ne
/// fa OpenRouter: cosa la richiesta da sola non garantisce (la Safety Retention, che si esclude solo dall'account) è
/// scritto su <see cref="OpenRouterDataPolicy"/>.
/// </summary>
/// <remarks>
/// Il criterio è il corpo che arriva al gestore HTTP, non il costruttore della richiesta: si chiama ogni metodo che
/// manda un corpo, di ogni interfaccia che un client implementa (<see cref="ILlmClient"/> e, per DeepSeek,
/// <see cref="ILlmReasoningSwitch"/>, il suo percorso delle risposte).
/// <see cref="EveryMethodOfTheClientInterfaces_IsCalledHereOrDeclaredWithoutBody"/> tiene l'elenco completo: un metodo
/// nuovo, o un'interfaccia nuova del repository (<c>Api.*</c>) implementata da un client, lo fa fallire finché qui non
/// ha una riga. DeepSeek condivide con OpenRouter
/// <see cref="OpenAiToolPayload"/> (la chat con strumenti e lo spegnimento del ragionamento), quindi la seconda teoria
/// prova il verso opposto su ogni suo metodo: le preferenze di OpenRouter non gli arrivano.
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

    /// <summary>
    /// Ogni metodo che manda un corpo, con una chiamata che arriva alla richiesta HTTP. La chiave porta l'interfaccia:
    /// una teoria esegue solo le righe delle interfacce che il suo client implementa.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, Func<object, string, CancellationToken, Task>> Calls =
        new Dictionary<string, Func<object, string, CancellationToken, Task>>(StringComparer.Ordinal)
        {
            ["ILlmClient.GenerateCompletionAsync(String, String, String, Double, Int32, CancellationToken)"] = (client, model, ct) =>
                ((ILlmClient)client).GenerateCompletionAsync(model, "Sei l'arbitro.", "Quanti punti fa Marco?", 0.2, 100, ct),
            ["ILlmClient.GenerateCompletionStreamAsync(String, String, String, Double, Int32, CancellationToken)"] = (client, model, ct) =>
                DrainAsync(((ILlmClient)client).GenerateCompletionStreamAsync(model, "Sei l'arbitro.", "Quanti punti fa Marco?", 0.2, 100, ct), ct),
            ["ILlmClient.GenerateCompletionAsync(String, IReadOnlyList<LlmMessage>, Double, Int32, CancellationToken)"] = (client, model, ct) =>
                ((ILlmClient)client).GenerateCompletionAsync(model, [LlmMessage.FromText("user", "Quanti punti fa Marco?")], 0.2, 100, ct),
            ["ILlmClient.GenerateCompletionStreamAsync(String, IReadOnlyList<LlmMessage>, Double, Int32, CancellationToken)"] = (client, model, ct) =>
                DrainAsync(((ILlmClient)client).GenerateCompletionStreamAsync(model, [LlmMessage.FromText("user", "Quanti punti fa Marco?")], 0.2, 100, ct), ct),
            ["ILlmClient.ChatAsync(String, IReadOnlyList<LlmChatMessage>, IReadOnlyList<LlmToolDefinition>, Double, Int32, CancellationToken)"] = (client, model, ct) =>
                ((ILlmClient)client).ChatAsync(model, [new LlmChatMessage(LlmChatRoles.User, "Marco fa 5 punti")],
                    [new LlmToolDefinition("proponi_punteggio", "Propone un punteggio", ToolSchema)], 0.2, 100, ct),
            ["ILlmReasoningSwitch.GenerateCompletionWithoutReasoningAsync(String, String, String, Double, Int32, CancellationToken)"] = (client, model, ct) =>
                ((ILlmReasoningSwitch)client).GenerateCompletionWithoutReasoningAsync(model, "Sei l'arbitro.", "Quanti punti fa Marco?", 0.2, 100, ct),
            ["ILlmReasoningSwitch.GenerateCompletionStreamWithoutReasoningAsync(String, String, String, Double, Int32, CancellationToken)"] = (client, model, ct) =>
                DrainAsync(((ILlmReasoningSwitch)client).GenerateCompletionStreamWithoutReasoningAsync(model, "Sei l'arbitro.", "Quanti punti fa Marco?", 0.2, 100, ct), ct),
        };

    /// <summary>I metodi che non mandano un corpo, con il motivo.</summary>
    private static readonly IReadOnlyDictionary<string, string> WithoutBody = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ILlmClient.SupportsModel(String)"] = "decide dal nome del modello, nessuna richiesta",
        ["ILlmClient.CheckHealthAsync(CancellationToken)"] = "una GET senza corpo su /models (o sul saldo)",
    };

    public static TheoryData<string> CallsOf(Type clientType) =>
        new(Calls.Keys.Where(key => InterfacesOf(clientType).Any(i => key.StartsWith(i.Name + ".", StringComparison.Ordinal))));

    [Theory]
    [MemberData(nameof(CallsOf), typeof(OpenRouterLlmClient))]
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
    [MemberData(nameof(CallsOf), typeof(DeepSeekLlmClient))]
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
    public void EveryMethodOfTheClientInterfaces_IsCalledHereOrDeclaredWithoutBody()
    {
        var clients = typeof(ILlmClient).Assembly.GetTypes()
            .Where(t => typeof(ILlmClient).IsAssignableFrom(t) && t is { IsInterface: false, IsAbstract: false });
        var methods = clients.SelectMany(InterfacesOf).Distinct()
            .SelectMany(i => i.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => !m.IsSpecialName)
                .Select(m => $"{i.Name}.{Signature(m)}"))
            .ToList();

        methods.Should().OnlyHaveUniqueItems("two methods with the same row would share one call");
        Calls.Keys.Intersect(WithoutBody.Keys, StringComparer.Ordinal).Should().BeEmpty("a method either sends a body or does not");
        methods.Except(Calls.Keys.Concat(WithoutBody.Keys), StringComparer.Ordinal).Should().BeEmpty(
            "a new method of a client interface needs a row here: in Calls if it sends a body to the provider, in WithoutBody if not");
        Calls.Keys.Concat(WithoutBody.Keys).Except(methods, StringComparer.Ordinal).Should().BeEmpty(
            "a row names a method no client interface has any more");
    }

    /// <summary>Le interfacce del repository che un client implementa: <see cref="ILlmClient"/> e quelle accanto.</summary>
    private static IEnumerable<Type> InterfacesOf(Type clientType) =>
        clientType.GetInterfaces().Where(i => i.Namespace?.StartsWith("Api.", StringComparison.Ordinal) == true);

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
