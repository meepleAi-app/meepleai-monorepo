using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.LlmManagement;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.BoundedContexts.SystemConfiguration.Domain.Entities;
using Api.BoundedContexts.SystemConfiguration.Domain.Repositories;
using Api.BoundedContexts.SystemConfiguration.Domain.ValueObjects;
using Api.Configuration;
using Api.Services;
using Api.Services.LlmClients;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;
using RagStrategy = Api.BoundedContexts.KnowledgeBase.Domain.Enums.RagStrategy;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services;

/// <summary>
/// #5476 D1: il fallback automatico non sceglie un provider che chiede una scelta esplicita
/// (<see cref="ILlmClient.RequiresExplicitChoice"/>, oggi DeepSeek).
/// </summary>
/// <remarks>
/// Il selettore ha due fallback che nessuno configura: <c>BuildFallbackOrderAsync</c> accoda ogni client registrato
/// dopo il catalogo e <c>AI:FallbackChain</c>, e <c>GetClientWithCircuitBreaker</c>, senza una catena configurata,
/// prova ogni altro client. Tutti e due lasciano fuori un provider che chiede una scelta esplicita. Il catalogo e la
/// catena configurata restano scelte esplicite: nel fallback dei ritentativi lo raggiungono entrambi, anche con un
/// catalogo non vuoto come quello del seed; a circuito aperto lo raggiunge la catena. In ogni test il provider che
/// chiede la scelta è disponibile, quindi solo la regola lo tiene fuori.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5476")]
public sealed class LlmProviderSelectorExplicitChoiceTests
{
    private const string OpenRouterModel = "meta-llama/llama-3.3-70b-instruct";

    private readonly Mock<IAiModelConfigurationRepository> _catalog = new();
    private readonly Mock<ICircuitBreakerRegistry> _circuitBreakers = new();
    private readonly Mock<ILlmRoutingStrategy> _routing = new();

    public LlmProviderSelectorExplicitChoiceTests()
    {
        _catalog.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _circuitBreakers.Setup(r => r.AllowsRequests(It.IsAny<string>())).Returns(true);
        _routing.Setup(r => r.SelectProvider(It.IsAny<LlmUserContext>(), It.IsAny<RagStrategy>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .Returns(new LlmRoutingDecision("OpenRouter", OpenRouterModel, "test"));
    }

    [Fact]
    public async Task NextFallback_AfterTheOthers_IsNone_NotTheProviderThatNeedsAnExplicitChoice()
    {
        var sut = CreateSut(chain: []);

        var next = await sut.GetNextFallbackAsync("Ollama", Attempted("OpenRouter", "Ollama"), TestContext.Current.CancellationToken);

        next.HasProvider.Should().BeFalse("nothing named DeepSeek: neither the catalog nor AI:FallbackChain");
    }

    [Fact]
    public async Task NextFallback_StillAppendsTheClientsThatNeedNoChoice()
    {
        _catalog.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Active(OpenRouterModel, "OpenRouter")]);
        var sut = CreateSut(chain: []);

        var next = await sut.GetNextFallbackAsync("OpenRouter", Attempted("OpenRouter"), TestContext.Current.CancellationToken);

        next.Client!.ProviderName.Should().Be("Ollama", "the catalog names only OpenRouter, and Ollama joins the fallback by itself");
    }

    [Fact]
    public async Task NextFallback_UsesTheProviderThatNeedsAChoice_WhenAI_FallbackChainNamesIt()
    {
        var sut = CreateSut(chain: ["OpenRouter", "DeepSeek"]);

        var next = await sut.GetNextFallbackAsync("Ollama", Attempted("OpenRouter", "Ollama"), TestContext.Current.CancellationToken);

        next.Client!.ProviderName.Should().Be("DeepSeek");
    }

    [Fact]
    public async Task NextFallback_UsesTheProviderThatNeedsAChoice_WhenAI_FallbackChainNamesIt_AfterANonEmptyCatalog()
    {
        _catalog.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Active(OpenRouterModel, "OpenRouter")]);
        var sut = CreateSut(chain: ["DeepSeek"]);

        var next = await sut.GetNextFallbackAsync("OpenRouter", Attempted("OpenRouter"), TestContext.Current.CancellationToken);

        next.Client!.ProviderName.Should().Be("DeepSeek",
            "the seeded catalog is never empty, and the chain follows it before the clients the selector adds by itself");
    }

    [Fact]
    public async Task NextFallback_PrefersAnActiveCatalogRow_ToTheChain()
    {
        _catalog.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Active("llama3:8b", "Ollama")]);
        var sut = CreateSut(chain: ["DeepSeek"]);

        var next = await sut.GetNextFallbackAsync("OpenRouter", Attempted("OpenRouter"), TestContext.Current.CancellationToken);

        next.Client!.ProviderName.Should().Be("Ollama",
            "the catalog comes first and the chain after it: with the default chain [\"OpenRouter\"] the other way round would put OpenRouter above every catalog priority");
    }

    [Fact]
    public async Task NextFallback_UsesTheProviderThatNeedsAChoice_WhenAnActiveCatalogRowNamesIt()
    {
        _catalog.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([Active(OpenRouterModel, "OpenRouter"), Active("deepseek-flash", "DeepSeek")]);
        var sut = CreateSut(chain: []);

        var next = await sut.GetNextFallbackAsync("Ollama", Attempted("OpenRouter", "Ollama"), TestContext.Current.CancellationToken);

        next.Client!.ProviderName.Should().Be("DeepSeek");
    }

    [Fact]
    public async Task OpenCircuit_WithoutAConfiguredChain_SkipsTheProviderThatNeedsAnExplicitChoice()
    {
        _circuitBreakers.Setup(r => r.AllowsRequests("OpenRouter")).Returns(false);
        var sut = CreateSut(chain: []);

        var selection = await sut.SelectProviderAsync(LlmUserContext.Anonymous, RagStrategy.Balanced, RequestSource.Manual,
            TestContext.Current.CancellationToken);

        selection.Client!.ProviderName.Should().Be("Ollama",
            "the clients are registered OpenRouter, DeepSeek, Ollama: the first other client is DeepSeek, and the rule skips it");
    }

    [Fact]
    public async Task OpenCircuit_UsesTheProviderThatNeedsAChoice_WhenAI_FallbackChainNamesIt()
    {
        _circuitBreakers.Setup(r => r.AllowsRequests("OpenRouter")).Returns(false);
        var sut = CreateSut(chain: ["DeepSeek", "Ollama"]);

        var selection = await sut.SelectProviderAsync(LlmUserContext.Anonymous, RagStrategy.Balanced, RequestSource.Manual,
            TestContext.Current.CancellationToken);

        selection.Client!.ProviderName.Should().Be("DeepSeek");
    }

    /// <summary>I client nell'ordine OpenRouter, DeepSeek, Ollama: DeepSeek è il primo «altro» di OpenRouter.</summary>
    private LlmProviderSelector CreateSut(string[] chain) =>
        new(
            [Client("OpenRouter", requiresExplicitChoice: false), Client("DeepSeek", requiresExplicitChoice: true), Client("Ollama", requiresExplicitChoice: false)],
            _routing.Object,
            _circuitBreakers.Object,
            Options.Create(new AiProviderSettings { FallbackChain = [.. chain] }),
            _catalog.Object,
            NullLogger<LlmProviderSelector>.Instance);

    private static ILlmClient Client(string provider, bool requiresExplicitChoice)
    {
        var client = new Mock<ILlmClient>();
        client.Setup(c => c.ProviderName).Returns(provider);
        client.Setup(c => c.RequiresExplicitChoice).Returns(requiresExplicitChoice);
        return client.Object;
    }

    private static HashSet<string> Attempted(params string[] providers) => new(providers, StringComparer.OrdinalIgnoreCase);

    private static AiModelConfiguration Active(string modelId, string provider) =>
        AiModelConfiguration.Create(modelId, modelId, provider, priority: 1,
            new ModelSettings(4096, 0.7m, ModelPricing.Free), isActive: true);
}
