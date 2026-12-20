using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.Infrastructure.Seeders;
using Api.Infrastructure.Seeders.Catalog.BggCoverPackage;
using Api.Tests.Constants;
using Api.Tests.Infrastructure.Seeders.ReferenceQuestions;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.Infrastructure.Seeders.Catalog.BggCoverPackage;

/// <summary>
/// #5452: i percorsi del livello che non arrivano al database. Il database è nullo apposta: se il livello
/// lo usasse, la <c>NullReferenceException</c> finirebbe nel log come errore, e i test lo vedrebbero.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5452")]
public sealed class BggCoverPackageSeedLayerUnitTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bgg-pkg-layer-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void ItRunsOnlyInTheDevProfile()
    {
        var layer = new BggCoverPackageSeedLayer();

        layer.MinimumProfile.Should().Be(SeedProfile.Dev, "ADR-059 §7.3: solo lo stack locale di sviluppo");
        layer.Name.Should().Be("BggCoverPackage");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task WithoutTheDirectoryVariable_ItSaysSoOnce_AndDoesNothing(string? value)
    {
        var logger = new CapturingLogger();

        await Run(logger, value, environment: Environments.Development, store: new InMemoryBggCoverStore());

        logger.At(LogLevel.Error).Should().BeEmpty();
        logger.At(LogLevel.Warning).Should().BeEmpty();
        logger.At(LogLevel.Information).Should().ContainSingle().Which.Should().Contain("SEED_BGG_COVERS_DIR");
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    [InlineData("Testing")]
    public async Task OutsideDevelopment_ItWarns_AndDoesNothing(string environment)
    {
        WriteManifest();
        var logger = new CapturingLogger();
        var store = new InMemoryBggCoverStore();

        await Run(logger, _dir, environment, store);

        logger.At(LogLevel.Error).Should().BeEmpty();
        logger.At(LogLevel.Warning).Should().ContainSingle().Which.Should().Contain("Development").And.Contain(environment);
        store.Uploads.Should().Be(0);
    }

    [Fact]
    public async Task AMissingManifest_IsAWarningThatNamesThePath()
    {
        Directory.CreateDirectory(_dir);
        var logger = new CapturingLogger();

        await Run(logger, _dir, Environments.Development, new InMemoryBggCoverStore());

        logger.At(LogLevel.Error).Should().BeEmpty();
        logger.At(LogLevel.Warning).Should().ContainSingle().Which.Should().Contain(_dir);
    }

    [Fact]
    public async Task WithoutS3Storage_ItSaysSo_AndDoesNothing()
    {
        WriteManifest();
        var logger = new CapturingLogger();

        await Run(logger, _dir, Environments.Development, store: null);

        logger.At(LogLevel.Error).Should().BeEmpty();
        logger.At(LogLevel.Warning).Should().BeEmpty();
        logger.At(LogLevel.Information).Should().ContainSingle().Which.Should().Contain("STORAGE_PROVIDER");
    }

    [Fact]
    public async Task AnUnexpectedFailure_IsLoggedAsAnError_InsteadOfStoppingTheLayersAfterIt()
    {
        WriteManifest();
        var logger = new CapturingLogger();

        // DbContext nullo: la prima lettura del catalogo lancia.
        var seed = () => Run(logger, _dir, Environments.Development, new InMemoryBggCoverStore());

        await seed.Should().NotThrowAsync("l'orchestratore non isola i livelli: un'eccezione fermerebbe quelli dopo");
        logger.At(LogLevel.Error).Should().ContainSingle();
    }

    [Fact]
    public async Task ACancellation_IsNotSwallowed()
    {
        WriteManifest();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var seed = () => Run(new CapturingLogger(), _dir, Environments.Development, new InMemoryBggCoverStore(), cts.Token);

        await seed.Should().ThrowAsync<OperationCanceledException>();
    }

    private void WriteManifest()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(
            Path.Combine(_dir, BggCoverPackageReader.ManifestFileName),
            "bgg_id,shared_game_id,title,key,bytes,sha256\n13,x,Catan,bgg-covers/13/cover.png,3," + new string('a', 64) + "\n");
    }

    private static Task Run(
        CapturingLogger logger,
        string? directory,
        string environment,
        InMemoryBggCoverStore? store,
        CancellationToken ct = default)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [BggCoverPackageSeedLayer.DirectoryVariable] = directory })
            .Build();
        var host = new Mock<IHostEnvironment>();
        host.SetupGet(h => h.EnvironmentName).Returns(environment);

        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(config)
            .AddSingleton(host.Object);
        if (store is not null)
            services.AddSingleton<IBggCoverUploadPipeline>(store);

        var context = new SeedContext(SeedProfile.Dev, DbContext: null!, services.BuildServiceProvider(), logger, Guid.NewGuid());
        return new BggCoverPackageSeedLayer().SeedAsync(context, ct == default ? Ct : ct);
    }
}
