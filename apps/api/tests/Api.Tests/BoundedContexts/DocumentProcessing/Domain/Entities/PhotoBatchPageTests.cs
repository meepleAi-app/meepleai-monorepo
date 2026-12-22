using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.ValueObjects;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Domain.Entities;

/// <summary>
/// #5543: the upload writes a page before the OCR (<see cref="PhotoBatchPage.CreateStored"/>), and the processor
/// records the OCR result on it (<see cref="PhotoBatchPage.RecordOcrResult"/>).
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "DocumentProcessing")]
public class PhotoBatchPageTests
{
    private static readonly Guid BatchId = Guid.NewGuid();

    [Fact]
    public void CreateStored_KeepsTheFileIdAndName_AndHasNoOcrResultYet()
    {
        var page = PhotoBatchPage.CreateStored(BatchId, 2, "photo-batch-x-page-001.jpg", "file-id");

        page.PhotoBatchUploadId.Should().Be(BatchId);
        page.PageNumber.Should().Be(2);
        page.BlobKey.Should().Be("photo-batch-x-page-001.jpg");
        page.StorageFileId.Should().Be("file-id");
        page.IndexedAt.Should().BeNull();
        page.ExtractedText.Should().BeNull();
        page.ParagraphNumbers.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void CreateStored_WithoutAFileId_Throws(string? fileId)
    {
        var act = () => PhotoBatchPage.CreateStored(BatchId, 1, "photo-batch-x-page-000.jpg", fileId!);

        act.Should().Throw<ArgumentException>("a page without its file id cannot be read back");
    }

    [Fact]
    public void RecordOcrResult_FillsThePage()
    {
        var page = PhotoBatchPage.CreateStored(BatchId, 1, "photo-batch-x-page-000.jpg", "file-id");

        page.RecordOcrResult(0.8, PageOrientation.Landscape, isBlank: false, warnings: ["skew"], extractedText: "§ 12. Testo", paragraphNumbers: [12]);

        page.Confidence.Should().Be(0.8);
        page.ConfidenceLevel.Should().Be(ConfidenceLevel.Medium);
        page.Orientation.Should().Be(PageOrientation.Landscape);
        page.Warnings.Should().Equal("skew");
        page.ExtractedText.Should().Be("§ 12. Testo");
        page.ParagraphNumbers.Should().Equal(12);
        page.IndexedAt.Should().NotBeNull();
        page.StorageFileId.Should().Be("file-id", "the OCR does not touch the file the page was read from");
    }

    [Fact]
    public void RecordOcrResult_Twice_Throws()
    {
        var page = PhotoBatchPage.CreateStored(BatchId, 1, "photo-batch-x-page-000.jpg", "file-id");
        page.RecordOcrResult(0.9, PageOrientation.Portrait, isBlank: false, warnings: [], extractedText: "first");

        var act = () => page.RecordOcrResult(0.9, PageOrientation.Portrait, isBlank: false, warnings: [], extractedText: "second");

        act.Should().Throw<InvalidOperationException>();
        page.ExtractedText.Should().Be("first");
    }
}
