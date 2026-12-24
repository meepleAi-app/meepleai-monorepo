using Api.BoundedContexts.KnowledgeBase.Domain;
using Api.Services.LlmClients;
using Api.Tests.Constants;
using Api.Tests.Services.LlmClients;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services;

/// <summary>
/// #5470: il doppio usato dai test dell'override risponde come il client vero su ogni domanda che decide dove va una
/// chiamata. Se un giorno qualcuno gli desse valori suoi, i test dell'override proverebbero un instradamento che in
/// produzione non c'è: qui si confronta, per ogni client dell'assembly, con il client vero.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5470")]
public sealed class ProductionCapabilityLlmClientTests
{
    /// <summary>I modelli dei test dell'override, quelli di default e quelli che un client vero rifiuta per forma.</summary>
    private static readonly string[] Models =
    [
        "meta-llama/llama-3.3-70b-instruct",
        "deepseek-flash",
        "deepseek-chat",
        "llama3.2:3b",
        "llama3.3:70b",
        "gpt-oss:120b-cloud",
        "claude-haiku-4-5",
        "gpt-4o",
        AgentDefaults.DefaultModel,
        AgentDefaults.DeepSeekDefaultModel,
        AgentDefaults.OllamaFallbackModel,
    ];

    [Fact]
    public void ForEveryClient_TheDoubleAnswersLikeTheRealOne()
    {
        var clients = typeof(ILlmClient).Assembly.GetTypes()
            .Where(t => typeof(ILlmClient).IsAssignableFrom(t) && t is { IsInterface: false, IsAbstract: false })
            .ToList();
        clients.Should().NotBeEmpty();

        using var services = LlmClientLocalityTests.Dependencies();
        foreach (var type in clients)
        {
            var real = (ILlmClient)ActivatorUtilities.CreateInstance(services, type);
            var stand = ProductionCapabilityLlmClient.For(real);

            stand.ProviderName.Should().Be(real.ProviderName, type.Name);
            stand.IsLocal.Should().Be(real.IsLocal, type.Name);
            stand.RequiresExplicitChoice.Should().Be(real.RequiresExplicitChoice, type.Name);
            (stand is ILlmReasoningSwitch).Should().Be(real is ILlmReasoningSwitch, type.Name);
            Models.Select(stand.SupportsModel).Should().Equal(Models.Select(real.SupportsModel), type.Name);
        }
    }
}
