using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using Api.DevTools.MockImpls;
using Api.Services.Pdf;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.Unit.Services;

/// <summary>
/// #5305: <see cref="IBlobStorageService.RetrieveRawKeyStrictAsync"/> dice <c>null</c> solo quando l'oggetto
/// non c'è, e lancia per ogni altro errore. La lettura indulgente (<see cref="IBlobStorageService.RetrieveRawKeyAsync"/>)
/// trasforma ogni errore in <c>null</c>, e il calcolo della tinta lo scambiava per «copertina assente»:
/// con lo storage giù ogni gioco veniva registrato in Terracotta e non più ricalcolato.
/// </summary>
[Trait("Category", "Unit")]
[Trait("BoundedContext", "SharedGameCatalog")]
public sealed class RawKeyStrictReadTests
{
    private const string Key = "covers/pdf/abc/cover-preview.webp";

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

    [Fact]
    public async Task S3_an_object_that_exists_is_returned()
    {
        var client = new Mock<IAmazonS3>();
        client
            .Setup(c => c.GetObjectAsync(It.Is<GetObjectRequest>(r => r.Key == Key && r.BucketName == "bucket"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetObjectResponse { ResponseStream = new MemoryStream([1, 2, 3]) });

        await using var stream = await S3(client).RetrieveRawKeyStrictAsync(Key, TestContext.Current.CancellationToken);

        stream.Should().NotBeNull();
        using var copy = new MemoryStream();
        await stream!.CopyToAsync(copy, TestContext.Current.CancellationToken);
        copy.ToArray().Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task S3_a_missing_object_is_null()
    {
        var client = new Mock<IAmazonS3>();
        client
            .Setup(c => c.GetObjectAsync(It.IsAny<GetObjectRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AmazonS3Exception("NoSuchKey") { StatusCode = HttpStatusCode.NotFound });

        var stream = await S3(client).RetrieveRawKeyStrictAsync(Key, TestContext.Current.CancellationToken);

        stream.Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task S3_any_other_storage_error_is_thrown(HttpStatusCode status)
    {
        var client = new Mock<IAmazonS3>();
        client
            .Setup(c => c.GetObjectAsync(It.IsAny<GetObjectRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AmazonS3Exception("boom") { StatusCode = status });

        var act = () => S3(client).RetrieveRawKeyStrictAsync(Key, TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<AmazonS3Exception>()).Which.StatusCode.Should().Be(status);
    }

    [Fact]
    public async Task S3_a_network_error_is_thrown()
    {
        var client = new Mock<IAmazonS3>();
        client
            .Setup(c => c.GetObjectAsync(It.IsAny<GetObjectRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("connection refused"));

        var act = () => S3(client).RetrieveRawKeyStrictAsync(Key, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task S3_the_lenient_read_keeps_its_contract_for_the_cover_editor()
    {
        // L'editor delle copertine (#3611) conta su null anche per gli errori: quella lettura non cambia.
        var client = new Mock<IAmazonS3>();
        client
            .Setup(c => c.GetObjectAsync(It.IsAny<GetObjectRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AmazonS3Exception("boom") { StatusCode = HttpStatusCode.InternalServerError });

        var stream = await S3(client).RetrieveRawKeyAsync(Key, TestContext.Current.CancellationToken);

        stream.Should().BeNull();
    }

    [Fact]
    public async Task Local_storage_does_not_host_raw_keys_and_says_so()
    {
        IBlobStorageService local = new BlobStorageService(
            new ConfigurationBuilder().Build(),
            NullLogger<BlobStorageService>.Instance);

        var act = () => local.RetrieveRawKeyStrictAsync(Key, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<NotSupportedException>();
    }

    [Fact]
    public async Task DevTools_mock_reads_its_own_store()
    {
        IBlobStorageService mock = new MockBlobStorageService();
        await mock.StoreRawKeyAsync(Key, new MemoryStream([9]), "image/webp", TestContext.Current.CancellationToken);

        await using var found = await mock.RetrieveRawKeyStrictAsync(Key, TestContext.Current.CancellationToken);
        var missing = await mock.RetrieveRawKeyStrictAsync("covers/nope", TestContext.Current.CancellationToken);

        found.Should().NotBeNull();
        missing.Should().BeNull();
    }
}
