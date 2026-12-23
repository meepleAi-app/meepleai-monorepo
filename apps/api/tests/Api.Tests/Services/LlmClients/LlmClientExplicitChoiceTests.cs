using Api.Services.LlmClients;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Services.LlmClients;

/// <summary>
/// #5476 D1: un provider che si usa solo se qualcuno lo sceglie (<see cref="ILlmClient.RequiresExplicitChoice"/>) non
/// entra nel fallback automatico di <c>LlmProviderSelector</c>, che altrimenti accoda ogni client registrato. Oggi è
/// così solo DeepSeek: fuori dalle destinazioni predefinite finché la misura manca, e raggiungibile solo se lo nomina
/// un modello, una riga attiva del catalogo o <c>AI:FallbackChain</c>. Come in <see cref="LlmClientLocalityTests"/>,
/// ogni implementazione ha una riga: un client nuovo senza riga fa fallire il test.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5476")]
public sealed class LlmClientExplicitChoiceTests
{
    private static readonly IReadOnlyDictionary<string, bool> Expected = new Dictionary<string, bool>(StringComparer.Ordinal)
    {
        ["Api.Services.LlmClients.OllamaLlmClient"] = false,
        ["Api.Services.LlmClients.OpenRouterLlmClient"] = false,
        ["Api.Services.LlmClients.DeepSeekLlmClient"] = true,
    };

    [Fact]
    public void EveryLlmClient_DeclaresWhetherItNeedsAnExplicitChoice_AndOnlyDeepSeekDoes()
    {
        var clients = typeof(ILlmClient).Assembly.GetTypes()
            .Where(t => typeof(ILlmClient).IsAssignableFrom(t) && t is { IsInterface: false, IsAbstract: false })
            .ToList();
        var names = clients.Select(t => t.FullName!).ToList();

        names.Except(Expected.Keys, StringComparer.Ordinal).Should().BeEmpty(
            "a new client has to say here whether the automatic fallback may pick it");
        Expected.Keys.Except(names, StringComparer.Ordinal).Should().BeEmpty("a row names a client the assembly no longer has");

        using var services = LlmClientLocalityTests.Dependencies();
        clients.ToDictionary(
                t => t.FullName!,
                t => ((ILlmClient)ActivatorUtilities.CreateInstance(services, t)).RequiresExplicitChoice,
                StringComparer.Ordinal)
            .Should().Equal(Expected);
    }
}
