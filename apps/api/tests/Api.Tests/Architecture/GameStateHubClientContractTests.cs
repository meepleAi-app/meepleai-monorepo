using System.Text.RegularExpressions;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// #4755 (voce 5): i nomi dei messaggi che il backend manda ai client di <c>GameStateHub</c> e quelli che la pagina della
/// partita live ascolta (<c>apps/web/src/lib/domain-hooks/useSignalrSession.ts</c>) erano tenuti allineati a mano, e si
/// erano separati nelle due direzioni. Il server mandava <c>ScoreConfirmed</c> a ogni lettura confermata e nessuno lo
/// ascoltava (nella console: «No client method with the name 'scoreconfirmed' found»). Il client ascoltava
/// <c>ProposeScore</c>, <c>SessionResumed</c> e <c>SessionCompleted</c>, che il server non manda mai.
/// <para>
/// Questo test legge i due lati e li confronta come fa SignalR, senza distinguere maiuscole e minuscole. Dal lato del
/// server legge i <c>SendAsync("…")</c> dei file che nominano <c>IHubContext&lt;GameStateHub&gt;</c>, e dell'hub stesso.
/// Il filtro <c>backend</c> di <c>dev-fast.yml</c> elenca il file del client: senza quella riga una PR solo frontend che
/// lo cambia non farebbe girare il test.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Architecture")]
[Trait("Issue", "4755")]
public sealed partial class GameStateHubClientContractTests
{
    private const string ClientFile = "apps/web/src/lib/domain-hooks/useSignalrSession.ts";
    private const string ServerRoot = "apps/api/src/Api";

    /// <summary>
    /// Messaggi che il server manda e la pagina live non ascolta, con la ragione. Una voce che non è più vera (il nome
    /// non viene più mandato, oppure ora ha un ascoltatore) la segnala <see cref="EveryUnheardMessage_IsStillSentAndStillUnheard"/>.
    /// </summary>
    private static readonly Dictionary<string, string> Unheard = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ScoreProposed"] =
            "va al gruppo session:{id}:host, in cui nessuno entra, e nessuna pagina monta la scheda che lo conferma: " +
            "il flusso delle proposte degli ospiti è #5655",
        ["AgentAccessChanged"] =
            "lo manda l'interruttore dell'accesso all'agente (PUT …/participants/{id}/agent-access), che nessuna pagina " +
            "monta (ParticipantList non è importata da nessuno); è per l'ospite, che non si collega all'hub (#5655)",
        ["StateChanged"] =
            "lo manda l'hub stesso, in risposta a BroadcastStateChange: lo ascolta useGameStateSignalR, e né quel hook " +
            "né BroadcastStateChange sono usati da una pagina",
    };

    [Fact]
    public void EveryMessageTheServerSends_IsHeardByTheLivePage()
    {
        var heard = Heard();

        var nobodyHearsIt = SentByTheServer()
            .Where(name => !heard.Contains(name) && !Unheard.ContainsKey(name))
            .Order(StringComparer.Ordinal)
            .ToList();

        // Joined: BeEmpty on a list names only its first item, and a contract has to show every name off it.
        string.Join(", ", nobodyHearsIt).Should().BeEmpty(
            $"ogni messaggio che il server manda deve avere un `conn.on(...)` in {ClientFile}, anche solo per dire che " +
            "la pagina non ha niente da fare: senza, il client scrive un avviso nella console a ogni invio. Se il " +
            "destinatario non è la pagina live, mettilo in Unheard con la ragione");
    }

    [Fact]
    public void EveryMessageTheLivePageHears_IsSentByTheServer()
    {
        var sent = SentByTheServer();

        var neverSent = Heard()
            .Where(name => !sent.Contains(name))
            .Order(StringComparer.Ordinal)
            .ToList();

        string.Join(", ", neverSent).Should().BeEmpty(
            $"un ascoltatore in {ClientFile} per un nome che il server non manda non scatta mai: o il nome è sbagliato, " +
            "o il codice che dovrebbe reagire non gira");
    }

    [Fact]
    public void EveryUnheardMessage_IsStillSentAndStillUnheard()
    {
        var sent = SentByTheServer();
        var heard = Heard();

        var stale = Unheard.Keys
            .Where(name => !sent.Contains(name) || heard.Contains(name))
            .Order(StringComparer.Ordinal)
            .ToList();

        string.Join(", ", stale).Should().BeEmpty("una voce di Unheard che non descrive più il codice va tolta, o nasconde un messaggio nuovo con lo stesso nome");
    }

    private static HashSet<string> SentByTheServer()
    {
        var root = Path.Combine(RepoRoot(), ServerRoot.Replace('/', Path.DirectorySeparatorChar));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unreadable = new List<string>();

        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            if (!text.Contains("IHubContext<GameStateHub>", StringComparison.Ordinal) && !relative.EndsWith("Hubs/GameStateHub.cs", StringComparison.Ordinal))
            {
                continue;
            }

            var literal = SendAsyncWithLiteralName().Matches(text);
            foreach (Match match in literal)
            {
                names.Add(match.Groups["name"].Value);
            }

            if (SendAsyncCall().Count(text) != literal.Count)
            {
                unreadable.Add(relative);
            }
        }

        unreadable.Should().BeEmpty("un SendAsync il cui nome non è una stringa scritta lì non si può leggere da qui: scrivi il nome, o insegna a questo test a seguirlo");
        names.Should().NotBeEmpty($"il test non ha trovato nessun SendAsync sotto {ServerRoot}: ha confrontato il nulla");
        return names;
    }

    private static HashSet<string> Heard()
    {
        var path = Path.Combine(RepoRoot(), ClientFile.Replace('/', Path.DirectorySeparatorChar));
        File.Exists(path).Should().BeTrue($"il client della pagina live deve esistere in {ClientFile}");

        var names = ClientListener().Matches(File.ReadAllText(path))
            .Select(m => m.Groups["name"].Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        names.Should().NotBeEmpty($"il test non ha trovato nessun `.on('…')` in {ClientFile}: se la forma è cambiata, aggiorna questo test invece di toglierlo");
        return names;
    }

    private static string RepoRoot()
    {
        var root = SourceScanner.FindRepoRoot();
        root.Should().NotBeNull("i binari dei test devono stare dentro il repository");
        return root!.FullName;
    }

    [GeneratedRegex(@"\.SendAsync\(\s*""(?<name>[A-Za-z][A-Za-z0-9]*)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SendAsyncWithLiteralName();

    [GeneratedRegex(@"\.SendAsync\(", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SendAsyncCall();

    [GeneratedRegex(@"\.on\(\s*['""](?<name>[A-Za-z][A-Za-z0-9]*)['""]", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ClientListener();
}
