using System.Security.Cryptography;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Seeders;
using Api.Infrastructure.Seeders.Catalog;
using Api.Infrastructure.Seeders.Catalog.BggCoverPackage;
using Api.SharedKernel.Domain.Covers;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.Infrastructure.Seeders.Catalog.BggCoverPackage;
using Api.Tests.Infrastructure.Seeders.ReferenceQuestions;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.Integration.SharedGameCatalog;

/// <summary>La fixture di <see cref="BggCoverPackageSeedLayerTests"/>: l'host vero, un database per test.</summary>
public sealed class BggCoverPackageSeedHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "bgg_pkg_seed");

/// <summary>
/// #5452: il seed delle copertine BGG dal pacchetto locale, su Postgres vero. Lo storage è un bucket in
/// memoria; tutto il resto (comando, aggregato, reconcile delle assegnazioni, cache) è quello dell'host.
/// </summary>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5452")]
public sealed class BggCoverPackageSeedLayerTests : IClassFixture<BggCoverPackageSeedHostFixture>, IAsyncLifetime
{
    private const int Catan = 13;
    private const int Azul = 230802;
    private static readonly Guid AdminId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");

    private readonly BggCoverPackageSeedHostFixture _hostFixture;
    private readonly string _package = Path.Combine(Path.GetTempPath(), "bgg-pkg-it-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _manifestRows = [];
    private readonly InMemoryBggCoverStore _store = new();

    public BggCoverPackageSeedLayerTests(BggCoverPackageSeedHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _hostFixture.BeginTestAsync();

        // #5515: l'assegnazione nomina come autore l'admin del seed, e created_by ha la chiave verso users. In
        // produzione è un admin che c'è (SeedOrchestrator.ResolveSystemUserIdAsync), altrimenti il livello non scrive.
        using var scope = _hostFixture.Factory.Services.CreateScope();
        await TestSessionHelper.CreateAdminSessionAsync(
            scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>(), AdminId, Ct);
    }

    public ValueTask DisposeAsync()
    {
        if (Directory.Exists(_package))
            Directory.Delete(_package, recursive: true);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task OnAFreshCatalog_ItUploadsSetsAndAssigns_AndASecondRunChangesNothing()
    {
        var catan = await SeedGameAsync("Catan", Catan);
        var azul = await SeedGameAsync("Azul", Azul);
        await SeedGameAsync("Uncovered", 999);
        await SeedGameAsync("No BGG id", bggId: null);
        AddToPackage(Catan, ".png", [1, 2, 3]);
        AddToPackage(Azul, ".jpg", [4, 5, 6, 7]);
        AddToPackage(555, ".jpg", [8]); // nessun gioco del catalogo
        var logger = new CapturingLogger();

        await RunAsync(logger);
        var first = await AssignmentsAsync();
        await RunAsync(logger);
        var second = await AssignmentsAsync();

        logger.At(LogLevel.Error).Should().BeEmpty();
        _store.Uploads.Should().Be(2, "la riga senza gioco non si carica, e il secondo giro non ricarica niente");
        _store.Objects.Keys.Should().BeEquivalentTo(["bgg-covers/13/cover.png", "bgg-covers/230802/cover.jpg"]);
        _store.Objects["bgg-covers/13/cover.png"].Should().Equal(1, 2, 3);

        (await BggKeyAsync(catan)).Should().Be("bgg-covers/13/cover.png");
        (await BggKeyAsync(azul)).Should().Be("bgg-covers/230802/cover.jpg");
        first.Should().HaveCount(4).And.OnlyContain(a => a.Source == CoverAssignmentSource.Bgg);
        first.Where(a => a.SharedGameId == catan).Select(a => a.Context)
            .Should().BeEquivalentTo([CoverContext.Card, CoverContext.Hero], "Social no: decisione dell'owner");

        second.Should().BeEquivalentTo(first, o => o.WithStrictOrdering(),
            "il secondo giro non crea, non cambia e non tocca nessuna assegnazione");
        logger.At(LogLevel.Information).Should().Contain(m => m.Contains("999"),
            "i giochi del catalogo che il pacchetto non copre si elencano");
    }

    [Fact]
    public async Task AfterAWipedBucket_TheObjectComesBack_AndAnAdminChoiceIsKept()
    {
        var catan = await SeedGameAsync("Catan", Catan, bggCoverKey: "bgg-covers/13/cover.png");
        await SeedAssignmentAsync(catan, CoverContext.Hero, CoverAssignmentSource.Pdf);
        AddToPackage(Catan, ".png", [1, 2, 3]);
        var logger = new CapturingLogger();

        await RunAsync(logger);

        logger.At(LogLevel.Error).Should().BeEmpty();
        _store.Objects.Should().ContainKey("bgg-covers/13/cover.png", "il volume era vuoto: l'oggetto si ricarica");
        var assignments = await AssignmentsAsync();
        assignments.Single(a => a.Context == CoverContext.Hero).Source
            .Should().Be(CoverAssignmentSource.Pdf, "il seed non sovrascrive una scelta dell'admin");
        assignments.Single(a => a.Context == CoverContext.Card).Source.Should().Be(CoverAssignmentSource.Bgg);
    }

    [Fact]
    public async Task ACorruptedFile_SkipsOnlyItsGame_AndTheWarningNamesIt()
    {
        var catan = await SeedGameAsync("Catan", Catan);
        var azul = await SeedGameAsync("Azul", Azul);
        AddToPackage(Catan, ".png", [1, 2, 3]);
        AddToPackage(Azul, ".jpg", [4, 5, 6]);
        await File.WriteAllBytesAsync(Path.Combine(_package, "bgg-covers", "230802", "cover.jpg"), [9, 9, 9], Ct);
        var logger = new CapturingLogger();

        await RunAsync(logger);

        logger.At(LogLevel.Error).Should().BeEmpty();
        logger.At(LogLevel.Warning).Should().ContainSingle(m => m.Contains("230802") && m.Contains("sha256"));
        (await BggKeyAsync(azul)).Should().BeNull();
        (await AssignmentsAsync()).Should().OnlyContain(a => a.SharedGameId == catan);
        (await BggKeyAsync(catan)).Should().Be("bgg-covers/13/cover.png");
    }

    [Fact]
    public async Task AStorageThatDoesNotAnswer_WritesNothing()
    {
        var catan = await SeedGameAsync("Catan", Catan);
        AddToPackage(Catan, ".png", [1, 2, 3]);
        _store.FailExistenceChecks = true;
        var logger = new CapturingLogger();

        await RunAsync(logger);

        logger.At(LogLevel.Error).Should().BeEmpty();
        logger.At(LogLevel.Warning).Should().Contain(m => m.Contains("13"));
        (await BggKeyAsync(catan)).Should().BeNull("«lo storage non risponde» non è «l'oggetto c'è»");
        (await AssignmentsAsync()).Should().BeEmpty();
    }

    [Fact]
    public void TheLayer_IsRegistered_AndRunsOnlyInDev_AfterTheCatalog()
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var layers = scope.ServiceProvider.GetServices<ISeedLayer>().ToList();

        layers.OfType<BggCoverPackageSeedLayer>().Should().ContainSingle();
        var dev = SeedOrchestrator.FilterLayers(layers, SeedProfile.Dev).ToList();
        dev.FindIndex(l => l is BggCoverPackageSeedLayer)
            .Should().BeGreaterThan(dev.FindIndex(l => l is CatalogSeedLayer), "i giochi li crea il catalogo, prima");
        foreach (var profile in new[] { SeedProfile.Staging, SeedProfile.Prod })
        {
            SeedOrchestrator.FilterLayers(layers, profile).OfType<BggCoverPackageSeedLayer>()
                .Should().BeEmpty($"ADR-059 §7.3: mai nel profilo {profile}");
        }
    }

    // ─── Supporto ───────────────────────────────────────────────────────────────

    private void AddToPackage(int bggId, string extension, byte[] bytes)
    {
        var id = bggId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var dir = Path.Combine(_package, "bgg-covers", id);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "cover" + extension), bytes);
        _manifestRows.Add(
            $"{id},{Guid.NewGuid()},Game {id},bgg-covers/{id}/cover{extension},{bytes.Length},{Convert.ToHexStringLower(SHA256.HashData(bytes))}");
        File.WriteAllLines(
            Path.Combine(_package, BggCoverPackageReader.ManifestFileName),
            ["bgg_id,shared_game_id,title,key,bytes,sha256", .. _manifestRows]);
    }

    private async Task RunAsync(CapturingLogger logger)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [BggCoverPackageSeedLayer.DirectoryVariable] = _package })
            .Build();
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(e => e.EnvironmentName).Returns(Environments.Development);

        // Il livello legge configurazione, ambiente e storage da qui; il comando e i suoi gestori
        // arrivano dallo scope vero, con lo stesso DbContext.
        var services = new OverridingServiceProvider(scope.ServiceProvider, new Dictionary<Type, object>
        {
            [typeof(IConfiguration)] = config,
            [typeof(IHostEnvironment)] = environment.Object,
            [typeof(IBggCoverUploadPipeline)] = _store,
        });

        await new BggCoverPackageSeedLayer().SeedAsync(
            new SeedContext(SeedProfile.Dev, db, services, logger, AdminId), Ct);
    }

    private async Task<Guid> SeedGameAsync(string title, int? bggId, string? bggCoverKey = null)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var id = Guid.NewGuid();
        db.SharedGames.Add(new SharedGameEntity
        {
            Id = id,
            Title = title,
            BggId = bggId,
            BggCoverR2Key = bggCoverKey,
            Description = "Integration test game",
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            YearPublished = 2024,
            MinPlayers = 2,
            MaxPlayers = 4,
            PlayingTimeMinutes = 45,
            MinAge = 8,
            Status = 1,
            CreatedBy = AdminId,
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(Ct);
        return id;
    }

    private async Task SeedAssignmentAsync(Guid gameId, CoverContext context, CoverAssignmentSource source)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        db.GameCoverAssignments.Add(new GameCoverAssignmentEntity
        {
            Id = Guid.NewGuid(),
            SharedGameId = gameId,
            Context = context,
            Source = source,
            FocalX = 0.5,
            FocalY = 0.5,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = AdminId,
        });
        await db.SaveChangesAsync(Ct);
    }

    private async Task<string?> BggKeyAsync(Guid gameId)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.SharedGames.AsNoTracking().Where(g => g.Id == gameId).Select(g => g.BggCoverR2Key).SingleAsync(Ct);
    }

    private async Task<List<AssignmentRow>> AssignmentsAsync()
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.GameCoverAssignments.AsNoTracking()
            .OrderBy(a => a.SharedGameId).ThenBy(a => a.Context)
            .Select(a => new AssignmentRow(a.Id, a.SharedGameId, a.Context, a.Source, a.CreatedAt, a.UpdatedAt))
            .ToListAsync(Ct);
    }

    private sealed record AssignmentRow(
        Guid Id, Guid SharedGameId, CoverContext Context, CoverAssignmentSource Source, DateTime CreatedAt, DateTime? UpdatedAt);

    /// <summary>Un provider che risponde con <paramref name="overrides"/> per quei tipi e delega il resto.</summary>
    private sealed class OverridingServiceProvider(IServiceProvider inner, IReadOnlyDictionary<Type, object> overrides)
        : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            overrides.TryGetValue(serviceType, out var value) ? value : inner.GetService(serviceType);
    }
}
