using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.Services.Pdf;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Application.Handlers;

/// <summary>
/// Unit tests for <see cref="UploadPhotoBatchCommandHandler"/>.
/// Libro Game AI Assistant MVP Phase 1 — Task 1.5.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "DocumentProcessing")]
public class UploadPhotoBatchCommandHandlerTests
{
    private readonly IPhotoBatchUploadRepository _repo = Substitute.For<IPhotoBatchUploadRepository>();
    private readonly IBlobStorageService _blob = Substitute.For<IBlobStorageService>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly IMediator _mediator = Substitute.For<IMediator>();
    private readonly UploadPhotoBatchCommandHandler _sut;

    public UploadPhotoBatchCommandHandlerTests()
    {
        // Stub StoreAsync to return a success result (signature: string gameId, not Guid)
        _blob
            .StoreAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<BlobCategory>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new BlobStorageResult(
                Success: true,
                FileId: Guid.NewGuid().ToString(),
                FilePath: "/test/path",
                FileSizeBytes: 2L));

        // Stub mediator Send to return Unit for EnqueuePhotoBatchProcessingCommand
        _mediator
            .Send(Arg.Any<EnqueuePhotoBatchProcessingCommand>(), Arg.Any<CancellationToken>())
            .Returns(MediatR.Unit.Value);

        _sut = new UploadPhotoBatchCommandHandler(
            _repo,
            _blob,
            _uow,
            _mediator,
            NullLogger<UploadPhotoBatchCommandHandler>.Instance);
    }

    [Fact]
    public async Task Handle_ValidBatch_StoresPhotosAndQueuesProcessJob()
    {
        // Arrange
        var photoBytes = new byte[] { 0x01, 0x02 };
        var base64 = Convert.ToBase64String(photoBytes);
        var cmd = new UploadPhotoBatchCommand(
            UserId: Guid.NewGuid(),
            GameId: Guid.NewGuid(),
            SourceLanguage: "en",
            Photos: [new PhotoUploadDto("p1.jpg", base64)]);

        // Act
        var result = await _sut.Handle(cmd, CancellationToken.None);

        // Assert
        result.BatchId.Should().NotBeEmpty();
        result.AcceptedCount.Should().Be(1);

        await _repo.Received(1).AddAsync(Arg.Any<PhotoBatchUpload>(), Arg.Any<CancellationToken>());
        await _blob.Received(1).StoreAsync(
            Arg.Any<Stream>(),
            Arg.Any<string>(),
            BlobCategory.PhotoBatch,
            cmd.GameId.ToString(),
            Arg.Any<CancellationToken>());
        await _mediator.Received(1).Send(
            Arg.Is<EnqueuePhotoBatchProcessingCommand>(c => c.BatchId == result.BatchId),
            Arg.Any<CancellationToken>());
        // #5543: two saves — the batch row before any file, then its pages once every file is stored.
        await _uow.Received(2).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_MultiplePhotos_StoresAllAndAcceptsAll()
    {
        // Arrange
        var b64 = Convert.ToBase64String(new byte[] { 0x01 });
        var cmd = new UploadPhotoBatchCommand(
            UserId: Guid.NewGuid(),
            GameId: Guid.NewGuid(),
            SourceLanguage: "en",
            Photos:
            [
                new PhotoUploadDto("p1.jpg", b64),
                new PhotoUploadDto("p2.jpg", b64),
                new PhotoUploadDto("p3.jpg", b64),
            ]);

        // Act
        var result = await _sut.Handle(cmd, CancellationToken.None);

        // Assert
        result.AcceptedCount.Should().Be(3);
        await _blob.Received(3).StoreAsync(
            Arg.Any<Stream>(),
            Arg.Any<string>(),
            BlobCategory.PhotoBatch,
            cmd.GameId.ToString(),
            Arg.Any<CancellationToken>());
    }

    // #5543: the storage saves a file as {fileId}_{name} and finds it only by that id. The upload ignored it, so the
    // processor had nothing to read the page with.
    [Fact]
    public async Task Handle_EachPage_KeepsTheFileIdTheStorageReturned_UnderTheUnchangedName()
    {
        PhotoBatchUpload? added = null;
        await _repo.AddAsync(Arg.Do<PhotoBatchUpload>(b => added = b), Arg.Any<CancellationToken>());
        _blob
            .StoreAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<BlobCategory>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(
                new BlobStorageResult(true, "id-of-page-1", "p1", 1L),
                new BlobStorageResult(true, "id-of-page-2", "p2", 1L));
        var b64 = Convert.ToBase64String(new byte[] { 0x01 });
        var cmd = new UploadPhotoBatchCommand(
            Guid.NewGuid(), Guid.NewGuid(), "it",
            [new PhotoUploadDto("a.jpg", b64), new PhotoUploadDto("b.jpg", b64)]);

        var result = await _sut.Handle(cmd, CancellationToken.None);

        added.Should().NotBeNull();
        var pages = added!.Pages.OrderBy(p => p.PageNumber).ToList();
        pages.Select(p => p.PageNumber).Should().Equal(1, 2);
        pages.Select(p => p.StorageFileId).Should().Equal("id-of-page-1", "id-of-page-2");
        // #5515 deletes a departing user's files by this name: it must not change.
        pages.Select(p => p.BlobKey).Should().Equal(
            $"photo-batch-{result.BatchId}-page-000.jpg",
            $"photo-batch-{result.BatchId}-page-001.jpg");
        pages.Should().OnlyContain(p => p.IndexedAt == null, "the OCR has not read them yet");
        // Added as new rows: UpdateAsync would attach them as rows that exist, and the save would update nothing.
        await _repo.Received(1).AddPagesAsync(
            Arg.Is<IReadOnlyCollection<PhotoBatchPage>>(rows => rows.Select(p => p.StorageFileId).SequenceEqual(new[] { "id-of-page-1", "id-of-page-2" })),
            Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().UpdateAsync(Arg.Any<PhotoBatchUpload>(), Arg.Any<CancellationToken>());
    }

    // #5543: a refused store used to be ignored, and the batch was queued with a page that did not exist. Two ways to
    // refuse: a failed result, and a "successful" one without the file id the page would be read with.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_WhenTheStorageRefusesAPage_FailsTheBatch_DeletesTheStoredPages_AndQueuesNothing(bool reportsSuccessWithoutFileId)
    {
        var refused = reportsSuccessWithoutFileId
            ? new BlobStorageResult(true, null, "path-without-id", 1L)
            : new BlobStorageResult(false, null, null, 0L, BlobStorageFailureText.S3);
        PhotoBatchUpload? added = null;
        await _repo.AddAsync(Arg.Do<PhotoBatchUpload>(b => added = b), Arg.Any<CancellationToken>());
        _blob
            .StoreAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<BlobCategory>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new BlobStorageResult(true, "id-of-page-1", "p1", 1L), refused);
        var b64 = Convert.ToBase64String(new byte[] { 0x01 });
        var gameId = Guid.NewGuid();
        var cmd = new UploadPhotoBatchCommand(
            Guid.NewGuid(), gameId, "it",
            [new PhotoUploadDto("a.jpg", b64), new PhotoUploadDto("b.jpg", b64), new PhotoUploadDto("c.jpg", b64)]);

        var act = () => _sut.Handle(cmd, CancellationToken.None);

        var thrown = await act.Should().ThrowAsync<ExternalServiceException>();
        thrown.Which.StatusCode.Should().Be(503);
        thrown.Which.ErrorCode.Should().Be(UploadPhotoBatchCommandHandler.StorageFailedErrorCode);
        await _mediator.DidNotReceive().Send(Arg.Any<EnqueuePhotoBatchProcessingCommand>(), Arg.Any<CancellationToken>());
        await _blob.Received(2).StoreAsync(
            Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<BlobCategory>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _blob.Received(1).DeleteAsync("id-of-page-1", BlobCategory.PhotoBatch, gameId.ToString(), Arg.Any<CancellationToken>());
        added.Should().NotBeNull();
        added!.Status.Should().Be(PhotoBatchStatus.Failed);
        added.Pages.Should().BeEmpty("no page row points at a file that was deleted or never stored");
        await _repo.DidNotReceive().AddPagesAsync(Arg.Any<IReadOnlyCollection<PhotoBatchPage>>(), Arg.Any<CancellationToken>());
        await _repo.Received(1).UpdateAsync(added, Arg.Any<CancellationToken>());
    }
}
