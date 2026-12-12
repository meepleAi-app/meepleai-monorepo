using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.BoundedContexts.DocumentProcessing.TestHelpers;
using Api.Tests.Constants;
using FluentAssertions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #5288: the three paths that refuse a question while a PDF is processed (<c>AnswerPipeline</c>,
/// <c>AskQuestionQueryHandler</c>, <c>StreamDebugQaQueryHandler</c>) read the readiness through
/// <see cref="GameDocuments.ReadinessOfAsync"/>, which asks the repository which PDFs already have a searchable index.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5288")]
public sealed class GameDocumentsReadinessTests
{
    private static readonly PdfViewer Asker = PdfViewer.User(Guid.NewGuid());
    private readonly Mock<IPdfDocumentRepository> _pdfs = new();

    private static PdfDocument PublicPending()
    {
        var pdf = new PdfDocumentBuilder().Build();
        pdf.MakePublic();
        return pdf;
    }

    [Fact]
    public async Task APdfTheRepositorySaysIsIndexed_DoesNotBlock()
    {
        var reindexed = PublicPending();
        _pdfs.Setup(r => r.FindIdsWithSearchableIndexAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid> { reindexed.Id });

        var readiness = await _pdfs.Object.ReadinessOfAsync([reindexed], Asker, CancellationToken.None);

        readiness.CanAnswer.Should().BeTrue();
        _pdfs.Verify(r => r.FindIdsWithSearchableIndexAsync(
            It.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { reindexed.Id })), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task APdfWithNoIndex_StillBlocks()
    {
        var pending = PublicPending();
        _pdfs.Setup(r => r.FindIdsWithSearchableIndexAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());

        var readiness = await _pdfs.Object.ReadinessOfAsync([pending], Asker, CancellationToken.None);

        readiness.ErrorCode.Should().Be(DocumentReadiness.ProcessingErrorCode);
    }

    [Fact]
    public async Task NoPdf_AsksTheRepositoryNothing()
    {
        var readiness = await _pdfs.Object.ReadinessOfAsync([], Asker, CancellationToken.None);

        readiness.CanAnswer.Should().BeTrue();
        _pdfs.VerifyNoOtherCalls();
    }
}
