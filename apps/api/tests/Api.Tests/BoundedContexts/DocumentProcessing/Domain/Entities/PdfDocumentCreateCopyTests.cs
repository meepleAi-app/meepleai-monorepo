using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.Tests.BoundedContexts.DocumentProcessing.TestHelpers;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Domain.Entities;

/// <summary>
/// #5279: the copy of a document attached to an approved share request has its own id and its own file, and no index:
/// no <c>vector_document</c>, no chunks, no embeddings. <see cref="PdfDocument.CreateCopy"/> copied the source's
/// processing state, so a copy of a <c>Ready</c> source was <c>Ready</c> with nothing to search, and a copy of a source
/// still in the pipeline stayed in that state with no job to move it. The copy starts where a new upload starts.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "5279")]
public sealed class PdfDocumentCreateCopyTests
{
    private static readonly Guid SharedGameId = Guid.NewGuid();
    private static readonly Guid ContributorId = Guid.NewGuid();

    [Fact]
    public void ACopyOfAReadySource_StartsPending_WithNothingFromTheSourcesRun()
    {
        var source = new PdfDocumentBuilder().ThatIsCompleted(pageCount: 12).Build();
        source.ProcessingState.Should().Be(PdfProcessingState.Ready);
        source.ProcessedAt.Should().NotBeNull();

        var copy = Copy(source);

        AssertStartsAsANewUpload(copy);
    }

    [Fact]
    public void ACopyOfASourceStillInThePipeline_StartsPending_WithNothingFromTheSourcesRun()
    {
        var source = new PdfDocumentBuilder().Build();
        source.TransitionTo(PdfProcessingState.Uploading);
        source.TransitionTo(PdfProcessingState.Extracting);
        source.TransitionTo(PdfProcessingState.Chunking);
        source.TransitionTo(PdfProcessingState.Embedding);
        source.EmbeddingStartedAt.Should().NotBeNull();

        var copy = Copy(source);

        AssertStartsAsANewUpload(copy);
    }

    [Fact]
    public void ACopy_IsActiveForRag_EvenWhenTheContributorSwitchedTheirSourceOff()
    {
        // The contributor's toggle is about their own document; the approved copy belongs to the shared game.
        var source = new PdfDocumentBuilder().ThatIsCompleted().Build();
        source.SetActiveForRag(false);

        Copy(source).IsActiveForRag.Should().BeTrue();
    }

    [Fact]
    public void ACopy_KeepsWhatDescribesTheFile_AndPointsBackToItsSource()
    {
        var source = new PdfDocumentBuilder().WithFileName("rules.pdf").WithFileSize(2048).ThatIsCompleted().Build();

        var copy = Copy(source);

        copy.FileName.Value.Should().Be("rules.pdf");
        copy.FileSize.Bytes.Should().Be(2048);
        copy.Language.Should().Be(source.Language);
        copy.DocumentCategory.Should().Be(source.DocumentCategory);
        copy.SourceDocumentId.Should().Be(source.Id);
        copy.SharedGameId.Should().Be(SharedGameId);
        copy.ContributorId.Should().Be(ContributorId);
        copy.UploadedByUserId.Should().Be(ContributorId);
        copy.IsPublic.Should().BeTrue();
    }

    private static PdfDocument Copy(PdfDocument source) =>
        PdfDocument.CreateCopy(source, Guid.NewGuid(), SharedGameId, ContributorId, "pdfs/copy/file_rules.pdf");

    private static void AssertStartsAsANewUpload(PdfDocument copy)
    {
        copy.ProcessingState.Should().Be(PdfProcessingState.Pending);
        copy.ProcessedAt.Should().BeNull();
        copy.PageCount.Should().BeNull();
        copy.ProcessingError.Should().BeNull();
        copy.UploadingStartedAt.Should().BeNull();
        copy.ExtractingStartedAt.Should().BeNull();
        copy.ChunkingStartedAt.Should().BeNull();
        copy.EmbeddingStartedAt.Should().BeNull();
        copy.IndexingStartedAt.Should().BeNull();
    }
}
