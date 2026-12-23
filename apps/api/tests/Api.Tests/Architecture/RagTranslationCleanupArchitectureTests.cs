using System.Text.Json;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.Services;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// #5472 (2/2): la traduzione delle risposte («Phase 2» di #708) non è mai partita. <c>ResponseLanguage</c> non lo
/// impostava nessuna costruzione di <see cref="AskQuestionQuery"/>, quindi il modulo <c>Api.Infrastructure.Translation</c>,
/// che avrebbe mandato a OpenRouter il testo di una risposta, non è mai partito. Tolti tutti e due, con la chiave
/// <c>RagTranslation:TargetLanguage</c>, che nessuno leggeva: la lingua d'arrivo dei chunk è fissa nel codice.
/// <para>
/// La sezione <c>RagTranslation</c> resta: la legge la traduzione dei chunk dei PDF (<c>ChunkTranslationService</c>).
/// Una chiave che nessuno legge è un interruttore finto, come lo era <c>Enabled</c> fino a #5472 (1/2).
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Architecture")]
[Trait("Issue", "5472")]
public sealed class RagTranslationCleanupArchitectureTests
{
    private const string Section = "RagTranslation";

    /// <summary>La chiave descrittiva della sezione, come nelle altre sezioni di <c>appsettings.json</c>.</summary>
    private const string CommentKey = "Comment";

    [Fact]
    public void RagTranslationSection_HasOnlyKeysThatAreRead()
    {
        var apiSrc = LocateApiSrc();
        var keys = SectionKeys(Path.Combine(apiSrc, "appsettings.json"));
        keys.Should().NotBeEmpty($"la sezione {Section} la legge la traduzione dei chunk: se manca, questo test non prova nulla");

        var sources = Directory.EnumerateFiles(apiSrc, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(apiSrc, path))
            .Select(File.ReadAllText)
            .ToList();

        var unread = keys
            .Where(key => !sources.Any(text => SourceScanner.FindOccurrencesOutsideComments(text, $"\"{Section}:{key}\"").Count > 0))
            .ToList();

        unread.Should().BeEmpty($"ogni chiave di {Section} (tranne {CommentKey}) deve avere un lettore nel codice: una chiave senza lettore promette un interruttore che non c'è");
    }

    [Fact]
    public void TheAnswerTranslationModule_DoesNotExist()
    {
        var translationTypes = typeof(ILlmService).Assembly.GetTypes()
            .Select(t => t.FullName ?? t.Name)
            .Where(name => name.StartsWith("Api.Infrastructure.Translation.", StringComparison.Ordinal))
            .ToList();

        translationTypes.Should().BeEmpty("la traduzione delle risposte è ritirata (#5472): nessun testo di una risposta va a un traduttore");
    }

    [Fact]
    public void AskQuestionQuery_HasNoResponseLanguage()
    {
        typeof(AskQuestionQuery).GetProperty("ResponseLanguage").Should().BeNull(
            "nessuna costruzione lo impostava, e senza il traduttore la promessa sarebbe falsa (#5472)");
    }

    private static List<string> SectionKeys(string appsettingsPath)
    {
        using var json = JsonDocument.Parse(
            File.ReadAllText(appsettingsPath),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

        return json.RootElement.TryGetProperty(Section, out var section)
            ? section.EnumerateObject().Select(p => p.Name).Where(name => !string.Equals(name, CommentKey, StringComparison.Ordinal)).ToList()
            : [];
    }

    private static bool IsBuildOutput(string apiSrc, string path)
    {
        var relative = Path.GetRelativePath(apiSrc, path).Replace('\\', '/');
        return relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal);
    }

    private static string LocateApiSrc()
    {
        var dir = SourceScanner.FindRepoRoot();

        dir.Should().NotBeNull("il binario dei test deve stare dentro il repository");
        var apiSrc = Path.Combine(dir!.FullName, "apps", "api", "src", "Api");
        Directory.Exists(apiSrc).Should().BeTrue($"i sorgenti dell'API devono esistere in {apiSrc}");
        return apiSrc;
    }
}
