using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// ADR-095 D4, fetta 2 (#4165) — gate di architettura: <b>ogni generazione LLM passa dal gateway</b>
/// (<c>Services/LlmClients/</c>, dietro <c>ILlmService</c>).
/// <para>
/// Una chiamata diretta a un provider è fuori dal registro costi, dai circuit breaker, dalla
/// credenziale gestita dall'admin e, dalla fetta 3, dal tetto di spesa. Prima di questo gate
/// <c>ChunkTranslationService</c> chiamava OpenRouter con un suo <c>HttpClient</c>, e una seconda
/// copia dello stesso schema (<c>VisionOcrAdapter</c>) è rimasta nel repository sette mesi senza
/// essere mai registrata.
/// </para>
/// <para>
/// Due regole complementari. L'endpoint di generazione si riconosce dal percorso anche quando la base
/// URL arriva da un client nominato. Un host scritto per esteso si riconosce anche quando il percorso
/// è costruito altrove. Gli host fuori dal gateway sono ammessi solo in file dichiarati, ciascuno con
/// la ragione per cui non genera testo.
/// </para>
/// <para>
/// #4179 aggiunge una terza regola: chi ottiene un client LLM (dal costruttore, dal service
/// provider o dalla factory) può chiamare un provider senza nominare né host né endpoint, perché la
/// richiesta HTTP la fa il client.
/// </para>
/// <para>
/// #5469 aggiunge una quarta regola: chi crea il client HTTP nominato di un provider
/// (<c>CreateClient("OpenRouter")</c>) ha la base URL del provider, e la chiave ce la mette lui. Così può mandargli testo
/// a un endpoint che le regole sopra non conoscono: <c>OpenRouterEmbeddingProvider</c> mandava i chunk dei PDF e le
/// domande degli utenti a <c>embeddings</c>, senza rimozione dei dati personali, e nessuna regola lo vedeva.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Architecture")]
[Trait("Issue", "4165")]
[Trait("Issue", "4179")]
[Trait("Issue", "5469")]
public sealed class LlmProviderEgressArchitectureTests
{
    private const string GatewayDirectory = "Services/LlmClients/";

    private static readonly string[] GenerationEndpoints = ["chat/completions"];

    private static readonly string[] ProviderHosts =
    [
        "openrouter.ai",
        "api.openai.com",
        "api.anthropic.com",
        "api.deepseek.com",
        "generativelanguage.googleapis.com",
        "api.mistral.ai",
        "api.groq.com",
        "api.together.xyz",
    ];

    /// <summary>
    /// File fuori dal gateway che possono nominare l'host di un provider, con il motivo. Nessuno di
    /// questi genera testo: se uno comincia a farlo, il suo posto è il gateway, non questa lista.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> DeclaredHostReferences =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Extensions/InfrastructureServiceExtensions.cs"] =
                "base URL del client nominato «OpenRouter» e delle sonde /v1/models (#936); chi crea il client è "
                + "elencato in DeclaredNamedClientReferences",
            ["BoundedContexts/Administration/Infrastructure/External/OpenRouterService.cs"] =
                "auth/key: limite e consumo della chiave, nessuna generazione",
            ["Services/Providers/Quota/OpenRouterQuotaProvider.cs"] =
                "auth/key: quota residua, nessuna generazione",
            ["Services/Providers/Quota/DeepSeekQuotaProvider.cs"] =
                "user/balance: saldo, nessuna generazione",
            ["BoundedContexts/SystemConfiguration/Application/Commands/SeedAiModelsCommandHandler.cs"] =
                "OpenRouterPriceSource: l'URL della fonte dei prezzi salvata come provenienza nel catalogo (#4164); nessuna richiesta HTTP",
        };

    /// <summary>I tipi che danno accesso diretto a un client LLM.</summary>
    private static readonly string[] ClientTypes = ["ILlmClient", "LlmProviderFactory"];

    /// <summary>
    /// File fuori dal gateway che possono nominare un client LLM, con il motivo.
    /// </summary>
    /// <remarks>
    /// #4179: <c>MultiModelValidationService</c> riceveva i client e chiamava OpenRouter a ogni
    /// AskQuestion, fuori dal registro costi, e le due regole sugli host e sugli endpoint non lo
    /// vedevano. Si cerca il nome nel sorgente e non i parametri dei costruttori, perché un client si
    /// ottiene anche dal service provider (<c>ProviderHealthCheckService</c>) o da un endpoint.
    /// </remarks>
    private static readonly IReadOnlyDictionary<string, string> DeclaredClientReferences =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BoundedContexts/KnowledgeBase/Application/Services/HybridLlmService.cs"] =
                "il gateway",
            ["BoundedContexts/KnowledgeBase/Application/Services/LlmProviderSelector.cs"] =
                "sceglie il client che il gateway chiama; non genera",
            ["BoundedContexts/KnowledgeBase/Domain/Services/ILlmProviderSelector.cs"] =
                "ProviderSelectionResult porta il client scelto dal selettore al gateway",
            ["BoundedContexts/KnowledgeBase/Application/Services/ProviderHealthCheckService.cs"] =
                "solo CheckHealthAsync: sonde su /models, sul saldo e su api/tags, nessuna generazione",
            ["BoundedContexts/KnowledgeBase/Infrastructure/DependencyInjection/KnowledgeBaseServiceExtensions.cs"] =
                "registrazione DI dei client e della factory",
            ["Routing/LlmEndpoints.cs"] =
                "GET /llm/providers elenca i nomi dei provider, nessuna generazione",
        };

    /// <summary>
    /// La creazione dei client HTTP nominati dei provider. «OpenRouter» è registrato in
    /// <c>InfrastructureServiceExtensions</c> con la base URL; «DeepSeek» prende le opzioni di default, e la base URL la
    /// mette <c>DeepSeekLlmClient</c>; «HuggingFace» non è più registrato dal #5469, e resta qui perché un file che lo
    /// rimettesse lo creerebbe con questo nome.
    /// </summary>
    /// <remarks>
    /// Il gate cerca il nome scritto per esteso, con il testo esatto. Gli sfuggono, ed è un limite dichiarato come
    /// quello delle altre regole sugli host scritti per esteso: un nome passato con una costante
    /// (<c>CreateClient(ClientName)</c>), un argomento con nome (<c>CreateClient(name: "OpenRouter")</c>), e un client
    /// tipizzato registrato col nome del provider (<c>AddHttpClient&lt;IFoo, Foo&gt;("OpenRouter")</c>), che riceve la base
    /// URL senza chiamare <c>CreateClient</c>. Quest'ultimo lo obbliga a una decisione solo
    /// <c>EgressHttpClientPinArchitectureTests</c>, come scelta SSRF.
    /// </remarks>
    private static readonly string[] NamedProviderClients =
    [
        "CreateClient(\"OpenRouter\")",
        "CreateClient(\"DeepSeek\")",
        "CreateClient(\"HuggingFace\")",
    ];

    /// <summary>
    /// File fuori dal gateway che creano il client HTTP nominato di un provider, con il motivo. Nessuno manda testo:
    /// leggono i modelli, il consumo della chiave o la raggiungibilità.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> DeclaredNamedClientReferences =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BoundedContexts/KnowledgeBase/Application/Services/OpenRouterUsageService.cs"] =
                "auth/key: consumo e limite della chiave, nessun testo",
            ["BoundedContexts/KnowledgeBase/Infrastructure/Scheduling/ModelAvailabilityCheckJob.cs"] =
                "GET models: i modelli disponibili, nessun testo",
            ["Infrastructure/Health/Checks/OpenRouterHealthCheck.cs"] =
                "GET api/v1/models: la sonda di salute, nessun testo",
        };

    [Fact]
    public void NamedProviderClients_AreCreatedOnlyByTheGatewayOrByDeclaredFiles()
    {
        var undeclared = FilesOutsideGatewayContaining(NamedProviderClients)
            .Where(path => !DeclaredNamedClientReferences.ContainsKey(path))
            .ToList();

        undeclared.Should().BeEmpty(
            "chi crea il client HTTP nominato di un provider può mandargli testo fuori dal gateway, dalla rimozione dei "
            + "dati personali e dal registro costi (#5469): usa ILlmService, oppure dichiara il file in "
            + "DeclaredNamedClientReferences con il motivo per cui non manda testo. Non dichiarati: "
            + string.Join(", ", undeclared));
    }

    /// <summary>Tiene la lista onesta, come <see cref="DeclaredHostReferences_AreStillNeeded"/>.</summary>
    [Fact]
    public void DeclaredNamedClientReferences_AreStillNeeded()
    {
        var withNamedClients = FilesOutsideGatewayContaining(NamedProviderClients).ToHashSet(StringComparer.Ordinal);

        var stale = DeclaredNamedClientReferences.Keys.Where(path => !withNamedClients.Contains(path)).ToList();

        stale.Should().BeEmpty("questi file non creano più il client nominato di un provider: rimuovili");
    }

    [Fact]
    public void LlmClients_AreReachedOnlyByTheGatewayOrByDeclaredFiles()
    {
        var undeclared = FilesOutsideGatewayContaining(ClientTypes)
            .Where(path => !DeclaredClientReferences.ContainsKey(path))
            .ToList();

        undeclared.Should().BeEmpty(
            "chi ottiene un ILlmClient (o LlmProviderFactory) può chiamare un provider fuori dal "
            + "registro costi e dal tetto di spesa: usa ILlmService, oppure dichiara il file in "
            + "DeclaredClientReferences con il motivo. Non dichiarati: " + string.Join(", ", undeclared));
    }

    /// <summary>Tiene la lista onesta, come <see cref="DeclaredHostReferences_AreStillNeeded"/>.</summary>
    [Fact]
    public void DeclaredClientReferences_AreStillNeeded()
    {
        var withClients = FilesOutsideGatewayContaining(ClientTypes).ToHashSet(StringComparer.Ordinal);

        var stale = DeclaredClientReferences.Keys.Where(path => !withClients.Contains(path)).ToList();

        stale.Should().BeEmpty("questi file non nominano più un client LLM: rimuovili");
    }

    [Fact]
    public void GenerationEndpoints_AreCalledOnlyFromTheGateway()
    {
        var offenders = FilesOutsideGatewayContaining(GenerationEndpoints);

        offenders.Should().BeEmpty(
            "una generazione fuori dal gateway non passa dal registro costi né dal tetto di spesa "
            + "(ADR-095 D4): usa ILlmService. Trovati: " + string.Join(", ", offenders));
    }

    [Fact]
    public void ProviderHosts_AreNamedOnlyByTheGatewayOrByDeclaredFiles()
    {
        var undeclared = FilesOutsideGatewayContaining(ProviderHosts)
            .Where(path => !DeclaredHostReferences.ContainsKey(path))
            .ToList();

        undeclared.Should().BeEmpty(
            "un host di provider fuori dal gateway è o una generazione diretta (va spostata dietro "
            + "ILlmService) o un'API di gestione senza costo di generazione (va dichiarata in "
            + "DeclaredHostReferences con il motivo). Non dichiarati: " + string.Join(", ", undeclared));
    }

    /// <summary>Tiene la lista onesta: una voce che non serve più va tolta, non lasciata a coprire altro.</summary>
    [Fact]
    public void DeclaredHostReferences_AreStillNeeded()
    {
        var withHosts = FilesOutsideGatewayContaining(ProviderHosts).ToHashSet(StringComparer.Ordinal);

        var stale = DeclaredHostReferences.Keys.Where(path => !withHosts.Contains(path)).ToList();

        stale.Should().BeEmpty("queste voci non nominano più un host di provider: rimuovile");
    }

    private static List<string> FilesOutsideGatewayContaining(IReadOnlyCollection<string> needles)
    {
        var apiSrc = LocateApiSrc();
        var result = new List<string>();
        foreach (var path in Directory.EnumerateFiles(apiSrc, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(apiSrc, path).Replace('\\', '/');
            if (relative.StartsWith(GatewayDirectory, StringComparison.Ordinal)
                || relative.StartsWith("obj/", StringComparison.Ordinal)
                || relative.StartsWith("bin/", StringComparison.Ordinal))
            {
                continue;
            }

            var text = File.ReadAllText(path);
            if (needles.Any(needle => SourceScanner.FindOccurrencesOutsideComments(text, needle).Count > 0))
            {
                result.Add(relative);
            }
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    /// <summary>
    /// Risale dalla cartella dei binari fino a trovare i sorgenti dell'API. Non cerca <c>.git</c>: in un
    /// worktree <c>.git</c> è un file, e i gate che ne cercano la cartella falliscono tutti.
    /// </summary>
    private static string LocateApiSrc()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "apps", "api", "src", "Api")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the test binary must live inside the meepleai-monorepo repo");
        return Path.Combine(dir!.FullName, "apps", "api", "src", "Api");
    }
}
