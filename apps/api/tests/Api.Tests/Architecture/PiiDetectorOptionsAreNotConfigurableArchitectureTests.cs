using System.Text.RegularExpressions;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// #5471: la rimozione dei dati personali verso i provider esterni non si configura e non fallisce aperta.
/// <para>
/// <c>HybridLlmServicePiiRedactionTests.TheGdprSection_DoesNotSwitchOffTheRedaction</c> vede solo ciò che registra
/// <c>AddKnowledgeBaseServices</c>. Un <c>Configure&lt;PiiDetectorOptions&gt;</c> aggiunto altrove, per esempio nel
/// blocco di legami di <c>Program.cs</c>, renderebbe la tutela spegnibile da una variabile d'ambiente e quel test
/// resterebbe verde. Qui si legge il sorgente: le opzioni compaiono solo nel detector, nella loro classe e nella
/// registrazione.
/// </para>
/// <para>
/// Il secondo test chiude l'altra metà della decisione: un timeout della regex esce dal detector e ferma la
/// chiamata. Un <c>catch</c> in <c>PiiDetector.cs</c> che lo inghiottisse lascerebbe uscire il testo com'è, e
/// i test del gateway non lo vedrebbero, perché usano un doppio che lancia.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Architecture")]
[Trait("Issue", "5471")]
public sealed partial class PiiDetectorOptionsAreNotConfigurableArchitectureTests
{
    private static readonly string[] AllowedFiles =
    [
        "BoundedContexts/KnowledgeBase/Infrastructure/Services/PiiDetector.cs",
        "BoundedContexts/KnowledgeBase/Infrastructure/Services/PiiDetectorOptions.cs",
        "BoundedContexts/KnowledgeBase/Infrastructure/DependencyInjection/KnowledgeBaseServiceExtensions.cs",
    ];

    [Fact]
    public void PiiDetectorOptions_AreReferencedOnlyByTheDetectorAndItsRegistration()
    {
        var root = LocateApiSourceRoot();

        var referencing = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(path => File.ReadAllText(path).Contains("PiiDetectorOptions", StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'))
            .Order(StringComparer.Ordinal)
            .ToList();

        referencing.Should().BeEquivalentTo(
            AllowedFiles,
            "PiiDetectorOptions must not be bound or configured anywhere: a binding would let a setting switch the redaction off");
    }

    [Fact]
    public void ThePiiDetector_HasNoCatch()
    {
        var path = Path.Combine(LocateApiSourceRoot(), AllowedFiles[0]);

        var catches = CatchClause().Matches(File.ReadAllText(path));

        catches.Should().BeEmpty(
            "a RegexMatchTimeoutException has to leave the detector and stop the call: a catch that swallows it sends the text out unredacted");
    }

    [GeneratedRegex(@"\bcatch\s*[({]", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CatchClause();

    private static string LocateApiSourceRoot()
    {
        var root = Path.Combine(LocateRepoRoot(), "apps", "api", "src", "Api");
        Directory.Exists(root).Should().BeTrue($"API sources must exist at {root}");
        return root;
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);

        // In a git worktree `.git` is a file, not a directory: accepting both stops the climb at the right root.
        while (dir is not null)
        {
            var git = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git))
            {
                break;
            }

            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the test binary must live inside the meepleai-monorepo repo");
        return dir!.FullName;
    }
}
