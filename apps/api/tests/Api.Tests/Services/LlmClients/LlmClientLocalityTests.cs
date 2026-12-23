using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.Services.LlmClients;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Api.Tests.Services.LlmClients;

/// <summary>
/// #5466: il gateway toglie i dati personali dal testo diretto a ogni client che non è locale
/// (<c>HybridLlmService.RedactsFor</c>), e <see cref="ILlmClient.IsLocal"/> è il solo criterio. Qui ogni
/// implementazione dell'assembly ha una riga con il valore che deve dichiarare: oggi è locale solo Ollama. Un client
/// nuovo senza riga fa fallire il test, così chi lo aggiunge sceglie, invece di ereditare un valore che nessuno ha
/// scelto.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5466")]
public sealed class LlmClientLocalityTests
{
    /// <summary>
    /// La chiave è il nome completo del tipo: porta l'arità di un tipo generico (<c>`1</c>) e in un assembly non si
    /// ripete, quindi due client non possono finire sulla stessa riga.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, bool> Expected = new Dictionary<string, bool>(StringComparer.Ordinal)
    {
        ["Api.Services.LlmClients.OllamaLlmClient"] = true,
        ["Api.Services.LlmClients.OpenRouterLlmClient"] = false,
        ["Api.Services.LlmClients.DeepSeekLlmClient"] = false,
    };

    [Fact]
    public void EveryLlmClient_DeclaresWhetherItIsLocal_AndOnlyOllamaIs()
    {
        var clients = typeof(ILlmClient).Assembly.GetTypes()
            .Where(t => typeof(ILlmClient).IsAssignableFrom(t) && t is { IsInterface: false, IsAbstract: false })
            .ToList();
        var names = clients.Select(t => t.FullName!).ToList();

        names.Except(Expected.Keys, StringComparer.Ordinal).Should().BeEmpty(
            "a new client has to say here whether it is local: the gateway removes personal data for every client that is not");
        Expected.Keys.Except(names, StringComparer.Ordinal).Should().BeEmpty("a row names a client the assembly no longer has");

        using var services = Dependencies();
        clients.ToDictionary(t => t.FullName!, t => ((ILlmClient)ActivatorUtilities.CreateInstance(services, t)).IsLocal, StringComparer.Ordinal)
            .Should().Equal(Expected);
    }

    /// <summary>
    /// Ogni client si costruisce con il suo costruttore vero, così un <c>IsLocal</c> deciso nel costruttore si legge
    /// com'è in produzione e non come il default di un campo. Solo il calcolatore dei costi è un doppio: il logging e la
    /// fabbrica dei client HTTP sono quelli veri, e la configurazione è vuota. Nessuna chiamata parte perché oggi i
    /// costruttori non ne fanno: un client che ne facesse una nel costruttore la farebbe anche qui. Un client nuovo con
    /// una dipendenza che qui manca fa fallire il test, e la dipendenza va aggiunta qui. Un client che decidesse la
    /// località dalla configurazione va provato anche con quella.
    /// </summary>
    internal static ServiceProvider Dependencies()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpClient();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton(new Mock<ILlmCostCalculator>().Object);
        return services.BuildServiceProvider();
    }
}
