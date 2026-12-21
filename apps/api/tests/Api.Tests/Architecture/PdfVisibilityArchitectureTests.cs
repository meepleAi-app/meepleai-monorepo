using System.Reflection;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;
using Api.Infrastructure.Persistence;
using Api.Services;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// #5281 (ADR-101): every search that answers from documents says for whom it reads the PDFs, with no default — the
/// compiler names every caller, and none can forget the viewer and read the whole game. A new search method on these
/// interfaces without a <see cref="PdfViewer"/>, or with one that has a default, fails here.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("Issue", "5281")]
public sealed class PdfVisibilityArchitectureTests
{
    /// <summary>The interfaces of the answer retrieval: vector arm, lexical arm, their composition, and the prompt.</summary>
    public static TheoryData<Type> SearchInterfaces() =>
    [
        typeof(IVectorStoreAdapter),
        typeof(IEmbeddingRepository),
        typeof(IKeywordSearchService),
        typeof(ITextChunkSearchService),
        typeof(IHybridSearchService),
        typeof(IMultiGameHybridSearchService),
    ];

    [Theory]
    [MemberData(nameof(SearchInterfaces))]
    public void EverySearchMethod_TakesAPdfViewer_WithNoDefault(Type searchInterface)
    {
        var searches = searchInterface
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name.Contains("Search", StringComparison.Ordinal))
            .ToList();

        searches.Should().NotBeEmpty($"{searchInterface.Name} is listed as a search interface");
        foreach (var method in searches)
        {
            var viewer = method.GetParameters().SingleOrDefault(p => p.ParameterType == typeof(PdfViewer));
            viewer.Should().NotBeNull($"{searchInterface.Name}.{method.Name} reads PDFs, so it must say for whom (ADR-101)");
            viewer!.HasDefaultValue.Should().BeFalse(
                $"{searchInterface.Name}.{method.Name} must not default its viewer: a default reads for nobody, or for everyone");
        }
    }

    [Fact]
    public void ThePromptAssembly_TakesAPdfViewer_WithNoDefault()
    {
        var viewer = typeof(IRagPromptAssemblyService)
            .GetMethod(nameof(IRagPromptAssemblyService.AssemblePromptAsync))!
            .GetParameters()
            .SingleOrDefault(p => p.ParameterType == typeof(PdfViewer));

        viewer.Should().NotBeNull();
        viewer!.HasDefaultValue.Should().BeFalse();
    }

    [Fact]
    public void TheRetrievalRequest_CarriesAPdfViewer_WithNoDefault()
    {
        var viewer = typeof(AnswerRetrievalRequest).GetConstructors().Single()
            .GetParameters()
            .SingleOrDefault(p => p.ParameterType == typeof(PdfViewer));

        viewer.Should().NotBeNull();
        viewer!.HasDefaultValue.Should().BeFalse();
    }

    /// <summary>
    /// The files that search chunks in SQL without <see cref="PdfVisibility"/>, each with the reason it may. A new entry
    /// needs one that holds today, not a promise.
    /// </summary>
    private static readonly Dictionary<string, string> SqlSearchesWithoutThePredicate = new(StringComparer.Ordinal)
    {
        ["BoundedContexts/KnowledgeBase/Application/Queries/SearchKbChunks/SearchKbChunksHandler.cs"] =
            "searches inside one PDF, whose access the handler checks before the query",
    };

    /// <summary>
    /// A search written in SQL (a pgvector distance, a full-text match) goes around the interfaces above: it must apply
    /// the same predicate itself, in its WHERE (ADR-101). Fails on a file that searches chunks in SQL without
    /// <c>PdfVisibility.SqlPredicate</c>, and on an exemption that no longer searches.
    /// </summary>
    [Fact]
    public void EverySqlChunkSearch_AppliesThePdfVisibilityPredicate()
    {
        var apiSrc = LocateApiSrc();
        var searching = new List<string>();
        var offenders = new List<string>();

        foreach (var (relative, text) in SourceFiles(apiSrc))
        {
            if (!SearchesChunksInSql(text))
            {
                continue;
            }

            searching.Add(relative);
            if (!text.Contains("PdfVisibility.SqlPredicate(", StringComparison.Ordinal)
                && !SqlSearchesWithoutThePredicate.ContainsKey(relative))
            {
                offenders.Add(relative);
            }
        }

        offenders.Should().BeEmpty(
            "a SQL search over the chunks must apply PdfVisibility.SqlPredicate in its WHERE, before the LIMIT: "
            + string.Join(", ", offenders));
        SqlSearchesWithoutThePredicate.Keys.Except(searching).Should().BeEmpty(
            "an exemption for a file that no longer searches in SQL is noise: remove it");
    }

    /// <summary>A pgvector distance or a full-text match outside a comment.</summary>
    private static bool SearchesChunksInSql(string text) =>
        text.Split('\n')
            .Select(line => line.TrimStart())
            .Where(line => !line.StartsWith("//", StringComparison.Ordinal) && !line.StartsWith('*'))
            .Any(line => line.Contains("<=>", StringComparison.Ordinal)
                || line.Contains("search_vector @@", StringComparison.Ordinal)
                || line.Contains("to_tsquery(", StringComparison.Ordinal));

    private static IEnumerable<(string Relative, string Text)> SourceFiles(string apiSrc)
    {
        foreach (var path in Directory.EnumerateFiles(apiSrc, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(apiSrc, path).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.Ordinal)
                || relative.StartsWith("obj/", StringComparison.Ordinal)
                || relative.StartsWith("Infrastructure/Migrations/", StringComparison.Ordinal))
            {
                continue;
            }

            yield return (relative, File.ReadAllText(path));
        }
    }

    private static string LocateApiSrc()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);

        // In a git worktree `.git` is a file, not a directory: accept both.
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, ".git"))
               && !File.Exists(Path.Combine(dir.FullName, ".git")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the test binary must live inside the meepleai-monorepo repo");
        var apiSrc = Path.Combine(dir!.FullName, "apps", "api", "src", "Api");
        Directory.Exists(apiSrc).Should().BeTrue($"Api source must exist at {apiSrc}");
        return apiSrc;
    }

    [Fact]
    public void SearchAccess_OffersNoWayToSkipTheViewer()
    {
        // AlreadyChecked was a ready-made access with no viewer: every sender now says for whom (AlreadyCheckedFor).
        typeof(SearchAccess)
            .GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => p.PropertyType == typeof(SearchAccess))
            .Should().BeEmpty();
        typeof(SearchAccess).GetProperty(nameof(SearchAccess.Viewer))!.PropertyType.Should().Be(typeof(PdfViewer));
    }
}
