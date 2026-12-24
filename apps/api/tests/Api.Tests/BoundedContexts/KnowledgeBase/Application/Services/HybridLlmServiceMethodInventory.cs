using System.Reflection;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.Services;
using RagStrategy = Api.BoundedContexts.KnowledgeBase.Domain.Enums.RagStrategy;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services;

/// <summary>
/// Ogni metodo pubblico del gateway, con il modo di chiamarlo: (gateway, modello, sistema, utente). Il modello conta per
/// i metodi che lo ricevono; gli altri seguono il selettore. L'inventario è di #5462, che lo usa per la rimozione dei
/// dati personali; da #5470 lo usa anche l'override che tiene lontani i provider esterni. La completezza la controllano
/// <c>HybridLlmServicePiiRedactionTests.EveryPublicMethodOfTheGateway_HasARowHere</c> e
/// <c>EveryMethodOfTheInterface_IsImplementedByTheGateway_AndHasARowHere</c>: un metodo pubblico nuovo senza la sua
/// riga li fa fallire.
/// </summary>
internal static class HybridLlmServiceMethodInventory
{
    internal const string RoutedPath = "GenerateCompletionAsync(String, String, RequestSource, CancellationToken)";
    internal const string RoutedWithUserPath = "GenerateCompletionAsync(String, String, User, RagStrategy, RequestSource, CancellationToken)";
    internal const string RoutedStreamPath = "GenerateCompletionStreamAsync(String, String, RequestSource, CancellationToken)";
    internal const string RoutedStreamWithUserPath = "GenerateCompletionStreamAsync(String, String, User, RagStrategy, RequestSource, CancellationToken)";
    internal const string AnswerPath = "GenerateAnswerAsync(LlmAnswerRequest, CancellationToken)";
    internal const string AnswerStreamPath = "GenerateAnswerStreamAsync(LlmAnswerRequest, CancellationToken)";
    internal const string ChatPath = "ChatAsync(LlmChatRequest, CancellationToken)";
    internal const string RoutedJsonPath = "GenerateJsonAsync<T>(String, String, RequestSource, CancellationToken)";
    internal const string RoutedJsonWithUserPath = "GenerateJsonAsync<T>(String, String, User, RagStrategy, RequestSource, CancellationToken)";
    internal const string WithModel = "GenerateCompletionWithModelAsync(String, String, String, RequestSource, Nullable<Int32>, CancellationToken)";
    internal const string StreamWithModel = "GenerateCompletionStreamWithModelAsync(String, String, String, RequestSource, Nullable<Double>, Nullable<Int32>, CancellationToken)";
    internal const string WithModelFallback = "GenerateCompletionWithModelFallbackAsync(String, String, String, RequestSource, Nullable<Int32>, CancellationToken)";

    internal static readonly IReadOnlyDictionary<string, Func<HybridLlmService, string, string, string, Task>> Paths =
        new Dictionary<string, Func<HybridLlmService, string, string, string, Task>>(StringComparer.Ordinal)
        {
            [RoutedPath] =
                (sut, _, systemText, userText) => sut.GenerateCompletionAsync(systemText, userText, RequestSource.Manual),
            [RoutedWithUserPath] =
                (sut, _, systemText, userText) => sut.GenerateCompletionAsync(
                    systemText, userText, user: null, strategy: RagStrategy.Balanced, source: RequestSource.Manual),
            [RoutedStreamPath] =
                (sut, _, systemText, userText) => Drain(sut.GenerateCompletionStreamAsync(systemText, userText, RequestSource.Manual)),
            [RoutedStreamWithUserPath] =
                (sut, _, systemText, userText) => Drain(sut.GenerateCompletionStreamAsync(
                    systemText, userText, user: null, strategy: RagStrategy.Balanced, source: RequestSource.Manual)),
            [AnswerPath] =
                (sut, model, systemText, userText) => sut.GenerateAnswerAsync(Answer(model, systemText, userText)),
            [AnswerStreamPath] =
                (sut, model, systemText, userText) => Drain(sut.GenerateAnswerStreamAsync(Answer(model, systemText, userText))),
            [ChatPath] =
                (sut, model, systemText, userText) => sut.ChatAsync(Chat(model, systemText, userText)),
            [RoutedJsonPath] =
                (sut, _, systemText, userText) => sut.GenerateJsonAsync<JsonProbe>(systemText, userText, RequestSource.Manual),
            [RoutedJsonWithUserPath] =
                (sut, _, systemText, userText) => sut.GenerateJsonAsync<JsonProbe>(
                    systemText, userText, user: null, strategy: RagStrategy.Balanced, source: RequestSource.Manual),
            [WithModel] =
                (sut, model, systemText, userText) => sut.GenerateCompletionWithModelAsync(model, systemText, userText, RequestSource.Manual),
            [StreamWithModel] =
                (sut, model, systemText, userText) => Drain(sut.GenerateCompletionStreamWithModelAsync(model, systemText, userText, RequestSource.Manual)),
            [WithModelFallback] =
                (sut, model, systemText, userText) => sut.GenerateCompletionWithModelFallbackAsync(model, systemText, userText, RequestSource.Manual),
        };

    /// <summary>Il tipo di <c>GenerateJsonAsync</c>: la risposta dei doppi lo riempie.</summary>
    internal sealed class JsonProbe
    {
        public string? Value { get; set; }
    }

    internal static LlmAnswerRequest Answer(string model, string systemText, string userText) =>
        new(systemText, userText, model, FallbackModelId: null, Temperature: 0.3, MaxTokens: 500, ProfileVersionId: null, RequestSource.Manual);

    internal static LlmChatRequest Chat(string model, string systemText, string userText) =>
        new([new LlmChatMessage(LlmChatRoles.System, systemText), new LlmChatMessage(LlmChatRoles.User, userText)],
            Tools: [], model, FallbackModelId: null, Temperature: 0.3, MaxTokens: 500, ProfileVersionId: null, RequestSource.Manual);

    internal static async Task Drain(IAsyncEnumerable<StreamChunk> stream)
    {
        await foreach (var _ in stream)
        {
        }
    }

    /// <summary>Nome, parametri generici e tipi dei parametri: un overload non generico non prende la riga di quello generico.</summary>
    internal static string Signature(MethodInfo method) =>
        method.Name
        + (method.IsGenericMethodDefinition ? $"<{string.Join(", ", method.GetGenericArguments().Select(a => a.Name))}>" : "")
        + $"({string.Join(", ", method.GetParameters().Select(p => TypeName(p.ParameterType)))})";

    private static string TypeName(Type type) =>
        type.IsGenericType
            ? $"{type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>"
            : type.Name;
}
