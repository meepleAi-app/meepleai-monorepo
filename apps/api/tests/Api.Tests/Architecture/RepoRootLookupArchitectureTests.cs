using System.Text.RegularExpressions;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// #5311 — gate di architettura: <b>nei sorgenti dei test la radice del repository si trova solo con
/// <see cref="SourceScanner.FindRepoRoot"/></b>.
/// <para>
/// In un clone normale <c>.git</c> è una cartella, in un worktree creato con <c>git worktree add</c> è
/// un file (<c>gitdir: …</c>). Le risalite scritte a mano, copiate di file in file, cercavano spesso la
/// sola cartella. Da un worktree quei gate non trovavano la radice: 22 rossi con il filtro di Backend
/// Fast, e altri gate che passavano a vuoto. In CI il checkout è un clone normale e il difetto non si
/// vedeva, ma in locale chi lavora in un worktree perdeva proprio i gate che fanno da guardia prima
/// del merge.
/// </para>
/// <para>
/// Il gate cerca, nei letterali stringa del codice di test, un percorso che nomina <c>.git</c> come
/// componente: <c>".git"</c>, <c>"/.git"</c>, <c>".git/HEAD"</c>. I commenti non contano, e nemmeno
/// <c>.github</c> o <c>.gitignore</c>. Non vede un nome spezzato in più letterali, né un raw string
/// letterale su più righe: è il limite di <see cref="SourceScanner.SkipTrivia"/>.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Architecture")]
public sealed class RepoRootLookupArchitectureTests
{
    /// <summary>
    /// Il nome della cartella di git, composto in due pezzi: questo file è fra quelli che il gate legge,
    /// e un letterale intero lo farebbe denunciare da sé.
    /// </summary>
    private const string Git = "." + "git";

    /// <summary>
    /// File che possono nominare <c>.git</c> in un letterale, ognuno con il perché. Ogni voce deve
    /// trovare almeno un sito: un'esenzione che non trova niente è stantia, oppure il rilevatore è cieco.
    /// </summary>
    private static readonly Dictionary<string, string> Exempt = new(StringComparer.Ordinal)
    {
        ["Api.Tests/Architecture/SourceScanner.cs"] =
            "contiene IsRepoRoot, l'unico controllo della radice che i test devono usare",
        ["Api.Tests/Architecture/SourceScannerRepoRootTests.cs"] =
            "costruisce radici finte con .git cartella e .git file per provare IsRepoRoot e FindRepoRoot",
    };

    /// <summary>
    /// <c>.git</c> come componente di un percorso: preceduto dall'inizio del letterale o da un
    /// separatore, seguito dalla fine o da un separatore.
    /// </summary>
    private static readonly Regex GitPathComponent = new(
        @"(?:^|[/\\])\.git(?:$|[/\\])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    [Fact]
    public void TestSourcesFindTheRepoRootOnlyThroughSourceScanner()
    {
        var testsRoot = LocateTestsRoot();
        var scanned = new List<string>();
        var offenders = new List<string>();
        var exemptHits = Exempt.Keys.ToDictionary(k => k, _ => 0, StringComparer.Ordinal);

        foreach (var path in Directory.EnumerateFiles(testsRoot, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(testsRoot, path).Replace('\\', '/');
            if (IsBuildOutput(relative))
            {
                continue;
            }

            scanned.Add(relative);
            var lines = FindGitPathLiterals(File.ReadAllText(path));
            if (lines.Count == 0)
            {
                continue;
            }

            if (exemptHits.ContainsKey(relative))
            {
                exemptHits[relative] += lines.Count;
                continue;
            }

            offenders.AddRange(lines.Select(line => $"{relative}:{line}"));
        }

        // Senza la radice, o con la radice sbagliata, la scansione non legge niente e il gate passa a vuoto.
        scanned.Should().Contain(
            [.. Exempt.Keys, "Api.Tests/Architecture/RepoRootLookupArchitectureTests.cs"],
            "la scansione deve aver trovato la radice e letto i sorgenti dei test, compresi quelli esenti");
        exemptHits.Where(kv => kv.Value == 0).Select(kv => kv.Key).Should().BeEmpty(
            "ogni esenzione deve trovare almeno un letterale: se non lo trova è stantia, o il rilevatore non vede più niente");

        offenders.Should().BeEmpty(
            "in un worktree .git è un file, e una risalita a mano che cerca la cartella lascia il test senza " +
            "radice: fallisce, o passa senza aver letto niente (#5311). Trova la radice con " +
            $"`{nameof(SourceScanner)}.{nameof(SourceScanner.FindRepoRoot)}()`, oppure aggiungi il file a " +
            $"Exempt con il motivo.{Environment.NewLine}  " +
            string.Join($"{Environment.NewLine}  ", offenders));
    }

    public static TheoryData<string> Forbidden => new()
    {
        $"while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, \"{Git}\")))",
        $"var git = Path.Combine(dir.FullName, \"{Git}\"); if (Directory.Exists(git) || File.Exists(git)) {{ }}",
        $"if (File.Exists(root + \"/{Git}\")) {{ }}",
        $"var head = Path.Combine(root, \"{Git}/HEAD\");",
        $"var head = @\"..\\{Git}\\HEAD\";",
        $"var marker = $\"{{root}}/{Git}\";",
    };

    [Theory]
    [MemberData(nameof(Forbidden))]
    public void TheDetectorFlagsAHandWrittenLookup(string source)
    {
        FindGitPathLiterals(source).Should().Equal([1], $"`{source}` cerca {Git} a mano");
    }

    public static TheoryData<string> Allowed => new()
    {
        $"// while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, \"{Git}\")))",
        $"/* Directory.Exists(\"{Git}\") */",
        $"/// <summary>In un worktree <c>{Git}</c> è un file.</summary>",
        "var workflows = Path.Combine(root, \".github\", \"workflows\");",
        "var ignore = Path.Combine(root, \".gitignore\");",
        $"var message = \"PdfCorpus.Resolve risale a {Git}. \";",
        "var dir = SourceScanner.FindRepoRoot();",
    };

    [Theory]
    [MemberData(nameof(Allowed))]
    public void TheDetectorLetsCommentsAndOtherNamesThrough(string source)
    {
        FindGitPathLiterals(source).Should().BeEmpty($"`{source}` non cerca {Git}");
    }

    /// <summary>
    /// Le righe (da 1) dei letterali stringa che nominano <c>.git</c> come componente di un percorso.
    /// I commenti si saltano; ogni letterale conta una volta.
    /// </summary>
    private static List<int> FindGitPathLiterals(string text)
    {
        var lines = new List<int>();
        var i = 0;
        while (i < text.Length)
        {
            var end = SourceScanner.SkipTrivia(text, i);
            if (end == i)
            {
                i++;
                continue;
            }

            if (text[i] != '/' && GitPathComponent.IsMatch(LiteralContent(text, i, end)))
            {
                lines.Add(text.AsSpan(0, i).Count('\n') + 1);
            }

            i = end;
        }

        return lines;
    }

    /// <summary>Il contenuto del letterale fra <paramref name="start"/> e <paramref name="end"/>, senza @ e virgolette.</summary>
    private static string LiteralContent(string text, int start, int end)
    {
        var open = text[start] == '@' ? start + 2 : start + 1;
        var close = end - 1;
        return close > open ? text[open..close] : string.Empty;
    }

    private static bool IsBuildOutput(string relative) =>
        relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal);

    private static string LocateTestsRoot()
    {
        var dir = SourceScanner.FindRepoRoot();

        dir.Should().NotBeNull("il binario dei test deve stare dentro il repo meepleai-monorepo");
        var testsRoot = Path.Combine(dir!.FullName, "apps", "api", "tests");
        Directory.Exists(testsRoot).Should().BeTrue($"i sorgenti dei test devono esistere in {testsRoot}");
        return testsRoot;
    }
}
