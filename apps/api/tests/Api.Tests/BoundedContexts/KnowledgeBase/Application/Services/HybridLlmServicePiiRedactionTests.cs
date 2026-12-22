using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Models;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.LlmManagement;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.DependencyInjection;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;
using Api.Services;
using Api.Services.LlmClients;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;
using LlmUserContext = Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects.LlmUserContext;
using RagStrategy = Api.BoundedContexts.KnowledgeBase.Domain.Enums.RagStrategy;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services;

/// <summary>
/// #5462: ogni metodo del gateway toglie i dati personali dal testo diretto a OpenRouter, e lo lascia
/// com'è verso un provider locale. Prima, le varianti con modello esplicito e il ramo visione dei due
/// metodi multimodali mandavano il testo così com'era. Il detector è quello vero: un doppio che
/// sostituisce tutto passerebbe anche se il gateway gli desse il testo sbagliato.
/// <para>
/// Fa eccezione C1 di #5471, che usa un doppio: un timeout vero della regex non si produce su un
/// testo di prova, e quel test misura cosa fa il gateway quando il detector lancia.
/// </para>
/// <para>
/// #5466: il criterio è <see cref="ILlmClient.IsLocal"/>. La rimozione vale per ogni client che non è locale,
/// quindi anche per DeepSeek, che è la destinazione di Balanced quando il database non ha una riga
/// (<c>DefaultStrategyModelMappings</c>). Ogni doppio dichiara la sua località, come i client veri.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5462")]
public sealed class HybridLlmServicePiiRedactionTests
{
    private const string Email = "mario.rossi@example.com";
    private const string Placeholder = "[REDACTED_EMAIL]";
    private const string OpenRouterModel = "meta-llama/llama-3.3-70b-instruct";
    private const string LocalModel = "llama3.2:3b";
    private const string DeepSeekModel = "deepseek-flash";
    private const string ProbeModel = "probe-model:1b";
    private const string CleanSystem = "Sei l'arbitro del gioco.";
    private const string CleanUser = "Chi inizia il turno?";
    private const string UserWithEmail = "Scrivimi a " + Email + " quando tocca a me.";
    private const string UserRedacted = "Scrivimi a " + Placeholder + " quando tocca a me.";
    private const string SystemWithEmail = "I reclami vanno a " + Email + ".";
    private const string SystemRedacted = "I reclami vanno a " + Placeholder + ".";

    private static readonly ImageContentPart Image = new("aGVsbG8=", "image/png");

    private readonly Mock<ILlmClient> _openRouter = new();
    private readonly Mock<ILlmClient> _local = new();
    private readonly Mock<ILlmClient> _deepSeek = new();
    private readonly Mock<ILlmProviderSelector> _selector = new();
    private readonly Mock<ICircuitBreakerRegistry> _circuitBreakers = new();
    private readonly Mock<ILlmCostService> _costService = new();
    private readonly Mock<ILlmBudgetGate> _gate = new();
    private readonly List<ReceivedCall> _calls = [];

    /// <summary>
    /// Ciò che un client ha ricevuto in una chiamata: il testo per ruolo, le parti se ci sono, e se è arrivata dai
    /// metodi che chiedono di non ragionare (<see cref="ILlmReasoningSwitch"/>, #4381).
    /// </summary>
    private sealed record ReceivedCall(
        string Provider, string System, string User, IReadOnlyList<ContentPart>? Parts = null, bool WithoutReasoning = false);

    /// <summary>Il tipo di <c>GenerateJsonAsync</c>: la risposta dei doppi lo riempie.</summary>
    private sealed class JsonProbe
    {
        public string? Value { get; set; }
    }

    public HybridLlmServicePiiRedactionTests()
    {
        // Come DeepSeekLlmClient: ha la visione e sa chiedere di non ragionare. As<T>() va prima di ogni .Object.
        var deepSeekReasoning = _deepSeek.As<ILlmReasoningSwitch>();
        Wire(_openRouter, "OpenRouter", OpenRouterModel, vision: true, local: false);
        Wire(_local, "Ollama", LocalModel, vision: false, local: true); // come Ollama, che non ha la visione
        Wire(_deepSeek, "DeepSeek", DeepSeekModel, vision: true, local: false);
        WireWithoutReasoning(deepSeekReasoning, "DeepSeek", DeepSeekModel);
        RouteTo(_openRouter, "OpenRouter", OpenRouterModel);
        _selector
            .Setup(s => s.GetNextFallbackAsync(It.IsAny<string>(), It.IsAny<HashSet<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ProviderSelectionResult.NoProvider("none left"));
        _gate.Setup(g => g.AdmitAsync(It.IsAny<LlmBudgetRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new LlmBudgetAdmission
            {
                ReservationId = Guid.NewGuid(),
                Rejection = LlmBudgetRejection.None,
                BudgetClass = LlmBudgetClass.Answer,
                EstimatedCostUsd = 0.004m,
            });
    }

    /// <summary>
    /// Ogni metodo pubblico del gateway, con il modo di chiamarlo: (gateway, modello, sistema, utente).
    /// Il modello conta per i metodi che lo ricevono; gli altri seguono il selettore.
    /// <see cref="EveryPublicMethodOfTheGateway_HasARowHere"/> fallisce se un metodo pubblico non ha la sua riga.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, Func<HybridLlmService, string, string, string, Task>> Paths =
        new Dictionary<string, Func<HybridLlmService, string, string, string, Task>>(StringComparer.Ordinal)
        {
            ["GenerateCompletionAsync(String, String, RequestSource, CancellationToken)"] =
                (sut, _, systemText, userText) => sut.GenerateCompletionAsync(systemText, userText, RequestSource.Manual),
            ["GenerateCompletionAsync(String, String, User, RagStrategy, RequestSource, CancellationToken)"] =
                (sut, _, systemText, userText) => sut.GenerateCompletionAsync(
                    systemText, userText, user: null, strategy: RagStrategy.Balanced, source: RequestSource.Manual),
            ["GenerateCompletionStreamAsync(String, String, RequestSource, CancellationToken)"] =
                (sut, _, systemText, userText) => Drain(sut.GenerateCompletionStreamAsync(systemText, userText, RequestSource.Manual)),
            ["GenerateCompletionStreamAsync(String, String, User, RagStrategy, RequestSource, CancellationToken)"] =
                (sut, _, systemText, userText) => Drain(sut.GenerateCompletionStreamAsync(
                    systemText, userText, user: null, strategy: RagStrategy.Balanced, source: RequestSource.Manual)),
            [AnswerPath] =
                (sut, model, systemText, userText) => sut.GenerateAnswerAsync(Answer(model, systemText, userText)),
            [AnswerStreamPath] =
                (sut, model, systemText, userText) => Drain(sut.GenerateAnswerStreamAsync(Answer(model, systemText, userText))),
            ["ChatAsync(LlmChatRequest, CancellationToken)"] =
                (sut, model, systemText, userText) => sut.ChatAsync(Chat(model, systemText, userText)),
            ["GenerateJsonAsync<T>(String, String, RequestSource, CancellationToken)"] =
                (sut, _, systemText, userText) => sut.GenerateJsonAsync<JsonProbe>(systemText, userText, RequestSource.Manual),
            ["GenerateJsonAsync<T>(String, String, User, RagStrategy, RequestSource, CancellationToken)"] =
                (sut, _, systemText, userText) => sut.GenerateJsonAsync<JsonProbe>(
                    systemText, userText, user: null, strategy: RagStrategy.Balanced, source: RequestSource.Manual),
            [WithModel] =
                (sut, model, systemText, userText) => sut.GenerateCompletionWithModelAsync(model, systemText, userText, RequestSource.Manual),
            [StreamWithModel] =
                (sut, model, systemText, userText) => Drain(sut.GenerateCompletionStreamWithModelAsync(model, systemText, userText, RequestSource.Manual)),
            [WithModelFallback] =
                (sut, model, systemText, userText) => sut.GenerateCompletionWithModelFallbackAsync(model, systemText, userText, RequestSource.Manual),
            [Multimodal] =
                (sut, _, systemText, userText) => sut.GenerateMultimodalCompletionAsync(WithImage(systemText, userText), RequestSource.Manual),
            [MultimodalStream] =
                (sut, _, systemText, userText) => Drain(sut.GenerateMultimodalCompletionStreamAsync(WithImage(systemText, userText), RequestSource.Manual)),
        };

    private const string AnswerPath = "GenerateAnswerAsync(LlmAnswerRequest, CancellationToken)";
    private const string ChatPath = "ChatAsync(LlmChatRequest, CancellationToken)";
    private const string RoutedPath = "GenerateCompletionAsync(String, String, RequestSource, CancellationToken)";
    private const string RoutedStreamPath = "GenerateCompletionStreamAsync(String, String, RequestSource, CancellationToken)";
    private const string RoutedJsonPath = "GenerateJsonAsync<T>(String, String, RequestSource, CancellationToken)";
    private const string AnswerStreamPath = "GenerateAnswerStreamAsync(LlmAnswerRequest, CancellationToken)";
    private const string WithModel = "GenerateCompletionWithModelAsync(String, String, String, RequestSource, Nullable<Int32>, CancellationToken)";
    private const string StreamWithModel = "GenerateCompletionStreamWithModelAsync(String, String, String, RequestSource, Nullable<Double>, Nullable<Int32>, CancellationToken)";
    private const string WithModelFallback = "GenerateCompletionWithModelFallbackAsync(String, String, String, RequestSource, Nullable<Int32>, CancellationToken)";
    private const string Multimodal = "GenerateMultimodalCompletionAsync(IReadOnlyList<LlmMessage>, RequestSource, CancellationToken)";
    private const string MultimodalStream = "GenerateMultimodalCompletionStreamAsync(IReadOnlyList<LlmMessage>, RequestSource, CancellationToken)";

    public static TheoryData<string> AllPaths() => new(Paths.Keys.Order(StringComparer.Ordinal));

    /// <summary>I metodi che fino a #5462 mandavano il testo così com'era.</summary>
    public static TheoryData<string> PathsUncoveredBefore5462() => new(WithModel, StreamWithModel, WithModelFallback, Multimodal, MultimodalStream);

    public static TheoryData<string> VisionPaths() => new(Multimodal, MultimodalStream);

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task AnEmailInTheUserText_ReachesOpenRouterRedacted(string path)
    {
        await Paths[path](CreateSut(), OpenRouterModel, CleanSystem, UserWithEmail);

        var texts = TextsReceivedBy("OpenRouter");
        texts.Should().NotBeEmpty("the call has to reach OpenRouter, or this proves nothing");
        texts.Should().Contain(t => t.Contains(Placeholder, StringComparison.Ordinal));
        texts.Should().NotContain(t => t.Contains(Email, StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task AnEmailInTheUserText_ReachesALocalProviderAsWritten(string path)
    {
        RouteTo(_local, "Ollama", LocalModel);
        // Nessun client locale ha la visione oggi: qui ce l'ha, perché le righe multimodali provino che il
        // criterio guarda il client chiamato. Il caso di produzione è nel test sul ramo visione qui sotto.
        _local.Setup(c => c.SupportsVision).Returns(true);

        await Paths[path](CreateSut(), LocalModel, CleanSystem, UserWithEmail);

        var texts = TextsReceivedBy("Ollama");
        texts.Should().NotBeEmpty("the call has to reach the local provider, or this proves nothing");
        texts.Should().Contain(t => t.Contains(Email, StringComparison.Ordinal));
        texts.Should().NotContain(t => t.Contains(Placeholder, StringComparison.Ordinal));
        TextsReceivedBy("OpenRouter").Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(PathsUncoveredBefore5462))]
    public async Task AnEmailInTheUserText_IsReplaced_AndTheSystemPromptArrivesAsWritten(string path)
    {
        await Paths[path](CreateSut(), OpenRouterModel, CleanSystem, UserWithEmail);

        var call = _calls.Should().ContainSingle().Subject;
        call.Provider.Should().Be("OpenRouter");
        call.User.Should().Be(UserRedacted);
        call.System.Should().Be(CleanSystem);
    }

    [Theory]
    [MemberData(nameof(PathsUncoveredBefore5462))]
    public async Task AnEmailInTheSystemPrompt_IsReplaced_AndTheUserTextArrivesAsWritten(string path)
    {
        await Paths[path](CreateSut(), OpenRouterModel, SystemWithEmail, CleanUser);

        var call = _calls.Should().ContainSingle().Subject;
        call.Provider.Should().Be("OpenRouter");
        call.System.Should().Be(SystemRedacted);
        call.User.Should().Be(CleanUser);
    }

    [Theory]
    [MemberData(nameof(VisionPaths))]
    public async Task TheVisionBranch_ReplacesTheText_AndPassesTheImageAsItIs(string path)
    {
        await Paths[path](CreateSut(), OpenRouterModel, CleanSystem, UserWithEmail);

        var call = _calls.Should().ContainSingle().Subject;
        call.Parts.Should().NotBeNull("the call has to go down the vision branch, which passes the messages");
        call.Parts!.OfType<ImageContentPart>().Should().ContainSingle().Which.Should().Be(Image);
        call.User.Should().Be(UserRedacted);
    }

    /// <summary>
    /// Il ramo visione chiama il client instradato se ha la visione, altrimenti il primo che ce l'ha. In produzione
    /// Ollama non l'ha: una foto instradata su Ollama va a OpenRouter, e il testo si ripulisce per il client chiamato,
    /// non per quello instradato.
    /// </summary>
    [Theory]
    [MemberData(nameof(VisionPaths))]
    public async Task TheVisionBranch_RoutedToAClientWithoutVision_RedactsForTheClientItCalls(string path)
    {
        RouteTo(_local, "Ollama", LocalModel);

        await Paths[path](CreateSut(), LocalModel, CleanSystem, UserWithEmail);

        var call = _calls.Should().ContainSingle().Subject;
        call.Provider.Should().Be("OpenRouter");
        call.Parts.Should().NotBeNull("the call has to go down the vision branch, which passes the messages");
        call.User.Should().Be(UserRedacted);
    }

    /// <summary>Il tetto conta il testo che parte, come i percorsi già coperti: il segnaposto è più corto dell'indirizzo.</summary>
    [Theory]
    [MemberData(nameof(PathsUncoveredBefore5462))]
    public async Task TheBudget_CountsTheTextThatIsSent(string path)
    {
        await Paths[path](CreateSut(), OpenRouterModel, CleanSystem, UserWithEmail);

        _gate.Verify(g => g.AdmitAsync(
            It.Is<LlmBudgetRequest>(r => r.PromptCharacters == CleanSystem.Length + UserRedacted.Length),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TheFallback_ReplacesTheTextOnTheHopToOpenRouter()
    {
        FailsOn(_local, "Ollama", LocalModel);
        _selector
            .Setup(s => s.GetNextFallbackAsync("Ollama", It.IsAny<HashSet<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderSelectionResult(_openRouter.Object, new LlmRoutingDecision("OpenRouter", OpenRouterModel, "fallback")));

        await CreateSut().GenerateCompletionWithModelFallbackAsync(LocalModel, CleanSystem, UserWithEmail, RequestSource.Manual);

        _calls.Select(c => (c.Provider, c.User)).Should().Equal(("Ollama", UserWithEmail), ("OpenRouter", UserRedacted));
    }

    /// <summary>Ogni salto parte dal testo originale: quello ripulito per OpenRouter non passa al provider locale.</summary>
    [Fact]
    public async Task TheFallback_StartsEachHopFromTheOriginalText()
    {
        FailsOn(_openRouter, "OpenRouter", OpenRouterModel);
        _selector
            .Setup(s => s.GetNextFallbackAsync("OpenRouter", It.IsAny<HashSet<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderSelectionResult(_local.Object, new LlmRoutingDecision("Ollama", LocalModel, "fallback")));

        await CreateSut().GenerateCompletionWithModelFallbackAsync(OpenRouterModel, CleanSystem, UserWithEmail, RequestSource.Manual);

        _calls.Select(c => (c.Provider, c.User)).Should().Equal(("OpenRouter", UserRedacted), ("Ollama", UserWithEmail));
    }

    /// <summary>
    /// #5466: DeepSeek è un servizio esterno, e il testo gli arriva ripulito su ogni percorso. Le risposte gli chiedono
    /// di non ragionare (#4381), con metodi suoi: qui si vede che anche quel ramo riceve il testo ripulito.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllPaths))]
    [Trait("Issue", "5466")]
    public async Task AnEmailInTheUserText_ReachesDeepSeekRedacted(string path)
    {
        RouteTo(_deepSeek, "DeepSeek", DeepSeekModel);

        await Paths[path](CreateSut(), DeepSeekModel, CleanSystem, UserWithEmail);

        var calls = _calls.Where(c => c.Provider == "DeepSeek").ToList();
        calls.Should().NotBeEmpty("the call has to reach DeepSeek, or this proves nothing");
        calls.Should().Contain(c => c.User.Contains(Placeholder, StringComparison.Ordinal));
        calls.Should().NotContain(c => c.User.Contains(Email, StringComparison.Ordinal) || c.System.Contains(Email, StringComparison.Ordinal));
        var isAnswer = path is AnswerPath or AnswerStreamPath;
        calls.Should().OnlyContain(
            c => c.WithoutReasoning == isAnswer,
            "an answer goes down the branch that asks DeepSeek not to reason, and every other call does not");
    }

    [Theory]
    [MemberData(nameof(AllPaths))]
    [Trait("Issue", "5466")]
    public async Task AnEmailInTheSystemPrompt_ReachesDeepSeekRedacted_AndTheUserTextAsWritten(string path)
    {
        RouteTo(_deepSeek, "DeepSeek", DeepSeekModel);

        await Paths[path](CreateSut(), DeepSeekModel, SystemWithEmail, CleanUser);

        var call = _calls.Should().ContainSingle().Subject;
        call.Provider.Should().Be("DeepSeek");
        call.System.Should().Contain(SystemRedacted).And.NotContain(Email); // i percorsi JSON aggiungono le loro istruzioni
        call.User.Should().Be(CleanUser);
    }

    [Fact]
    [Trait("Issue", "5466")]
    public async Task TheFallback_ReplacesTheTextOnTheHopToDeepSeek()
    {
        FailsOn(_local, "Ollama", LocalModel);
        _selector
            .Setup(s => s.GetNextFallbackAsync("Ollama", It.IsAny<HashSet<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderSelectionResult(_deepSeek.Object, new LlmRoutingDecision("DeepSeek", DeepSeekModel, "fallback")));

        await CreateSut().GenerateCompletionWithModelFallbackAsync(LocalModel, CleanSystem, UserWithEmail, RequestSource.Manual);

        _calls.Select(c => (c.Provider, c.User)).Should().Equal(("Ollama", UserWithEmail), ("DeepSeek", UserRedacted));
    }

    /// <summary>Il testo ripulito per DeepSeek non passa al salto successivo, verso il provider locale.</summary>
    [Fact]
    [Trait("Issue", "5466")]
    public async Task TheFallback_StartsEachHopFromTheOriginalText_AfterDeepSeek()
    {
        FailsOn(_deepSeek, "DeepSeek", DeepSeekModel);
        _selector
            .Setup(s => s.GetNextFallbackAsync("DeepSeek", It.IsAny<HashSet<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderSelectionResult(_local.Object, new LlmRoutingDecision("Ollama", LocalModel, "fallback")));

        await CreateSut().GenerateCompletionWithModelFallbackAsync(DeepSeekModel, CleanSystem, UserWithEmail, RequestSource.Manual);

        _calls.Select(c => (c.Provider, c.User)).Should().Equal(("DeepSeek", UserRedacted), ("Ollama", UserWithEmail));
    }

    /// <summary>
    /// I salti in cui il secondo client lo sceglie il fallback, con il modo di arrivarci: (gateway, modello del primo,
    /// modello del secondo). Nei metodi instradati, e nel JSON che li usa, lo sceglie il selettore
    /// (<c>GetNextFallbackAsync</c>); nelle risposte e nella chat è il modello di riserva della richiesta. Gli altri salti
    /// del gateway hanno i loro test: il fallback con modello esplicito (<c>TheFallback_*</c>), il ritorno dalla riserva
    /// del degrado al modello instradato (<see cref="TheDegradeHop_BackToTheRoutedModel_RedactsTheOriginalText_ForTheClientItCalls"/>)
    /// e la chiamata con la foto che ripiega sul testo
    /// (<see cref="AFailedVisionCall_FallsBackToTheText_FromTheOriginalMessages"/>). L'elenco non ha un controllo di
    /// completezza come <see cref="Paths"/>: un salto nuovo va aggiunto a mano.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, Func<HybridLlmService, string, string, Task>> Hops =
        new Dictionary<string, Func<HybridLlmService, string, string, Task>>(StringComparer.Ordinal)
        {
            [RoutedPath] = (sut, _, _) => sut.GenerateCompletionAsync(CleanSystem, UserWithEmail, RequestSource.Manual),
            [RoutedJsonPath] = (sut, _, _) => sut.GenerateJsonAsync<JsonProbe>(CleanSystem, UserWithEmail, RequestSource.Manual),
            [AnswerPath] = (sut, first, second) =>
                sut.GenerateAnswerAsync(Answer(first, CleanSystem, UserWithEmail) with { FallbackModelId = second }),
            [AnswerStreamPath] = (sut, first, second) =>
                Drain(sut.GenerateAnswerStreamAsync(Answer(first, CleanSystem, UserWithEmail) with { FallbackModelId = second })),
            [ChatPath] = (sut, first, second) =>
                sut.ChatAsync(Chat(first, CleanSystem, UserWithEmail) with { FallbackModelId = second }),
        };

    /// <summary>Ogni posto, nelle due direzioni: dal client locale a uno esterno, e da uno esterno a quello locale.</summary>
    public static TheoryData<string, bool> HopsInBothDirections()
    {
        var data = new TheoryData<string, bool>();
        foreach (var path in Hops.Keys.Order(StringComparer.Ordinal))
        {
            data.Add(path, true);
            data.Add(path, false);
        }

        return data;
    }

    /// <summary>
    /// #5466: dopo un primo client che fallisce, il secondo riceve il testo originale ripulito per sé. Dal client locale a
    /// DeepSeek il testo arriva ripulito, anche se il primo l'aveva ricevuto com'era; da OpenRouter al client locale
    /// arriva com'era, anche se il primo l'aveva ricevuto ripulito.
    /// </summary>
    [Theory]
    [MemberData(nameof(HopsInBothDirections))]
    [Trait("Issue", "5466")]
    public async Task EveryHop_RedactsTheOriginalText_ForTheClientItCalls(string path, bool fromTheLocalClient)
    {
        var (first, firstName, firstModel) = fromTheLocalClient
            ? (_local, "Ollama", LocalModel)
            : (_openRouter, "OpenRouter", OpenRouterModel);
        var (second, secondName, secondModel) = fromTheLocalClient
            ? (_deepSeek, "DeepSeek", DeepSeekModel)
            : (_local, "Ollama", LocalModel);
        FailsEverywhereOn(first, firstName, firstModel);
        RouteTo(first, firstName, firstModel);
        _selector
            .Setup(s => s.GetNextFallbackAsync(firstName, It.IsAny<HashSet<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderSelectionResult(second.Object, new LlmRoutingDecision(secondName, secondModel, "fallback")));

        await Hops[path](CreateSut(), firstModel, secondModel);

        var expected = fromTheLocalClient
            ? new[] { (firstName, UserWithEmail), (secondName, UserRedacted) }
            : new[] { (firstName, UserRedacted), (secondName, UserWithEmail) };
        _calls.Select(c => (c.Provider, c.User)).Should().Equal(expected);
    }

    /// <summary>
    /// Il degrado del budget (#4166) fa rispondere prima il modello di riserva; se la riserva non risponde, il gateway
    /// torna al modello instradato. Il salto c'è nel ciclo dei metodi instradati e nello streaming instradato, che lo ha
    /// suo: (gateway).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, Func<HybridLlmService, Task>> DegradeHops =
        new Dictionary<string, Func<HybridLlmService, Task>>(StringComparer.Ordinal)
        {
            [RoutedPath] = sut => sut.GenerateCompletionAsync(CleanSystem, UserWithEmail, RequestSource.Manual),
            [RoutedStreamPath] = sut => Drain(sut.GenerateCompletionStreamAsync(CleanSystem, UserWithEmail, RequestSource.Manual)),
        };

    public static TheoryData<string, bool> DegradeHopsInBothDirections()
    {
        var data = new TheoryData<string, bool>();
        foreach (var path in DegradeHops.Keys.Order(StringComparer.Ordinal))
        {
            data.Add(path, true);
            data.Add(path, false);
        }

        return data;
    }

    /// <summary>
    /// #5466: la riserva fallisce, e il modello instradato riceve il testo originale ripulito per sé. Dalla riserva
    /// locale a DeepSeek arriva ripulito; dalla riserva su OpenRouter al client locale arriva com'era.
    /// </summary>
    [Theory]
    [MemberData(nameof(DegradeHopsInBothDirections))]
    [Trait("Issue", "5466")]
    public async Task TheDegradeHop_BackToTheRoutedModel_RedactsTheOriginalText_ForTheClientItCalls(string path, bool fromTheLocalClient)
    {
        var (reserve, reserveName, reserveModel) = fromTheLocalClient
            ? (_local, "Ollama", LocalModel)
            : (_openRouter, "OpenRouter", OpenRouterModel);
        var (routed, routedName, routedModel) = fromTheLocalClient
            ? (_deepSeek, "DeepSeek", DeepSeekModel)
            : (_local, "Ollama", LocalModel);
        FailsEverywhereOn(reserve, reserveName, reserveModel);
        RouteTo(routed, routedName, routedModel);
        var reserveModels = new Mock<IAgentReserveModelProvider>();
        reserveModels.Setup(r => r.GetReserveModelAsync(It.IsAny<CancellationToken>())).ReturnsAsync(reserveModel);
        _gate.Setup(g => g.IsDegradedAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _gate
            .Setup(g => g.IsCheaperReserveAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        await DegradeHops[path](CreateSut(reserveModels.Object));

        var expected = fromTheLocalClient
            ? new[] { (reserveName, UserWithEmail), (routedName, UserRedacted) }
            : new[] { (reserveName, UserRedacted), (routedName, UserWithEmail) };
        _calls.Select(c => (c.Provider, c.User)).Should().Equal(expected);
    }

    /// <summary>
    /// #5466: se la chiamata con la foto fallisce, il metodo multimodale ripiega sul testo instradato, e il testo riparte
    /// dai messaggi originali, non da quelli ripuliti per il client della visione: il client locale lo riceve com'era.
    /// La direzione opposta non c'è: nei doppi, come in Ollama, il client locale non ha la visione.
    /// </summary>
    [Fact]
    [Trait("Issue", "5466")]
    public async Task AFailedVisionCall_FallsBackToTheText_FromTheOriginalMessages()
    {
        RouteTo(_local, "Ollama", LocalModel); // il client instradato non ha la visione: la foto va a OpenRouter
        _openRouter
            .Setup(c => c.GenerateCompletionAsync(
                It.IsAny<string>(), It.IsAny<IReadOnlyList<LlmMessage>>(), It.IsAny<double>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<string, IReadOnlyList<LlmMessage>, double, int, CancellationToken>((_, messages, _, _, _) =>
                _calls.Add(FromMessages("OpenRouter", messages)))
            .ReturnsAsync(LlmCompletionResult.CreateFailure("502 Bad Gateway"));

        await CreateSut().GenerateMultimodalCompletionAsync(WithImage(CleanSystem, UserWithEmail), RequestSource.Manual);

        _calls.Select(c => (c.Provider, c.User)).Should().Equal(("OpenRouter", UserRedacted), ("Ollama", UserWithEmail));
    }

    /// <summary>
    /// Balanced va a DeepSeek quando il database non ha una riga, e DeepSeek ha la visione: una foto con un testo, sul
    /// percorso predefinito, va lì. Il testo arriva ripulito e l'immagine com'è.
    /// </summary>
    [Theory]
    [MemberData(nameof(VisionPaths))]
    [Trait("Issue", "5466")]
    public async Task TheVisionBranch_OnTheDefaultRoute_RedactsForDeepSeek(string path)
    {
        RouteTo(_deepSeek, "DeepSeek", DeepSeekModel);

        await Paths[path](CreateSut(), DeepSeekModel, CleanSystem, UserWithEmail);

        var call = _calls.Should().ContainSingle().Subject;
        call.Provider.Should().Be("DeepSeek");
        call.Parts.Should().NotBeNull("the call has to go down the vision branch, which passes the messages");
        call.Parts!.OfType<ImageContentPart>().Should().ContainSingle().Which.Should().Be(Image);
        call.User.Should().Be(UserRedacted);
    }

    /// <summary>
    /// Gli altri doppi danno al nome e alla località la stessa risposta, quindi un criterio tornato a un elenco di nomi
    /// passerebbe tutti i loro test. Qui il nome e la località non coincidono: un client nuovo che non è locale, e due
    /// nomi noti con la località opposta. Conta solo <see cref="ILlmClient.IsLocal"/> (#5466).
    /// </summary>
    public static TheoryData<string, string, bool> ClientsWhoseNameDoesNotTellTheirLocality()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var path in Paths.Keys.Order(StringComparer.Ordinal))
        {
            data.Add(path, "Mistral", false);
            data.Add(path, "Ollama", false);
            data.Add(path, "OpenRouter", true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ClientsWhoseNameDoesNotTellTheirLocality))]
    [Trait("Issue", "5466")]
    public async Task TheText_IsRedactedByTheLocalityOfTheClient_NotByItsName(string path, string provider, bool local)
    {
        var probe = new Mock<ILlmClient>();
        Wire(probe, provider, ProbeModel, vision: true, local);
        RouteTo(probe, provider, ProbeModel);

        await Paths[path](CreateSut(probe), ProbeModel, CleanSystem, UserWithEmail);

        // Il registro porta il nome passato a Wire, uguale a quello di un altro doppio: chi ha ricevuto lo dicono i doppi.
        TextCalls(probe).Should().BePositive("the text has to reach the client under test, or this proves nothing");
        new[] { _openRouter, _local, _deepSeek }.Sum(TextCalls).Should().Be(0, "a double with the same name must not stand in for it");
        var users = _calls.Select(c => c.User).ToList();
        if (local)
        {
            users.Should().OnlyContain(u => u.Contains(Email, StringComparison.Ordinal), "a local client receives the text as written");
        }
        else
        {
            users.Should().OnlyContain(
                u => u.Contains(Placeholder, StringComparison.Ordinal) && !u.Contains(Email, StringComparison.Ordinal),
                "a client that is not local receives the text redacted, whatever its name");
        }
    }

    /// <summary>Il tetto conta il testo che parte verso DeepSeek, non quello scritto: il segnaposto è più corto dell'indirizzo.</summary>
    [Theory]
    [MemberData(nameof(AllPaths))]
    [Trait("Issue", "5466")]
    public async Task TheBudget_CountsTheTextThatIsSent_ToDeepSeek(string path)
    {
        RouteTo(_deepSeek, "DeepSeek", DeepSeekModel);

        await Paths[path](CreateSut(), DeepSeekModel, CleanSystem, UserWithEmail);

        var call = _calls.Should().ContainSingle().Subject;
        call.User.Should().NotBe(UserWithEmail, "the text has to change on its way, or this proves nothing");
        _gate.Verify(g => g.AdmitAsync(
            It.Is<LlmBudgetRequest>(r => r.PromptCharacters == call.System.Length + call.User.Length),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// Un metodo pubblico nuovo manda testo a un provider: senza una riga in <see cref="Paths"/> nessuna
    /// teoria qui sopra lo prova, ed è così che le varianti con modello esplicito erano rimaste scoperte.
    /// </summary>
    [Fact]
    public void EveryPublicMethodOfTheGateway_HasARowHere()
    {
        var declared = typeof(HybridLlmService)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(Signature)
            .ToList();

        declared.Should().OnlyHaveUniqueItems("two methods with the same key would share one row, and one of them would never run");
        declared.Except(Paths.Keys).Should().BeEmpty("every public method of the gateway sends text to a provider, and needs a row in Paths");
        Paths.Keys.Except(declared).Should().BeEmpty("a row of Paths names a method the gateway no longer has");
    }

    /// <summary>
    /// Un metodo dell'interfaccia con un corpo di default che il gateway non sostituisce chiamerebbe il
    /// provider senza passare da qui: il default di <c>GenerateAnswerAsync</c> chiama il modello senza fallback.
    /// Un metodo che il gateway implementa in modo esplicito è privato, quindi l'inventario dei metodi pubblici
    /// non lo vede: qui si confronta con le righe anche la mappa dell'interfaccia.
    /// </summary>
    [Fact]
    public void EveryMethodOfTheInterface_IsImplementedByTheGateway_AndHasARowHere()
    {
        var map = typeof(HybridLlmService).GetInterfaceMap(typeof(ILlmService));

        map.TargetMethods.Where(m => m.DeclaringType != typeof(HybridLlmService)).Select(m => m.Name)
            .Should().BeEmpty("a default body of ILlmService would reach the provider outside the gateway");
        map.TargetMethods.Select(Signature).Except(Paths.Keys)
            .Should().BeEmpty("every method of ILlmService, also one the gateway implements explicitly, needs a row in Paths");
    }

    /// <summary>
    /// Il detector è un parametro facoltativo del costruttore: se la registrazione smettesse di passarlo, ogni
    /// rimozione si spegnerebbe senza errori, e gli host di integrazione non lo vedrebbero perché sostituiscono
    /// il gateway. Qui le due registrazioni di produzione si risolvono davvero, con doppi al posto del resto.
    /// </summary>
    [Fact]
    public async Task TheProductionRegistration_GivesTheGatewayTheDetector()
    {
        var production = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        production.AddLogging();
        production.AddSingleton<IConfiguration>(configuration);
        production.AddKnowledgeBaseServices(configuration);

        IServiceCollection services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions();
        foreach (var descriptor in production.Where(d => d.ServiceType == typeof(ILlmService) || d.ServiceType == typeof(IPiiDetector)))
        {
            services.Add(descriptor);
        }

        services.AddSingleton(_openRouter.Object);
        services.AddSingleton(_selector.Object);
        services.AddSingleton(_circuitBreakers.Object);
        services.AddSingleton(_costService.Object);

        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var gateway = scope.ServiceProvider.GetRequiredService<ILlmService>();

        await gateway.GenerateCompletionAsync(CleanSystem, UserWithEmail, RequestSource.Manual);

        _calls.Should().ContainSingle().Which.User.Should().Be(UserRedacted);
    }

    /// <summary>
    /// #5471 C1: se il detector lancia, per esempio con una <see cref="RegexMatchTimeoutException"/> su un testo
    /// lungo, la chiamata si ferma lì. Nessuno trasforma il guasto nel testo originale, e il tetto di spesa non
    /// viene prenotato, perché la rimozione precede <c>AdmitAsync</c>. È il comportamento di oggi: qui si fissa.
    /// Il doppio lancia solo sul testo con l'email e lascia passare gli altri, come nel caso reale: il timeout
    /// scatta sul testo lungo dell'utente, dopo che il prompt di sistema è già stato ripulito.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllPaths))]
    [Trait("Issue", "5471")]
    public async Task ADetectorThatThrows_NeverLetsTheTextReachOpenRouter(string path)
    {
        var timeout = new RegexMatchTimeoutException(UserWithEmail, "email", TimeSpan.FromSeconds(1));
        var detector = new Mock<IPiiDetector>(MockBehavior.Strict);
        detector.Setup(d => d.ScanAndRedact(It.Is<string>(s => !s.Contains(Email, StringComparison.Ordinal)))).Returns<string>(s => s);
        detector.Setup(d => d.ScanAndRedact(It.Is<string>(s => s.Contains(Email, StringComparison.Ordinal)))).Throws(timeout);

        var thrown = await Record.ExceptionAsync(() => Paths[path](CreateSut(detector.Object), OpenRouterModel, CleanSystem, UserWithEmail));

        thrown.Should().BeSameAs(timeout, "the call fails closed with the detector's own error, not with a text that went out");
        detector.Verify(
            d => d.ScanAndRedact(It.Is<string>(s => s.Contains(Email, StringComparison.Ordinal))),
            Times.AtLeastOnce(),
            "the user's text has to reach the detector, or this proves nothing");
        _calls.Should().BeEmpty("no text may reach a provider when the redaction failed");
        _gate.Verify(g => g.AdmitAsync(It.IsAny<LlmBudgetRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// #5471 C2: la rimozione non si spegne dalla configurazione. Nessuno legge <c>Gdpr:PiiDetection</c>, e così deve
    /// restare: un <c>Bind</c> renderebbe la tutela spegnibile con una variabile d'ambiente. Le due forme sono quella
    /// di <c>Program.cs</c>, senza configurazione, e quella dei test, che la passano. Un legame fuori dal modulo,
    /// per esempio in <c>Program.cs</c>, lo ferma <c>PiiDetectorOptionsAreNotConfigurableArchitectureTests</c>.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "5471")]
    public void TheGdprSection_DoesNotSwitchOffTheRedaction(bool registrationReceivesTheConfiguration)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Gdpr:PiiDetection:Enabled"] = "false",
                ["Gdpr:PiiDetection:DetectEmails"] = "false",
                ["Gdpr:PiiDetection:DetectPhones"] = "false",
                ["Gdpr:PiiDetection:DetectFiscalCodes"] = "false",
                ["Gdpr:PiiDetection:DetectCreditCards"] = "false",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        if (registrationReceivesTheConfiguration)
        {
            services.AddKnowledgeBaseServices(configuration);
        }
        else
        {
            services.AddKnowledgeBaseServices();
        }

        using var provider = services.BuildServiceProvider();
        var detector = provider.GetRequiredService<IPiiDetector>();

        detector.ScanAndRedact(UserWithEmail).Should().Be(UserRedacted);
        provider.GetServices<IConfigureOptions<PiiDetectorOptions>>().Should().BeEmpty("no section, of any name, may configure the detector");
        provider.GetServices<IPostConfigureOptions<PiiDetectorOptions>>().Should().BeEmpty("no section, of any name, may configure the detector");
    }

    private HybridLlmService CreateSut() =>
        CreateSut(new PiiDetector(Options.Create(new PiiDetectorOptions()), NullLogger<PiiDetector>.Instance));

    private HybridLlmService CreateSut(IPiiDetector piiDetector) =>
        new([_openRouter.Object, _local.Object, _deepSeek.Object], _selector.Object, _circuitBreakers.Object, _costService.Object,
            NullLogger<HybridLlmService>.Instance,
            piiDetector: piiDetector,
            budgetGate: _gate.Object);

    /// <summary>Le chiamate che portano testo al provider, non le letture del nome, della località o delle capacità.</summary>
    private static int TextCalls(Mock<ILlmClient> client) =>
        client.Invocations.Count(i =>
            i.Method.Name.StartsWith("Generate", StringComparison.Ordinal) || i.Method.Name == nameof(ILlmClient.ChatAsync));

    /// <summary>Il gateway con il modello di riserva del degrado (#4166).</summary>
    private HybridLlmService CreateSut(IAgentReserveModelProvider reserveModels) =>
        new([_openRouter.Object, _local.Object, _deepSeek.Object], _selector.Object, _circuitBreakers.Object, _costService.Object,
            NullLogger<HybridLlmService>.Instance,
            piiDetector: new PiiDetector(Options.Create(new PiiDetectorOptions()), NullLogger<PiiDetector>.Instance),
            budgetGate: _gate.Object,
            reserveModels: reserveModels);

    /// <summary>Il gateway con un client in più, in coda agli altri.</summary>
    private HybridLlmService CreateSut(Mock<ILlmClient> extra) =>
        new([_openRouter.Object, _local.Object, _deepSeek.Object, extra.Object], _selector.Object, _circuitBreakers.Object, _costService.Object,
            NullLogger<HybridLlmService>.Instance,
            piiDetector: new PiiDetector(Options.Create(new PiiDetectorOptions()), NullLogger<PiiDetector>.Instance),
            budgetGate: _gate.Object);

    private void RouteTo(Mock<ILlmClient> client, string provider, string model) =>
        _selector
            .Setup(s => s.SelectProviderAsync(
                It.IsAny<LlmUserContext>(), It.IsAny<RagStrategy>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderSelectionResult(client.Object, new LlmRoutingDecision(provider, model, "test")));

    /// <summary>
    /// Un client che registra ogni testo ricevuto, su tutte le sue chiamate, e risponde con un JSON valido. Dichiara la
    /// sua località come il client vero (#5466): un doppio di Moq risponderebbe <c>false</c>, cioè «esterno».
    /// </summary>
    private void Wire(Mock<ILlmClient> client, string provider, string model, bool vision, bool local)
    {
        client.Setup(c => c.ProviderName).Returns(provider);
        client.Setup(c => c.IsLocal).Returns(local);
        client.Setup(c => c.SupportsModel(model)).Returns(true);
        client.Setup(c => c.SupportsVision).Returns(vision);
        client
            .Setup(c => c.GenerateCompletionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<double>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, double, int, CancellationToken>((_, systemText, userText, _, _, _) =>
                _calls.Add(new ReceivedCall(provider, systemText, userText)))
            .ReturnsAsync(() => Success(provider, model));
        client
            .Setup(c => c.GenerateCompletionStreamAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<double>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, double, int, CancellationToken>((_, systemText, userText, _, _, _) =>
                _calls.Add(new ReceivedCall(provider, systemText, userText)))
            .Returns(() => SuccessStream(provider, model));
        client
            .Setup(c => c.GenerateCompletionAsync(
                It.IsAny<string>(), It.IsAny<IReadOnlyList<LlmMessage>>(), It.IsAny<double>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<string, IReadOnlyList<LlmMessage>, double, int, CancellationToken>((_, messages, _, _, _) =>
                _calls.Add(FromMessages(provider, messages)))
            .ReturnsAsync(() => Success(provider, model));
        client
            .Setup(c => c.GenerateCompletionStreamAsync(
                It.IsAny<string>(), It.IsAny<IReadOnlyList<LlmMessage>>(), It.IsAny<double>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<string, IReadOnlyList<LlmMessage>, double, int, CancellationToken>((_, messages, _, _, _) =>
                _calls.Add(FromMessages(provider, messages)))
            .Returns(() => SuccessStream(provider, model));
        client
            .Setup(c => c.ChatAsync(
                It.IsAny<string>(), It.IsAny<IReadOnlyList<LlmChatMessage>>(), It.IsAny<IReadOnlyList<LlmToolDefinition>>(),
                It.IsAny<double>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<string, IReadOnlyList<LlmChatMessage>, IReadOnlyList<LlmToolDefinition>, double, int, CancellationToken>(
                (_, messages, _, _, _, _) => _calls.Add(new ReceivedCall(
                    provider,
                    string.Join("\n", messages.Where(m => m.Role == LlmChatRoles.System).Select(m => m.Content)),
                    string.Join("\n", messages.Where(m => m.Role == LlmChatRoles.User).Select(m => m.Content)))))
            .ReturnsAsync(() => Success(provider, model));
    }

    /// <summary>I metodi senza ragionamento (#4381): registrano il testo come gli altri, e dicono da dove è arrivato.</summary>
    private void WireWithoutReasoning(Mock<ILlmReasoningSwitch> client, string provider, string model)
    {
        client
            .Setup(c => c.GenerateCompletionWithoutReasoningAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<double>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, double, int, CancellationToken>((_, systemText, userText, _, _, _) =>
                _calls.Add(new ReceivedCall(provider, systemText, userText, WithoutReasoning: true)))
            .ReturnsAsync(() => Success(provider, model));
        client
            .Setup(c => c.GenerateCompletionStreamWithoutReasoningAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<double>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, double, int, CancellationToken>((_, systemText, userText, _, _, _) =>
                _calls.Add(new ReceivedCall(provider, systemText, userText, WithoutReasoning: true)))
            .Returns(() => SuccessStream(provider, model));
    }

    /// <summary>Il client fallisce la chiamata di testo, ma la registra: serve per i salti del fallback.</summary>
    private void FailsOn(Mock<ILlmClient> client, string provider, string model) =>
        client
            .Setup(c => c.GenerateCompletionAsync(
                model, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<double>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, double, int, CancellationToken>((_, systemText, userText, _, _, _) =>
                _calls.Add(new ReceivedCall(provider, systemText, userText)))
            .ReturnsAsync(LlmCompletionResult.CreateFailure("502 Bad Gateway"));

    /// <summary>
    /// Come <see cref="FailsOn"/>, su ogni chiamata di testo con quel modello: il completamento, lo stream, che finisce
    /// senza testo, e la chat.
    /// </summary>
    private void FailsEverywhereOn(Mock<ILlmClient> client, string provider, string model)
    {
        FailsOn(client, provider, model);
        client
            .Setup(c => c.GenerateCompletionStreamAsync(
                model, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<double>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, double, int, CancellationToken>((_, systemText, userText, _, _, _) =>
                _calls.Add(new ReceivedCall(provider, systemText, userText)))
            .Returns(() => EmptyStream());
        client
            .Setup(c => c.ChatAsync(
                model, It.IsAny<IReadOnlyList<LlmChatMessage>>(), It.IsAny<IReadOnlyList<LlmToolDefinition>>(),
                It.IsAny<double>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<string, IReadOnlyList<LlmChatMessage>, IReadOnlyList<LlmToolDefinition>, double, int, CancellationToken>(
                (_, messages, _, _, _, _) => _calls.Add(new ReceivedCall(
                    provider,
                    string.Join("\n", messages.Where(m => m.Role == LlmChatRoles.System).Select(m => m.Content)),
                    string.Join("\n", messages.Where(m => m.Role == LlmChatRoles.User).Select(m => m.Content)))))
            .ReturnsAsync(LlmCompletionResult.CreateFailure("502 Bad Gateway"));
    }

    private List<string> TextsReceivedBy(string provider) =>
        _calls.Where(c => c.Provider == provider).SelectMany(c => new[] { c.System, c.User }).ToList();

    private static ReceivedCall FromMessages(string provider, IReadOnlyList<LlmMessage> messages) => new(
        provider,
        string.Join("\n", messages.Where(m => m.Role == "system").SelectMany(m => m.Content.OfType<TextContentPart>()).Select(t => t.Text)),
        string.Join("\n", messages.Where(m => m.Role == "user").SelectMany(m => m.Content.OfType<TextContentPart>()).Select(t => t.Text)),
        messages.SelectMany(m => m.Content).ToList());

    private static IReadOnlyList<LlmMessage> WithImage(string systemText, string userText) =>
    [
        new("system", [new TextContentPart(systemText)]),
        new("user", [new TextContentPart(userText), Image]),
    ];

    private static LlmAnswerRequest Answer(string model, string systemText, string userText) =>
        new(systemText, userText, model, FallbackModelId: null, Temperature: 0.3, MaxTokens: 500, ProfileVersionId: null, RequestSource.Manual);

    private static LlmChatRequest Chat(string model, string systemText, string userText) =>
        new([new LlmChatMessage(LlmChatRoles.System, systemText), new LlmChatMessage(LlmChatRoles.User, userText)],
            Tools: [], model, FallbackModelId: null, Temperature: 0.3, MaxTokens: 500, ProfileVersionId: null, RequestSource.Manual);

    private static LlmCompletionResult Success(string provider, string model) =>
        LlmCompletionResult.CreateSuccess(
            """{"value":"ok"}""",
            new LlmUsage(10, 5, 15),
            new LlmCost { InputCost = 0.0001m, OutputCost = 0.0002m, ModelId = model, Provider = provider });

    private static async IAsyncEnumerable<StreamChunk> SuccessStream(
        string provider, string model, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.Yield();
        yield return new StreamChunk("ok");
        yield return new StreamChunk(
            null,
            new LlmUsage(10, 5, 15),
            new LlmCost { InputCost = 0.0001m, OutputCost = 0.0002m, ModelId = model, Provider = provider },
            IsFinal: true);
    }

    private static async IAsyncEnumerable<StreamChunk> EmptyStream([EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.Yield();
        yield break;
    }

    private static async Task Drain(IAsyncEnumerable<StreamChunk> stream)
    {
        await foreach (var _ in stream)
        {
        }
    }

    /// <summary>Nome, parametri generici e tipi dei parametri: un overload non generico non prende la riga di quello generico.</summary>
    private static string Signature(MethodInfo method) =>
        method.Name
        + (method.IsGenericMethodDefinition ? $"<{string.Join(", ", method.GetGenericArguments().Select(a => a.Name))}>" : "")
        + $"({string.Join(", ", method.GetParameters().Select(p => TypeName(p.ParameterType)))})";

    private static string TypeName(Type type) =>
        type.IsGenericType
            ? $"{type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>"
            : type.Name;
}
