using System.Reflection;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;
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
