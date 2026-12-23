using Api.Services;
using Api.Services.LlmClients;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// #5467: la visione LLM in sessione è ritirata. Nessuna funzione del prodotto la usava più, e il ramo mandava le foto
/// al provider senza un consenso verificato, con il modello di un altro client quando l'instradato non leggeva immagini.
/// Questi test tengono chiusa la strada per cui un'immagine arriva a un modello: il gateway non ha più un metodo che la
/// porti, i client non dichiarano più di leggerla, e l'estrattore dello stato del tavolo non esiste più.
/// <para>
/// Un ritorno con tipi di nome diverso sfugge a questi test. Lo fermano gli inventari dei metodi del gateway
/// (<c>HybridLlmServicePiiRedactionTests</c>) e dei client (<c>OpenRouterDataPolicyTests</c>), che vogliono una riga
/// per ogni metodo nuovo: chi la aggiunge legge di nuovo questa issue.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Architecture")]
[Trait("Issue", "5467")]
public sealed class SessionVisionRetiredArchitectureTests
{
    /// <summary>I tipi del messaggio con immagini, e quelli dell'estrattore che lo costruiva dalle foto salvate.</summary>
    private static readonly string[] RetiredTypeNames =
    [
        "Api.Services.LlmClients.ContentPart",
        "Api.Services.LlmClients.TextContentPart",
        "Api.Services.LlmClients.ImageContentPart",
        "Api.Services.LlmClients.LlmMessage",
        "Api.BoundedContexts.SessionTracking.Application.Services.IGameStateExtractor",
        "Api.BoundedContexts.SessionTracking.Infrastructure.Services.GameStateExtractor",
    ];

    [Fact]
    public void TheTypesThatCarriedAnImageToAModel_DoNotExist()
    {
        var present = typeof(ILlmService).Assembly.GetTypes()
            .Select(t => t.FullName)
            .Where(name => RetiredTypeNames.Contains(name))
            .ToList();

        present.Should().BeEmpty("la visione in sessione è ritirata (#5467): un'immagine non ha più una strada verso un modello");
    }

    [Fact]
    public void TheGateway_HasNoMultimodalMethod()
    {
        // The overloads of the clients that took the images were named like the text ones: the type check above
        // is the one that sees them.
        var multimodal = typeof(ILlmService).GetMethods()
            .Select(m => m.Name)
            .Where(name => name.Contains("Multimodal", StringComparison.Ordinal))
            .ToList();

        multimodal.Should().BeEmpty("#5467");
    }

    [Fact]
    public void TheClients_DoNotDeclareThatTheyReadImages()
    {
        typeof(ILlmClient).GetProperty("SupportsVision").Should().BeNull(
            "nessun chiamante sceglie più un client perché legge le immagini (#5467)");
    }
}
