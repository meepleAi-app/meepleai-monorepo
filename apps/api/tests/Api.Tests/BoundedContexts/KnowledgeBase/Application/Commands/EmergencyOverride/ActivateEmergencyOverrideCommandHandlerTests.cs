using Api.BoundedContexts.KnowledgeBase.Application.Commands.EmergencyOverride;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.Configuration;
using Api.Services;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Commands.EmergencyOverride;

/// <summary>
/// #5470: con <c>force-ollama-only</c> attivo e Ollama spento in configurazione (<c>AI:Providers:Ollama:Enabled=false</c>)
/// il selettore non sceglie nessun client, e ogni chiamata AI si ferma. L'attivazione resta permessa, perché è
/// un freno d'emergenza, ma chi la fa lo deve sapere: la risposta porta un avviso.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5470")]
public sealed class ActivateEmergencyOverrideCommandHandlerTests
{
    private readonly Mock<IEmergencyOverrideService> _overrides = new();
    private readonly Mock<ICircuitBreakerRegistry> _circuits = new();

    [Fact]
    public async Task ForceOllamaOnly_WithOllamaDisabled_IsActivated_WithAWarning()
    {
        var result = await Activate("force-ollama-only", Settings(ollamaEnabled: false));

        result.Success.Should().BeTrue("the override is an emergency brake: it is activated anyway");
        result.Warning.Should().NotBeNullOrWhiteSpace().And.Contain("Ollama");
        _overrides.Verify(o => o.ActivateOverrideAsync(
            "force-ollama-only", 30, "incident", It.IsAny<Guid>(), null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ForceOllamaOnly_WithOllamaEnabled_HasNoWarning()
    {
        var result = await Activate("force-ollama-only", Settings(ollamaEnabled: true));

        result.Success.Should().BeTrue();
        result.Warning.Should().BeNull();
    }

    /// <summary>Senza una sezione <c>Ollama</c> il selettore lo considera abilitato: nessun avviso.</summary>
    [Fact]
    public async Task ForceOllamaOnly_WithoutAnOllamaSection_HasNoWarning()
    {
        var settings = new AiProviderSettings
        {
            Providers = new Dictionary<string, ProviderConfig>(StringComparer.Ordinal)
            {
                ["OpenRouter"] = new() { Enabled = true },
            },
        };

        var result = await Activate("force-ollama-only", settings);

        result.Warning.Should().BeNull();
    }

    [Theory]
    [InlineData("reset-circuit-breaker")]
    [InlineData("flush-quota-cache")]
    public async Task AnotherAction_WithOllamaDisabled_HasNoWarning(string action)
    {
        var result = await Activate(action, Settings(ollamaEnabled: false));

        result.Success.Should().BeTrue();
        result.Warning.Should().BeNull("only force-ollama-only depends on Ollama");
    }

    private Task<EmergencyOverrideResult> Activate(string action, AiProviderSettings settings)
    {
        var handler = new ActivateEmergencyOverrideCommandHandler(
            _overrides.Object,
            _circuits.Object,
            NullLogger<ActivateEmergencyOverrideCommandHandler>.Instance,
            Options.Create(settings));

        return handler.Handle(new ActivateEmergencyOverrideCommand(action, 30, "incident", Guid.NewGuid()), CancellationToken.None);
    }

    private static AiProviderSettings Settings(bool ollamaEnabled) => new()
    {
        Providers = new Dictionary<string, ProviderConfig>(StringComparer.Ordinal)
        {
            ["Ollama"] = new() { Enabled = ollamaEnabled },
            ["OpenRouter"] = new() { Enabled = true },
        },
    };
}
