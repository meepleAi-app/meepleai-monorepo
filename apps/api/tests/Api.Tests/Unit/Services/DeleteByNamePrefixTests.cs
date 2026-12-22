using Amazon.S3;
using Amazon.S3.Model;
using Api.BoundedContexts.DocumentProcessing.Application.Services;
using Api.Services.Pdf;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.Unit.Services;

/// <summary>
/// #5515: <see cref="IBlobStorageService.DeleteByNamePrefixAsync"/> cancella i file di una cartella il cui nome, dopo
/// l'id che lo storage gli mette davanti, comincia con un prefisso. Con l'account se ne vanno così le pagine dei lotti
/// di foto, comprese quelle dei lotti caricati prima di #5543, che l'id di file non lo salvavano.
/// </summary>
[Trait("Category", "Unit")]
[Trait("BoundedContext", "DocumentProcessing")]
public sealed class DeleteByNamePrefixTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"blob-prefix-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Theory]
    [InlineData("0123abcd_photo-batch-x-page-001.jpg", true)]
    [InlineData("0123abcd_photo-batch-x-page-", true)]
    [InlineData("0123abcd_other-photo-batch-x-page-001.jpg", false)]
    [InlineData("photo-batch-x-page-001.jpg", false)]
    [InlineData("_photo-batch-x-page-001.jpg", false)]
    [InlineData("0123abcd/x_photo-batch-x-page-001.jpg", false)]
    public void The_name_after_the_file_id_is_what_is_compared(string storedName, bool expected)
    {
        BlobStoredName.HasNamePrefix(storedName, "photo-batch-x-page-").Should().Be(expected);
    }

    [Fact]
    public void A_page_name_starts_with_its_batch_prefix_and_keeps_the_name_it_had()
    {
        var batchId = Guid.NewGuid();

        var page = PhotoBatchFileName.Page(batchId, 7);

        page.Should().Be($"photo-batch-{batchId}-page-007.jpg", "the pages already stored were written with this name");
        page.Should().StartWith(PhotoBatchFileName.PagePrefix(batchId));
        PhotoBatchFileName.Page(Guid.NewGuid(), 7).Should().NotStartWith(PhotoBatchFileName.PagePrefix(batchId));
    }

    [Fact]
    public async Task Local_only_the_pages_of_that_batch_go()
    {
        var storage = Local();
        var gameId = Guid.NewGuid().ToString();
        var batch = Guid.NewGuid();
        var otherBatch = Guid.NewGuid();
        var first = await StoreAsync(storage, PhotoBatchFileName.Page(batch, 0), gameId);
        var second = await StoreAsync(storage, PhotoBatchFileName.Page(batch, 1), gameId);
        var kept = await StoreAsync(storage, PhotoBatchFileName.Page(otherBatch, 0), gameId);
        var unrelated = await StoreAsync(storage, "notes.txt", gameId);

        var deleted = await storage.DeleteByNamePrefixAsync(
            BlobCategory.PhotoBatch, gameId, PhotoBatchFileName.PagePrefix(batch), TestContext.Current.CancellationToken);

        deleted.Should().Be(2);
        File.Exists(first).Should().BeFalse();
        File.Exists(second).Should().BeFalse();
        File.Exists(kept).Should().BeTrue("another batch of the same game");
        File.Exists(unrelated).Should().BeTrue();
    }

    [Fact]
    public async Task Local_a_folder_that_is_not_there_deletes_nothing()
    {
        var deleted = await Local().DeleteByNamePrefixAsync(
            BlobCategory.PhotoBatch, Guid.NewGuid().ToString(), "photo-batch-", TestContext.Current.CancellationToken);

        deleted.Should().Be(0);
    }

    [Theory]
    [InlineData("..", "photo-batch-")]
    [InlineData("game", "../photo-batch-")]
    [InlineData("game", "*")]
    public async Task Local_a_key_or_prefix_outside_the_identifier_alphabet_is_refused(string resourceKey, string prefix)
    {
        var act = () => Local().DeleteByNamePrefixAsync(
            BlobCategory.PhotoBatch, resourceKey, prefix, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task S3_every_page_of_the_listing_is_read_and_only_the_matching_keys_go()
    {
        var gameId = Guid.NewGuid().ToString();
        var folder = $"photo-batches/{gameId}/";
        var batch = Guid.NewGuid();
        var prefix = PhotoBatchFileName.PagePrefix(batch);
        var client = new Mock<IAmazonS3>();
        client
            .Setup(c => c.ListObjectsV2Async(
                It.Is<ListObjectsV2Request>(r => r.Prefix == folder && r.ContinuationToken == null),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ListObjectsV2Response
            {
                S3Objects = [Object($"{folder}aa_{prefix}000.jpg"), Object($"{folder}bb_photo-batch-{Guid.NewGuid()}-page-000.jpg")],
                IsTruncated = true,
                NextContinuationToken = "next",
            });
        client
            .Setup(c => c.ListObjectsV2Async(
                It.Is<ListObjectsV2Request>(r => r.Prefix == folder && r.ContinuationToken == "next"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ListObjectsV2Response
            {
                S3Objects = [Object($"{folder}cc_{prefix}001.jpg")],
                IsTruncated = false,
            });
        var deletedKeys = new List<string>();
        client
            .Setup(c => c.DeleteObjectAsync(It.IsAny<DeleteObjectRequest>(), It.IsAny<CancellationToken>()))
            .Callback<DeleteObjectRequest, CancellationToken>((r, _) => deletedKeys.Add(r.Key))
            .ReturnsAsync(new DeleteObjectResponse());

        var deleted = await S3(client).DeleteByNamePrefixAsync(
            BlobCategory.PhotoBatch, gameId, prefix, TestContext.Current.CancellationToken);

        deleted.Should().Be(2);
        deletedKeys.Should().Equal($"{folder}aa_{prefix}000.jpg", $"{folder}cc_{prefix}001.jpg");
    }

    [Fact]
    public async Task S3_a_failure_of_the_storage_is_thrown()
    {
        var client = new Mock<IAmazonS3>();
        client
            .Setup(c => c.ListObjectsV2Async(It.IsAny<ListObjectsV2Request>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AmazonS3Exception("boom"));

        var act = () => S3(client).DeleteByNamePrefixAsync(
            BlobCategory.PhotoBatch, Guid.NewGuid().ToString(), "photo-batch-", TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<AmazonS3Exception>("the caller decides what a failure means");
    }

    private BlobStorageService Local() => new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["PDF_STORAGE_PATH"] = _root }).Build(),
        NullLogger<BlobStorageService>.Instance);

    private static S3BlobStorageService S3(Mock<IAmazonS3> client) => new(
        client.Object,
        new S3StorageOptions
        {
            Endpoint = "https://test.r2.cloudflarestorage.com",
            AccessKey = "k",
            SecretKey = "s",
            BucketName = "bucket",
            Region = "auto",
        },
        NullLogger<S3BlobStorageService>.Instance);

    private static S3Object Object(string key) => new() { Key = key };

    private static async Task<string> StoreAsync(BlobStorageService storage, string fileName, string gameId)
    {
        using var content = new MemoryStream([1, 2, 3]);
        var result = await storage.StoreAsync(
            content, fileName, BlobCategory.PhotoBatch, gameId, TestContext.Current.CancellationToken);
        result.Success.Should().BeTrue();
        return result.FilePath!;
    }
}
