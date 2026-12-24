using Api.BoundedContexts.KnowledgeBase.Infrastructure.EmbeddingProviders;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// #5469: gli embedding non escono verso provider esterni. Ogni implementazione di <see cref="IEmbeddingProvider"/> è in
/// questo inventario, con il motivo per cui è locale, e ogni tipo di provider della configurazione si crea come uno di
/// questi, con un client HTTP interno.
/// </summary>
/// <remarks>
/// Prima di #5469 c'erano <c>OpenRouterEmbeddingProvider</c>, che mandava i chunk dei PDF e le domande degli utenti a
/// OpenRouter senza rimozione dei dati personali, e <c>HuggingFaceEmbeddingProvider</c>, che non aveva mai funzionato:
/// costruiva la richiesta con un URL vuoto, e <c>HttpClient</c> la rifiutava prima di spedirla.
/// Un provider gestito, in futuro, sarà un provider nuovo, con la sua decisione: va aggiunto qui insieme alla rimozione
/// dei dati e al registro dei costi, non a loro posto.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Architecture")]
[Trait("Issue", "5469")]
public sealed class EmbeddingProviderInventoryArchitectureTests
{
    /// <summary>Le implementazioni ammesse (nome completo del tipo) e il motivo per cui sono locali.</summary>
    private static readonly (string Type, string Reason)[] LocalProviders =
    [
        ("Api.BoundedContexts.KnowledgeBase.Infrastructure.EmbeddingProviders.Providers.OllamaEmbeddingProvider",
            "Ollama: runtime self-hosted, su un indirizzo privato o della rete del compose"),
        ("Api.BoundedContexts.KnowledgeBase.Infrastructure.EmbeddingProviders.Providers.HttpEmbeddingProvider",
            "embedding-service: il microservizio Python della rete del compose"),
    ];

    /// <summary>I client HTTP nominati con cui la factory può creare un provider: entrambi interni.</summary>
    private static readonly string[] InternalHttpClients = ["Ollama", "EmbeddingService"];

    [Fact]
    public void TheInventory_HasNoDuplicateKeys()
    {
        LocalProviders.Select(p => p.Type).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void EveryEmbeddingProvider_IsInTheInventory()
    {
        var notListed = Implementations().Except(LocalProviders.Select(p => p.Type), StringComparer.Ordinal).ToList();

        notListed.Should().BeEmpty(
            "un provider di embedding fuori dall'inventario può mandare i testi fuori dalla rete (#5469): se è locale, "
            + "aggiungilo con il motivo; se non lo è, serve una decisione, con rimozione dei dati e registro dei costi. "
            + "Non elencati: " + string.Join(", ", notListed));
    }

    /// <summary>Tiene l'inventario onesto: una voce senza implementazione va tolta, non lasciata a coprire altro.</summary>
    [Fact]
    public void EveryEntryOfTheInventory_IsStillAnEmbeddingProvider()
    {
        var stale = LocalProviders.Select(p => p.Type).Except(Implementations(), StringComparer.Ordinal).ToList();

        stale.Should().BeEmpty("queste voci non sono più implementazioni di IEmbeddingProvider: rimuovile");
    }

    /// <summary>
    /// Ogni valore che la configurazione può scegliere si crea come un provider dell'inventario, con un client HTTP
    /// interno. Il test passa dalla factory vera, quindi vede anche un ramo che usa un provider elencato con il client
    /// di un provider esterno.
    /// </summary>
    [Fact]
    public void EveryProviderType_IsCreatedAsALocalProvider_WithAnInternalHttpClient()
    {
        var requestedClients = new List<string>();
        var httpClients = new Mock<IHttpClientFactory>();
        using var httpClient = new HttpClient();
        httpClients.Setup(f => f.CreateClient(It.IsAny<string>()))
            .Callback<string>(requestedClients.Add)
            .Returns(httpClient);
        var factory = new EmbeddingProviderFactory(
            httpClients.Object, NullLoggerFactory.Instance, Options.Create(new EmbeddingConfiguration()));
        var listed = LocalProviders.Select(p => p.Type).ToHashSet(StringComparer.Ordinal);

        foreach (var type in Enum.GetValues<EmbeddingProviderType>())
        {
            var provider = factory.CreateProvider(type);

            listed.Should().Contain(provider.GetType().FullName!, $"{type} must be created as a local provider");
        }

        requestedClients.Should().NotBeEmpty().And.OnlyContain(name => InternalHttpClients.Contains(name),
            "every provider type must dial an internal service");
    }

    private static List<string> Implementations() =>
        typeof(IEmbeddingProvider).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IEmbeddingProvider).IsAssignableFrom(t))
            .Select(t => t.FullName!)
            .Order(StringComparer.Ordinal)
            .ToList();
}
