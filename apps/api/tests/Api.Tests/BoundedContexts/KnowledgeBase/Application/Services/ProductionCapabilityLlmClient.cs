using System.Runtime.CompilerServices;
using Api.Services;
using Api.Services.LlmClients;
using Api.Tests.Services.LlmClients;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services;

/// <summary>
/// #5470: un doppio che risponde come il client vero su ciò che decide l'instradamento, cioè nome, località, scelta
/// esplicita e modelli supportati, perché lo chiede al client vero. Le chiamate di testo invece le registra e le
/// risponde lui, senza rete. Serve ai test dell'override force-ollama-only: un doppio di Moq risponderebbe «esterno» per
/// Ollama, e un <c>SupportsModel(It.IsAny)</c> farebbe rispondere Ollama a ogni modello esplicito, così un test sul
/// rifiuto passerebbe senza provare niente. <c>ProductionCapabilityLlmClientTests</c> controlla che per ogni client
/// dell'assembly il doppio risponda come quello vero.
/// </summary>
internal class ProductionCapabilityLlmClient : ILlmClient
{
    private readonly ILlmClient _real;

    protected ProductionCapabilityLlmClient(ILlmClient real) => _real = real;

    /// <summary>Il doppio del client vero, con il ramo senza ragionamento se il client vero lo ha (#4381).</summary>
    internal static ProductionCapabilityLlmClient For(ILlmClient real) =>
        real is ILlmReasoningSwitch ? new WithReasoningSwitch(real) : new ProductionCapabilityLlmClient(real);

    /// <summary>Il doppio di un client vero, costruito con il suo costruttore come in <see cref="LlmClientLocalityTests"/>.</summary>
    internal static ProductionCapabilityLlmClient For<TClient>(IServiceProvider dependencies)
        where TClient : ILlmClient =>
        For(ActivatorUtilities.CreateInstance<TClient>(dependencies));

    /// <summary>Il modello di ogni chiamata di testo ricevuta, nell'ordine.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>Ogni chiamata di testo fallisce: il completamento con un errore, lo stream finendo senza testo.</summary>
    public bool Fails { get; set; }

    public string ProviderName => _real.ProviderName;

    public bool IsLocal => _real.IsLocal;

    public bool RequiresExplicitChoice => _real.RequiresExplicitChoice;

    public bool SupportsModel(string modelId) => _real.SupportsModel(modelId);

    public Task<bool> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(!Fails);

    public Task<LlmCompletionResult> GenerateCompletionAsync(
        string model, string systemPrompt, string userPrompt, double temperature, int maxTokens, CancellationToken ct = default) =>
        Answer(model);

    public IAsyncEnumerable<StreamChunk> GenerateCompletionStreamAsync(
        string model, string systemPrompt, string userPrompt, double temperature, int maxTokens, CancellationToken ct = default) =>
        AnswerStream(model, ct);

    public Task<LlmCompletionResult> ChatAsync(
        string model,
        IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolDefinition> tools,
        double temperature,
        int maxTokens,
        CancellationToken ct = default) =>
        Answer(model);

    protected Task<LlmCompletionResult> Answer(string model)
    {
        Calls.Add(model);
        return Task.FromResult(Fails
            ? LlmCompletionResult.CreateFailure("502 Bad Gateway")
            : LlmCompletionResult.CreateSuccess(
                """{"value":"ok"}""",
                new LlmUsage(10, 5, 15),
                new LlmCost { InputCost = 0.0001m, OutputCost = 0.0002m, ModelId = model, Provider = ProviderName }));
    }

    protected async IAsyncEnumerable<StreamChunk> AnswerStream(string model, [EnumeratorCancellation] CancellationToken ct = default)
    {
        Calls.Add(model);
        await Task.Yield();
        if (Fails)
        {
            yield break;
        }

        yield return new StreamChunk("ok");
        yield return new StreamChunk(
            null,
            new LlmUsage(10, 5, 15),
            new LlmCost { InputCost = 0.0001m, OutputCost = 0.0002m, ModelId = model, Provider = ProviderName },
            IsFinal: true);
    }

    /// <summary>Come DeepSeekLlmClient, sa chiedere di non ragionare: le risposte passano da qui (#4381).</summary>
    private sealed class WithReasoningSwitch(ILlmClient real) : ProductionCapabilityLlmClient(real), ILlmReasoningSwitch
    {
        public Task<LlmCompletionResult> GenerateCompletionWithoutReasoningAsync(
            string model, string systemPrompt, string userPrompt, double temperature, int maxTokens, CancellationToken ct = default) =>
            Answer(model);

        public IAsyncEnumerable<StreamChunk> GenerateCompletionStreamWithoutReasoningAsync(
            string model, string systemPrompt, string userPrompt, double temperature, int maxTokens, CancellationToken ct = default) =>
            AnswerStream(model, ct);
    }
}
