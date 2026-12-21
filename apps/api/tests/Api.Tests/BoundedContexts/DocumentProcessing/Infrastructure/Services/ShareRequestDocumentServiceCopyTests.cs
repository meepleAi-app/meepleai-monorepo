using Api.BoundedContexts.DocumentProcessing.Application.Services;
using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.DocumentProcessing.Infrastructure.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.Services.Pdf;
using Api.Tests.BoundedContexts.DocumentProcessing.TestHelpers;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Infrastructure.Services;

/// <summary>
/// #5082: the copy of the documents attached to a share request, through <see cref="IBlobStorageService"/>. Both
/// storages are exercised for real in <c>ShareRequestDocumentCopyIntegrationTestsBase</c>; these cover the keys it
/// reads and a write that fails.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "DocumentProcessing")]
public sealed class ShareRequestDocumentServiceCopyTests
{
    private readonly Mock<IBlobStorageService> _storage = new();
    private readonly Mock<IPdfDocumentRepository> _documents = new();
    private readonly Mock<IProcessingJobRepository> _jobs = new();
    private readonly List<PdfDocument> _added = [];
    private readonly List<ProcessingJob> _queued = [];
    private readonly ShareRequestDocumentService _service;
    private static readonly Guid ApprovedBy = Guid.NewGuid();

    public ShareRequestDocumentServiceCopyTests()
    {
        _documents
            .Setup(r => r.AddAsync(It.IsAny<PdfDocument>(), It.IsAny<CancellationToken>()))
            .Callback<PdfDocument, CancellationToken>((d, _) => _added.Add(d))
            .Returns(Task.CompletedTask);
        _jobs
            .Setup(r => r.AddAsync(It.IsAny<ProcessingJob>(), It.IsAny<CancellationToken>()))
            .Callback<ProcessingJob, CancellationToken>((j, _) => _queued.Add(j))
            .Returns(Task.CompletedTask);
        _service = new ShareRequestDocumentService(
            _documents.Object,
            Mock.Of<IShareRequestRepository>(),
            _storage.Object,
            _jobs.Object,
            TimeProvider.System,
            NullLogger<ShareRequestDocumentService>.Instance);
    }

    [Fact]
    public async Task Copy_ReadsTheSourceByTheKeysInItsPath_AndStoresItUnderTheCopysId()
    {
        var source = Document("pdfs/private-1/file-a_rules.pdf", "rules.pdf");
        _documents.Setup(r => r.GetByIdsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([source]);
        _storage.Setup(s => s.RetrieveAsync("file-a", BlobCategory.Pdf, "private-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream([1, 2, 3]));
        _storage.Setup(s => s.StoreAsync(
                It.IsAny<Stream>(), "rules.pdf", BlobCategory.Pdf, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream _, string _, BlobCategory _, string key, CancellationToken _) =>
                new BlobStorageResult(true, "file-b", $"pdfs/{key}/file-b_rules.pdf", 3));

        var copied = await _service.CopyDocumentsToSharedGame(
            [source.Id], Guid.NewGuid(), Guid.NewGuid(), ApprovedBy, TestContext.Current.CancellationToken);

        copied.Should().ContainSingle();
        var copy = _added.Should().ContainSingle().Which;
        copy.FilePath.Should().Be($"pdfs/{PdfStorageKey.ForPdf(copy.Id)}/file-b_rules.pdf");
    }

    // #5279: the copy has no index. It starts Pending, and a processing job for it joins the caller's unit of work, in
    // the name of who approves. Before, nobody queued it: a copy of a Ready source stayed Ready with nothing to search.
    [Fact]
    public async Task Copy_QueuesAJobForTheCopy_InTheNameOfWhoApproves_WithoutSavingItself()
    {
        var source = new PdfDocumentBuilder()
            .WithFilePath("pdfs/private-1/file-a_rules.pdf").WithFileName("rules.pdf").ThatIsCompleted().Build();
        _documents.Setup(r => r.GetByIdsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([source]);
        _storage.Setup(s => s.RetrieveAsync("file-a", BlobCategory.Pdf, "private-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream([1, 2, 3]));
        _storage.Setup(s => s.StoreAsync(
                It.IsAny<Stream>(), "rules.pdf", BlobCategory.Pdf, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream _, string _, BlobCategory _, string key, CancellationToken _) =>
                new BlobStorageResult(true, "file-b", $"pdfs/{key}/file-b_rules.pdf", 3));

        var copied = await _service.CopyDocumentsToSharedGame(
            [source.Id], Guid.NewGuid(), Guid.NewGuid(), ApprovedBy, TestContext.Current.CancellationToken);

        var copy = _added.Should().ContainSingle().Which;
        copy.Id.Should().Be(copied.Single());
        copy.ProcessingState.Should().Be(PdfProcessingState.Pending);
        var job = _queued.Should().ContainSingle().Which;
        job.PdfDocumentId.Should().Be(copy.Id);
        job.UserId.Should().Be(ApprovedBy);
        job.Status.Should().Be(JobStatus.Queued);
        // The caller saves: the copy and its job are saved with the approval, or not at all.
        _jobs.Verify(r => r.CountByStatusAsync(It.IsAny<JobStatus>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Copy_AWriteThatFails_SkipsThatDocument_AndCopiesTheNext()
    {
        var failing = Document("pdfs/private-1/file-a_a.pdf", "a.pdf");
        var working = Document("pdfs/private-1/file-c_c.pdf", "c.pdf");
        _documents.Setup(r => r.GetByIdsAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([failing, working]);
        _storage.Setup(s => s.RetrieveAsync(It.IsAny<string>(), BlobCategory.Pdf, "private-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream([1]));
        _storage.Setup(s => s.StoreAsync(It.IsAny<Stream>(), "a.pdf", BlobCategory.Pdf, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BlobStorageResult(false, null, null, 0, "bucket unavailable"));
        _storage.Setup(s => s.StoreAsync(It.IsAny<Stream>(), "c.pdf", BlobCategory.Pdf, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BlobStorageResult(true, "file-d", "pdfs/shared-game-x/file-d_c.pdf", 1));

        var copied = await _service.CopyDocumentsToSharedGame(
            [failing.Id, working.Id], Guid.NewGuid(), Guid.NewGuid(), ApprovedBy, TestContext.Current.CancellationToken);

        copied.Should().ContainSingle();
        _added.Should().ContainSingle().Which.FileName.Value.Should().Be("c.pdf");
        // #5279: no job for the document that was not copied.
        _queued.Should().ContainSingle().Which.PdfDocumentId.Should().Be(copied.Single());
    }

    // #5279: a job needs someone to be queued for; an empty approver is a caller's bug, refused before any file is copied.
    [Fact]
    public async Task Copy_WithoutWhoApproves_IsRefused_BeforeAnyFileIsCopied()
    {
        var act = () => _service.CopyDocumentsToSharedGame(
            [Guid.NewGuid()], Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ArgumentException>().WithParameterName("queuedBy");
        _storage.VerifyNoOtherCalls();
        _added.Should().BeEmpty();
    }

    private static PdfDocument Document(string filePath, string fileName) =>
        new PdfDocumentBuilder().WithFilePath(filePath).WithFileName(fileName).Build();
}
