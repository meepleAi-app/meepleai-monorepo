using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Domain;
using Api.BoundedContexts.KnowledgeBase.Domain.Models;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.LlmManagement;
using Api.BoundedContexts.SystemConfiguration.Domain.Repositories;
using Api.Configuration;
using Api.Services;
using Api.Services.LlmClients;
using Api.Tests.Constants;
using Api.Tests.Services.LlmClients;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;
using LlmUserContext = Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects.LlmUserContext;
using RagStrategy = Api.BoundedContexts.KnowledgeBase.Domain.Enums.RagStrategy;
using static Api.Tests.BoundedContexts.KnowledgeBase.Application.Services.HybridLlmServiceMethodInventory;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services;

/// <summary>
/// #5470: l'override d'emergenza <c>force-ollama-only</c> tiene lontano ogni client che non è locale
/// (<see cref="ILlmClient.IsLocal"/>), su ogni percorso del gateway. Prima il selettore deviava solo una decisione
/// chiamata «OpenRouter», e le chiamate con modello esplicito, le risposte dei profili e i salti di fallback non lo
/// leggevano affatto. Le decisioni del 2026-12-21:
/// <list type="bullet">
/// <item>una chiamata esplicita verso un client esterno si rifiuta con <c>AI_LOCAL_ONLY</c>, senza ammissione e
/// senza chiamata;</item>
/// <item>nelle catene e nelle riserve il client esterno si salta come un circuito aperto, senza registrare un guasto;</item>
/// <item>senza un client locale disponibile, tutto si ferma.</item>
/// </list>
/// Gateway e selettore sono quelli veri, e i client sono doppi che rispondono come i client veri su nome, località e
/// modelli (<see cref="ProductionCapabilityLlmClient"/>). Le teorie hanno ciascuna la sua controprova: senza override,
/// il client esterno risponde.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5470")]
public sealed class HybridLlmServiceLocalOnlyOverrideTests : IDisposable
{
    private const string OpenRouterModel = "meta-llama/llama-3.3-70b-instruct";
    private const string DeepSeekModel = "deepseek-flash";
    private const string LocalModel = "llama3.2:3b";
    private const string SystemText = "Sei l'arbitro del gioco.";
    private const string UserText = "Chi inizia il turno?";

    private readonly ServiceProvider _realClientDependencies = LlmClientLocalityTests.Dependencies();
    private readonly ProductionCapabilityLlmClient _ollama;
    private readonly ProductionCapabilityLlmClient _openRouter;
    private readonly ProductionCapabilityLlmClient _deepSeek;
    private readonly Mock<IEmergencyOverrideService> _override = new();
    private readonly Mock<ILlmRoutingStrategy> _routing = new();
    private readonly Mock<ICircuitBreakerRegistry> _circuits = new();
    private readonly Mock<IAiModelConfigurationRepository> _catalog = new();
    private readonly Mock<IProviderHealthCheckService> _health = new();
    private readonly Mock<ILlmCostService> _costs = new();
    private readonly Mock<ILlmBudgetGate> _gate = new();
    private readonly AiProviderSettings _settings = new()
    {
        Providers = new Dictionary<string, ProviderConfig>(StringComparer.Ordinal)
        {
            ["Ollama"] = new() { Enabled = true },
            ["OpenRouter"] = new() { Enabled = true },
            ["DeepSeek"] = new() { Enabled = true },
        },
        // Come appsettings.json: la catena configurata nomina OpenRouter.
        FallbackChain = ["OpenRouter"],
    };

    public HybridLlmServiceLocalOnlyOverrideTests()
    {
        _ollama = ProductionCapabilityLlmClient.For<OllamaLlmClient>(_realClientDependencies);
        _openRouter = ProductionCapabilityLlmClient.For<OpenRouterLlmClient>(_realClientDependencies);
        _deepSeek = ProductionCapabilityLlmClient.For<DeepSeekLlmClient>(_realClientDependencies);

        OverrideActive(true);
        RouteTo("DeepSeek", DeepSeekModel); // Balanced senza righe nel database (DefaultStrategyModelMappings)
        _circuits.Setup(c => c.AllowsRequests(It.IsAny<string>())).Returns(true);
        _circuits.Setup(c => c.GetState(It.IsAny<string>())).Returns(CircuitState.Closed);
        _catalog.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _gate.Setup(g => g.AdmitAsync(It.IsAny<LlmBudgetRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new LlmBudgetAdmission
            {
                ReservationId = Guid.NewGuid(),
                Rejection = LlmBudgetRejection.None,
                BudgetClass = LlmBudgetClass.Answer,
                EstimatedCostUsd = 0.004m,
            });
    }

    public void Dispose() => _realClientDependencies.Dispose();

    private ProductionCapabilityLlmClient[] External => [_openRouter, _deepSeek];

    /// <summary>
    /// I metodi che, con l'override, finiscono sul modello locale di default: quelli instradati, per la deviazione del
    /// selettore, e il fallback con modello esplicito, che salta il preferito esterno e passa alla catena. Gli altri
    /// hanno solo il modello della richiesta, e con un modello esterno non chiamano nessuno.
    /// </summary>
    private static readonly HashSet<string> PathsThatEndOnTheLocalModel = new(StringComparer.Ordinal)
    {
        RoutedPath, RoutedWithUserPath, RoutedStreamPath, RoutedStreamWithUserPath, RoutedJsonPath, RoutedJsonWithUserPath,
        WithModelFallback,
    };

    private static readonly string[] RoutedPaths =
        [RoutedPath, RoutedWithUserPath, RoutedStreamPath, RoutedStreamWithUserPath, RoutedJsonPath, RoutedJsonWithUserPath];

    /// <summary>Ogni metodo, con un modello e una decisione d'instradamento di ciascuno dei due client esterni.</summary>
    public static TheoryData<string, string, string> EveryPathWithAnExternalClient()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var path in Paths.Keys.Order(StringComparer.Ordinal))
        {
            data.Add(path, "DeepSeek", DeepSeekModel);
            data.Add(path, "OpenRouter", OpenRouterModel);
        }

        return data;
    }

    public static TheoryData<string> EveryRoutedPath() => new(RoutedPaths);

    public static TheoryData<string> RoutedPathsWithAFallbackChain() =>
        new(RoutedPath, RoutedWithUserPath, RoutedJsonPath, RoutedJsonWithUserPath);

    /// <summary>I tre modi in cui il selettore considera Ollama non disponibile.</summary>
    public static TheoryData<string, string> EveryRoutedPathWithOllamaUnavailable()
    {
        var data = new TheoryData<string, string>();
        foreach (var path in RoutedPaths)
        {
            data.Add(path, "circuit open");
            data.Add(path, "unhealthy");
            data.Add(path, "disabled");
        }

        return data;
    }

    // ─── Nessun client esterno, su ogni metodo ─────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(EveryPathWithAnExternalClient))]
    public async Task WithTheOverride_NoClientThatIsNotLocal_ReceivesACall(string path, string provider, string model)
    {
        RouteTo(provider, model);

        await Paths[path](CreateSut(), model, SystemText, UserText);

        External.Should().OnlyContain(c => c.Calls.Count == 0, "the override keeps every client that is not local away");
        if (PathsThatEndOnTheLocalModel.Contains(path))
        {
            _ollama.Calls.Should().Equal([AgentDefaults.OllamaFallbackModel], "the call has to reach the local client, or this proves nothing");
        }
        else
        {
            _ollama.Calls.Should().BeEmpty("the request names only an external model, and nothing stands in for it");
        }
    }

    [Theory]
    [MemberData(nameof(EveryPathWithAnExternalClient))]
    public async Task WithoutTheOverride_TheClientThatIsNotLocal_IsCalled(string path, string provider, string model)
    {
        OverrideActive(false);
        RouteTo(provider, model);

        await Paths[path](CreateSut(), model, SystemText, UserText);

        var expected = provider == "DeepSeek" ? _deepSeek : _openRouter;
        expected.Calls.Should().Equal([model]);
        _ollama.Calls.Should().BeEmpty();
    }

    // ─── Modello esplicito ─────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(DeepSeekModel)]
    [InlineData(OpenRouterModel)]
    public async Task AnExplicitModel_OfAClientThatIsNotLocal_IsRefusedWithLocalOnly_BeforeTheBudget(string model)
    {
        var result = await CreateSut().GenerateCompletionWithModelAsync(model, SystemText, UserText, RequestSource.Manual);

        result.Success.Should().BeFalse();
        result.Metadata.Should().Contain("error_code", LlmAnswerErrorCodes.LocalOnly);
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
        AllCalls().Should().BeEmpty();
        NothingWasAdmittedOrRecorded();
    }

    [Theory]
    [InlineData(DeepSeekModel)]
    [InlineData(OpenRouterModel)]
    public async Task AnExplicitModelStream_OfAClientThatIsNotLocal_EndsWithOneLocalOnlyChunk(string model)
    {
        var chunks = await Collect(CreateSut().GenerateCompletionStreamWithModelAsync(model, SystemText, UserText, RequestSource.Manual));

        var chunk = chunks.Should().ContainSingle().Subject;
        chunk.IsFinal.Should().BeTrue();
        chunk.Content.Should().BeNull();
        chunk.ErrorCode.Should().Be(LlmAnswerErrorCodes.LocalOnly);
        chunk.ErrorMessage.Should().NotBeNullOrWhiteSpace();
        AllCalls().Should().BeEmpty();
        NothingWasAdmittedOrRecorded();
    }

    [Fact]
    public async Task AnExplicitModel_OfTheLocalClient_IsAnswered()
    {
        var result = await CreateSut().GenerateCompletionWithModelAsync(LocalModel, SystemText, UserText, RequestSource.Manual);
        var chunks = await Collect(CreateSut().GenerateCompletionStreamWithModelAsync(LocalModel, SystemText, UserText, RequestSource.Manual));

        result.Success.Should().BeTrue();
        chunks.Should().Contain(c => c.Content == "ok");
        _ollama.Calls.Should().Equal([LocalModel, LocalModel]);
        External.Should().OnlyContain(c => c.Calls.Count == 0);
    }

    /// <summary>
    /// L'override si controlla prima del circuito: un modello esterno con il circuito aperto riceve comunque il codice
    /// dell'override, che dice il motivo vero.
    /// </summary>
    [Fact]
    public async Task AnExplicitModel_OfAClientThatIsNotLocal_WithItsCircuitOpen_IsStillRefusedWithLocalOnly()
    {
        _circuits.Setup(c => c.AllowsRequests("DeepSeek")).Returns(false);
        _circuits.Setup(c => c.GetState("DeepSeek")).Returns(CircuitState.Open);

        var result = await CreateSut().GenerateCompletionWithModelAsync(DeepSeekModel, SystemText, UserText, RequestSource.Manual);
        var chunks = await Collect(CreateSut().GenerateCompletionStreamWithModelAsync(DeepSeekModel, SystemText, UserText, RequestSource.Manual));

        result.Metadata.Should().Contain("error_code", LlmAnswerErrorCodes.LocalOnly);
        chunks.Should().ContainSingle().Which.ErrorCode.Should().Be(LlmAnswerErrorCodes.LocalOnly);
        AllCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task AChainThatPrefersDeepSeek_IsAnsweredByOllama_WithoutRecordingAFailureForDeepSeek()
    {
        var result = await CreateSut().GenerateCompletionWithModelFallbackAsync(DeepSeekModel, SystemText, UserText, RequestSource.Manual);

        result.Success.Should().BeTrue();
        _ollama.Calls.Should().Equal([AgentDefaults.OllamaFallbackModel]);
        _deepSeek.Calls.Should().BeEmpty();
        _circuits.Verify(c => c.RecordFailure(It.IsAny<string>(), It.IsAny<long>()), Times.Never);
        _gate.Verify(g => g.AdmitAsync(It.Is<LlmBudgetRequest>(r => r.Provider != "Ollama"), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AChainWithNothingLocalAvailable_EndsWithLocalOnly_WithoutCalls()
    {
        MakeOllamaUnavailable("circuit open");

        var result = await CreateSut().GenerateCompletionWithModelFallbackAsync(DeepSeekModel, SystemText, UserText, RequestSource.Manual);

        result.Success.Should().BeFalse();
        result.Metadata.Should().Contain("error_code", LlmAnswerErrorCodes.LocalOnly);
        AllCalls().Should().BeEmpty();
        NothingWasAdmittedOrRecorded();
    }

    // ─── Percorso instradato ───────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(RoutedPathsWithAFallbackChain))]
    public async Task WithTheOverride_AnOllamaThatFailsAfterTheDiversion_IsNotFollowedByAClientThatIsNotLocal(string path)
    {
        RouteTo("OpenRouter", OpenRouterModel);
        _ollama.Fails = true;

        await Paths[path](CreateSut(), OpenRouterModel, SystemText, UserText);

        _ollama.Calls.Should().Equal([AgentDefaults.OllamaFallbackModel]);
        External.Should().OnlyContain(c => c.Calls.Count == 0);
    }

    /// <summary>La controprova di #5470: a override spento il fallback verso un client esterno resta com'era.</summary>
    [Theory]
    [MemberData(nameof(RoutedPathsWithAFallbackChain))]
    public async Task WithoutTheOverride_AnOllamaThatFails_FallsBackToOpenRouter(string path)
    {
        OverrideActive(false);
        RouteTo("Ollama", LocalModel);
        _ollama.Fails = true;

        await Paths[path](CreateSut(), LocalModel, SystemText, UserText);

        _ollama.Calls.Should().Equal([LocalModel]);
        _openRouter.Calls.Should().ContainSingle();
    }

    [Theory]
    [MemberData(nameof(EveryRoutedPathWithOllamaUnavailable))]
    public async Task WithTheOverride_AnOllamaUnavailableAtTheFirstPick_StopsTheCall(string path, string condition)
    {
        RouteTo("OpenRouter", OpenRouterModel); // una decisione che il selettore deviava già: qui conta solo Ollama giù
        MakeOllamaUnavailable(condition);

        await Paths[path](CreateSut(), OpenRouterModel, SystemText, UserText);

        AllCalls().Should().BeEmpty("without a local client available, the override stops the call: it does not open it");
        _gate.Verify(g => g.AdmitAsync(It.IsAny<LlmBudgetRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [MemberData(nameof(EveryRoutedPathWithOllamaUnavailable))]
    public async Task WithoutTheOverride_AnOllamaUnavailableAtTheFirstPick_IsReplacedByOpenRouter(string path, string condition)
    {
        OverrideActive(false);
        RouteTo("Ollama", LocalModel);
        MakeOllamaUnavailable(condition);

        await Paths[path](CreateSut(), LocalModel, SystemText, UserText);

        _ollama.Calls.Should().BeEmpty();
        _openRouter.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task WithTheOverride_ARoutedStreamWithNothingLocal_EndsWithAProviderUnavailableChunk()
    {
        RouteTo("OpenRouter", OpenRouterModel);
        MakeOllamaUnavailable("disabled");

        var chunks = await Collect(CreateSut().GenerateCompletionStreamAsync(SystemText, UserText, RequestSource.Manual));

        var chunk = chunks.Should().ContainSingle().Subject;
        chunk.IsFinal.Should().BeTrue();
        chunk.ErrorCode.Should().Be(LlmAnswerErrorCodes.ProviderUnavailable);
        AllCalls().Should().BeEmpty();
    }

    /// <summary>
    /// La ripartenza dello stream sul modello instradato, dopo una riserva del degrado che non ha risposto (#4166), è un
    /// tentativo nuovo e rilegge l'override. Qui l'override si accende mentre la riserva locale prova a rispondere: il
    /// modello instradato, esterno, non deve partire.
    /// </summary>
    [Fact]
    public async Task ARoutedStream_RestartingAfterASilentLocalReserve_DoesNotCallAClientThatIsNotLocal_OnceTheOverrideIsOn()
    {
        _override.Setup(o => o.IsForceOllamaOnlyAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => _ollama.Calls.Count > 0);
        RouteTo("OpenRouter", OpenRouterModel);
        var reserve = DegradeTo(LocalModel);
        _ollama.Fails = true;

        var chunks = await Collect(CreateSut(reserve).GenerateCompletionStreamAsync(SystemText, UserText, RequestSource.Manual));

        _ollama.Calls.Should().Equal([LocalModel], "the local reserve is tried first, while the override is still off");
        _openRouter.Calls.Should().BeEmpty();
        chunks.Should().ContainSingle().Which.ErrorCode.Should().Be(LlmAnswerErrorCodes.ProviderUnavailable);
    }

    [Fact]
    public async Task WithoutTheOverride_ARoutedStream_RestartsOnTheRoutedModel_AfterASilentLocalReserve()
    {
        OverrideActive(false);
        RouteTo("OpenRouter", OpenRouterModel);
        var reserve = DegradeTo(LocalModel);
        _ollama.Fails = true;

        var chunks = await Collect(CreateSut(reserve).GenerateCompletionStreamAsync(SystemText, UserText, RequestSource.Manual));

        _ollama.Calls.Should().Equal([LocalModel]);
        _openRouter.Calls.Should().Equal([OpenRouterModel]);
        chunks.Should().Contain(c => c.Content == "ok");
    }

    /// <summary>La regola AutomatedTest (#5089) non cambia, ma con Ollama giù non apre più una strada verso OpenRouter.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAutomatedTest_WithOllamaDown_ReachesOpenRouterOnlyWithoutTheOverride(bool overrideActive)
    {
        OverrideActive(overrideActive);
        MakeOllamaUnavailable("circuit open");

        await CreateSut().GenerateCompletionAsync(SystemText, UserText, RequestSource.AutomatedTest);

        _ollama.Calls.Should().BeEmpty();
        _openRouter.Calls.Should().HaveCount(overrideActive ? 0 : 1);
    }

    // ─── La riserva del degrado ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(RoutedPath)]
    [InlineData(RoutedStreamPath)]
    public async Task TheDegradeReserve_OfAClientThatIsNotLocal_IsNotUsed(string path)
    {
        RouteTo("OpenRouter", OpenRouterModel);
        var reserve = DegradeTo(OpenRouterModel);

        await Paths[path](CreateSut(reserve), OpenRouterModel, SystemText, UserText);

        _ollama.Calls.Should().Equal([AgentDefaults.OllamaFallbackModel]);
        External.Should().OnlyContain(c => c.Calls.Count == 0);
    }

    [Theory]
    [InlineData(RoutedPath)]
    [InlineData(RoutedStreamPath)]
    public async Task WithoutTheOverride_TheDegradeReserve_OfAClientThatIsNotLocal_Answers(string path)
    {
        OverrideActive(false);
        RouteTo("Ollama", LocalModel);
        var reserve = DegradeTo(OpenRouterModel);

        await Paths[path](CreateSut(reserve), LocalModel, SystemText, UserText);

        _openRouter.Calls.Should().Equal([OpenRouterModel]);
        _ollama.Calls.Should().BeEmpty();
    }

    // ─── I profili delle risposte ──────────────────────────────────────────────────────────────

    public static TheoryData<string> AnswerPaths() => new(AnswerPath, AnswerStreamPath, ChatPath);

    [Theory]
    [MemberData(nameof(AnswerPaths))]
    public async Task AProfileWithAnExternalPrimary_AndALocalReserve_IsAnsweredByTheReserve(string path)
    {
        await AnswerWith(path, DeepSeekModel, LocalModel);

        _ollama.Calls.Should().Equal([LocalModel]);
        External.Should().OnlyContain(c => c.Calls.Count == 0);
        _circuits.Verify(c => c.RecordFailure(It.IsAny<string>(), It.IsAny<long>()), Times.Never);
    }

    [Theory]
    [MemberData(nameof(AnswerPaths))]
    public async Task AProfileThatIsAllExternal_EndsWithProviderUnavailable_WithoutCalls(string path)
    {
        var errorCode = await AnswerWith(path, DeepSeekModel, OpenRouterModel);

        errorCode.Should().Be(LlmAnswerErrorCodes.ProviderUnavailable);
        AllCalls().Should().BeEmpty();
        NothingWasAdmittedOrRecorded();
    }

    [Theory]
    [MemberData(nameof(AnswerPaths))]
    public async Task WithoutTheOverride_AProfileWithAnExternalPrimary_IsAnsweredByThePrimary(string path)
    {
        OverrideActive(false);

        await AnswerWith(path, DeepSeekModel, LocalModel);

        _deepSeek.Calls.Should().Equal([DeepSeekModel]);
        _ollama.Calls.Should().BeEmpty();
    }

    // ─── Il selettore ──────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("DeepSeek", DeepSeekModel)]
    [InlineData("deepseek", DeepSeekModel)]
    [InlineData("OpenRouter", OpenRouterModel)]
    public async Task TheSelector_DivertsADecisionForAClientThatIsNotLocal_ToOllama(string provider, string model)
    {
        RouteTo(provider, model);

        var selection = await CreateSelector().SelectProviderAsync(LlmUserContext.Anonymous, RagStrategy.Balanced, RequestSource.Manual);

        selection.Client.Should().BeSameAs(_ollama);
        selection.Decision.ProviderName.Should().Be("Ollama");
        selection.Decision.ModelId.Should().Be(AgentDefaults.OllamaFallbackModel);
    }

    [Fact]
    public async Task WithoutTheOverride_TheSelector_KeepsTheDeepSeekDecision()
    {
        OverrideActive(false);

        var selection = await CreateSelector().SelectProviderAsync(LlmUserContext.Anonymous, RagStrategy.Balanced, RequestSource.Manual);

        selection.Client.Should().BeSameAs(_deepSeek);
        selection.Decision.ModelId.Should().Be(DeepSeekModel);
    }

    [Theory]
    [InlineData("circuit open")]
    [InlineData("unhealthy")]
    [InlineData("disabled")]
    public async Task WithTheOverride_TheSelector_GivesNoClient_WhenOllamaIsUnavailable(string condition)
    {
        RouteTo("OpenRouter", OpenRouterModel);
        MakeOllamaUnavailable(condition);

        var selection = await CreateSelector().SelectProviderAsync(LlmUserContext.Anonymous, RagStrategy.Balanced, RequestSource.Manual);

        selection.Client.Should().BeNull("the first client is not a way around the override");
    }

    /// <summary>
    /// La regola AutomatedTest (#5089) passa dallo stesso filtro: con Ollama giù e l'override attivo il selettore non dà
    /// nessun client, senza override dà il ripiego configurato. Il gateway la ferma comunque, quindi solo qui si vede se
    /// il selettore rispetta il suo contratto.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSelector_ForAnAutomatedTest_WithOllamaDown_OffersOpenRouterOnlyWithoutTheOverride(bool overrideActive)
    {
        OverrideActive(overrideActive);
        MakeOllamaUnavailable("circuit open");

        var selection = await CreateSelector().SelectProviderAsync(LlmUserContext.Anonymous, RagStrategy.Balanced, RequestSource.AutomatedTest);

        if (overrideActive)
        {
            selection.Client.Should().BeNull();
        }
        else
        {
            selection.Client.Should().BeSameAs(_openRouter);
        }
    }

    /// <summary>
    /// A override spento, con nessun provider disponibile, il ripiego d'emergenza sul primo client resta quello di prima
    /// di #5470. Con l'override lo stesso stato non dà nessun client.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSelector_FallsBackToTheFirstClient_WhenNoProviderIsAvailable_OnlyWithoutTheOverride(bool overrideActive)
    {
        OverrideActive(overrideActive);
        _circuits.Setup(c => c.AllowsRequests(It.IsAny<string>())).Returns(false);

        var selection = await CreateSelector().SelectProviderAsync(LlmUserContext.Anonymous, RagStrategy.Balanced, RequestSource.Manual);

        if (overrideActive)
        {
            selection.Client.Should().BeNull();
        }
        else
        {
            selection.Client.Should().BeSameAs(_ollama, "the first client, as before #5470");
        }
    }

    [Fact]
    public async Task WithTheOverride_TheFallbackOfTheSelector_OffersOnlyTheLocalClient()
    {
        var selector = CreateSelector();

        var afterDeepSeek = await selector.GetNextFallbackAsync("DeepSeek", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DeepSeek" });
        var afterOllama = await selector.GetNextFallbackAsync("Ollama", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Ollama" });

        afterDeepSeek.Client.Should().BeSameAs(_ollama);
        afterOllama.Client.Should().BeNull("only clients that are not local are left");
    }

    [Fact]
    public async Task WithoutTheOverride_TheFallbackOfTheSelector_FollowsTheConfiguredChain()
    {
        OverrideActive(false);

        var afterOllama = await CreateSelector().GetNextFallbackAsync("Ollama", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Ollama" });

        afterOllama.Client.Should().BeSameAs(_openRouter);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSelector_IsLocalOnly_ExactlyWhileForceOllamaOnlyIsActive(bool active)
    {
        OverrideActive(active);

        (await CreateSelector().IsLocalOnlyAsync()).Should().Be(active);
    }

    [Fact]
    public async Task ASelectorWithoutTheOverrideService_IsNeverLocalOnly()
    {
        var selector = new LlmProviderSelector(
            Clients(), _routing.Object, _circuits.Object, Options.Create(_settings), _catalog.Object,
            NullLogger<LlmProviderSelector>.Instance);

        (await selector.IsLocalOnlyAsync()).Should().BeFalse();
    }

    // ─── Il gateway, quando il selettore gli dà un client esterno ──────────────────────────────

    /// <summary>
    /// La cache dell'override dura 5 secondi per processo: il selettore e il gateway possono leggerla in momenti diversi.
    /// Qui il selettore restituisce un client esterno e dice che l'override è attivo: il gateway non lo chiama comunque.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryRoutedPath))]
    public async Task TheGateway_DoesNotCallAClientThatIsNotLocal_EvenWhenTheSelectorReturnsIt(string path)
    {
        var selector = SelectorThatReturns(_openRouter, localOnly: true);

        await Paths[path](CreateSut(selector.Object), OpenRouterModel, SystemText, UserText);

        AllCalls().Should().BeEmpty();
        _gate.Verify(g => g.AdmitAsync(It.IsAny<LlmBudgetRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [MemberData(nameof(EveryRoutedPath))]
    public async Task TheGateway_CallsTheClientTheSelectorReturns_WhenNotLocalOnly(string path)
    {
        var selector = SelectorThatReturns(_openRouter, localOnly: false);

        await Paths[path](CreateSut(selector.Object), OpenRouterModel, SystemText, UserText);

        _openRouter.Calls.Should().Equal([OpenRouterModel]);
    }

    /// <summary>
    /// Nel ciclo instradato il salto per override non chiude la risposta: passa al ripiego, e non registra un guasto del
    /// provider saltato.
    /// </summary>
    [Theory]
    [MemberData(nameof(RoutedPathsWithAFallbackChain))]
    public async Task TheGateway_SkipsAClientThatIsNotLocal_AndGoesOnToTheLocalFallback_WithoutRecordingAFailure(string path)
    {
        var selector = SelectorThatReturns(_openRouter, localOnly: true, fallback: _ollama);

        await Paths[path](CreateSut(selector.Object), OpenRouterModel, SystemText, UserText);

        _ollama.Calls.Should().Equal([LocalModel]);
        _openRouter.Calls.Should().BeEmpty();
        selector.Verify(s => s.RecordFailure(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>(), It.IsAny<LlmCompletionResult?>()), Times.Never);
        _circuits.Verify(c => c.RecordFailure(It.IsAny<string>(), It.IsAny<long>()), Times.Never);
        _costs.Verify(c => c.LogFailureAsync(
            It.IsAny<string?>(), It.IsAny<LlmUserContext>(), It.IsAny<long>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// Nella catena con modello preferito l'override si ricontrolla a ogni salto, non solo sul preferito. Qui Ollama
    /// fallisce e il selettore, con una lettura vecchia dell'override, propone OpenRouter.
    /// </summary>
    [Fact]
    public async Task TheChain_DoesNotCallAClientThatIsNotLocal_OnALaterHop_EvenWhenTheSelectorOffersIt()
    {
        var selector = SelectorThatReturns(_openRouter, localOnly: true, fallback: _openRouter);
        _ollama.Fails = true;

        var result = await CreateSut(selector.Object)
            .GenerateCompletionWithModelFallbackAsync(LocalModel, SystemText, UserText, RequestSource.Manual);

        result.Success.Should().BeFalse();
        _ollama.Calls.Should().Equal([LocalModel]);
        _openRouter.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutTheOverride_TheChain_FollowsTheSelectorToAClientThatIsNotLocal()
    {
        var selector = SelectorThatReturns(_openRouter, localOnly: false, fallback: _openRouter);
        _ollama.Fails = true;

        var result = await CreateSut(selector.Object)
            .GenerateCompletionWithModelFallbackAsync(LocalModel, SystemText, UserText, RequestSource.Manual);

        result.Success.Should().BeTrue();
        _openRouter.Calls.Should().Equal([OpenRouterModel]);
    }

    // ─── Supporto ──────────────────────────────────────────────────────────────────────────────

    private ILlmClient[] Clients() => [_ollama, _openRouter, _deepSeek]; // l'ordine di KnowledgeBaseServiceExtensions

    private List<string> AllCalls() => [.. _ollama.Calls, .. _openRouter.Calls, .. _deepSeek.Calls];

    private void OverrideActive(bool active) =>
        _override.Setup(o => o.IsForceOllamaOnlyAsync(It.IsAny<CancellationToken>())).ReturnsAsync(active);

    private void RouteTo(string provider, string model) =>
        _routing
            .Setup(r => r.SelectProvider(It.IsAny<LlmUserContext>(), It.IsAny<RagStrategy>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .Returns(new LlmRoutingDecision(provider, model, "test"));

    private void MakeOllamaUnavailable(string condition)
    {
        switch (condition)
        {
            case "circuit open":
                _circuits.Setup(c => c.AllowsRequests("Ollama")).Returns(false);
                _circuits.Setup(c => c.GetState("Ollama")).Returns(CircuitState.Open);
                break;
            case "unhealthy":
                var status = new ProviderHealthStatus();
                for (var i = 0; i < 3; i++)
                {
                    status.RecordHealthCheck(success: false);
                }

                status.IsAvailable().Should().BeFalse("three failed checks make a provider unhealthy, or this proves nothing");
                _health.Setup(h => h.GetProviderHealth("Ollama")).Returns(status);
                break;
            case "disabled":
                _settings.Providers["Ollama"].Enabled = false;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(condition), condition, null);
        }
    }

    private IAgentReserveModelProvider DegradeTo(string reserveModel)
    {
        var reserve = new Mock<IAgentReserveModelProvider>();
        reserve.Setup(r => r.GetReserveModelAsync(It.IsAny<CancellationToken>())).ReturnsAsync(reserveModel);
        _gate.Setup(g => g.IsDegradedAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _gate
            .Setup(g => g.IsCheaperReserveAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        return reserve.Object;
    }

    /// <summary>Una risposta, una risposta in streaming o una chat del profilo: il codice d'errore con cui finisce.</summary>
    private async Task<string?> AnswerWith(string path, string primary, string reserve)
    {
        var sut = CreateSut();
        switch (path)
        {
            case AnswerPath:
                var answer = await sut.GenerateAnswerAsync(Answer(primary, SystemText, UserText) with { FallbackModelId = reserve });
                return answer.Metadata.GetValueOrDefault("error_code");
            case AnswerStreamPath:
                var chunks = await Collect(sut.GenerateAnswerStreamAsync(Answer(primary, SystemText, UserText) with { FallbackModelId = reserve }));
                return chunks.LastOrDefault()?.ErrorCode;
            case ChatPath:
                var chat = await sut.ChatAsync(Chat(primary, SystemText, UserText) with { FallbackModelId = reserve });
                return chat.Metadata.GetValueOrDefault("error_code");
            default:
                throw new ArgumentOutOfRangeException(nameof(path), path, null);
        }
    }

    private void NothingWasAdmittedOrRecorded()
    {
        _gate.Verify(g => g.AdmitAsync(It.IsAny<LlmBudgetRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _circuits.Verify(c => c.RecordFailure(It.IsAny<string>(), It.IsAny<long>()), Times.Never);
        _circuits.Verify(c => c.RecordSuccess(It.IsAny<string>(), It.IsAny<long>()), Times.Never);
        _costs.Verify(c => c.LogFailureAsync(
            It.IsAny<string?>(), It.IsAny<LlmUserContext>(), It.IsAny<long>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()), Times.Never);
        _costs.Verify(c => c.LogSuccessAsync(
            It.IsAny<LlmCompletionResult>(), It.IsAny<LlmUserContext>(), It.IsAny<long>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// Un selettore che restituisce <paramref name="client"/> e dice <paramref name="localOnly"/>, come uno che ha letto
    /// l'override in un altro momento. Il ripiego è <paramref name="fallback"/>, oppure nessuno.
    /// </summary>
    private Mock<ILlmProviderSelector> SelectorThatReturns(ILlmClient client, bool localOnly, ILlmClient? fallback = null)
    {
        var selector = new Mock<ILlmProviderSelector>();
        selector
            .Setup(s => s.SelectProviderAsync(
                It.IsAny<LlmUserContext>(), It.IsAny<RagStrategy>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderSelectionResult(client, new LlmRoutingDecision(client.ProviderName, OpenRouterModel, "test")));
        selector
            .Setup(s => s.GetNextFallbackAsync(It.IsAny<string>(), It.IsAny<HashSet<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(fallback is null
                ? ProviderSelectionResult.NoProvider("none left")
                : new ProviderSelectionResult(fallback, new LlmRoutingDecision(
                    fallback.ProviderName, fallback.IsLocal ? LocalModel : OpenRouterModel, "fallback")));
        selector.Setup(s => s.IsLocalOnlyAsync(It.IsAny<CancellationToken>())).ReturnsAsync(localOnly);
        return selector;
    }

    private LlmProviderSelector CreateSelector() =>
        new(Clients(), _routing.Object, _circuits.Object, Options.Create(_settings), _catalog.Object,
            NullLogger<LlmProviderSelector>.Instance,
            healthCheckService: _health.Object,
            emergencyOverrideService: _override.Object);

    private HybridLlmService CreateSut(IAgentReserveModelProvider? reserveModels = null) =>
        CreateSut(CreateSelector(), reserveModels);

    private HybridLlmService CreateSut(ILlmProviderSelector selector, IAgentReserveModelProvider? reserveModels = null) =>
        new(Clients(), selector, _circuits.Object, _costs.Object, NullLogger<HybridLlmService>.Instance,
            budgetGate: _gate.Object,
            reserveModels: reserveModels);

    private static async Task<List<StreamChunk>> Collect(IAsyncEnumerable<StreamChunk> stream)
    {
        var chunks = new List<StreamChunk>();
        await foreach (var chunk in stream)
        {
            chunks.Add(chunk);
        }

        return chunks;
    }
}
