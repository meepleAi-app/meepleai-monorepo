using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Infrastructure.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Services.Pdf;
using Api.SharedKernel.Domain.Covers;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using ImageMagick;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Xunit;

namespace Api.Tests.Integration.SharedGameCatalog;

/// <summary>
/// #5305 (tappa 1 di #5297): il calcolo della tinta dei giochi del catalogo. Il giro legge la copertina
/// della card dal nostro storage, ne sceglie la tinta e la scrive con la chiave da cui viene; ricalcola
/// solo quando le copertine cambiano. Le scritture sono <c>ExecuteUpdate</c>, quindi serve Postgres.
/// </summary>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5305")]
public sealed class GameTintSweepIntegrationTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private readonly Mock<IBlobStorageService> _blobs = new(MockBehavior.Strict);
    private readonly Mock<ISharedGameCacheInvalidator> _caches = new();
    private readonly Dictionary<string, byte[]> _stored = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failing = new(StringComparer.Ordinal);
    private readonly List<string> _reads = [];
    private bool _rawKeysUnsupported;
    private string _databaseName = string.Empty;
    private ServiceProvider? _serviceProvider;
    private MeepleAiDbContext? _db;
    private Guid _admin;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public GameTintSweepIntegrationTests(SharedTestcontainersFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_game_tint_{Guid.NewGuid():N}";
        var connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);

        var services = IntegrationServiceCollectionBuilder.CreateBase(connectionString);
        _serviceProvider = services.BuildServiceProvider();
        _db = _serviceProvider.GetRequiredService<MeepleAiDbContext>();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await _db.Database.MigrateAsync(Ct);
                break;
            }
            catch (NpgsqlException) when (attempt < 2)
            {
                await Task.Delay(500, Ct);
            }
        }

        _admin = Guid.NewGuid();
        _db.Users.Add(new UserEntity { Id = _admin, Email = $"admin-{_admin:N}@test.local", CreatedAt = DateTime.UtcNow });
        await _db.SaveChangesAsync(Ct);

        _blobs
            .Setup(b => b.RetrieveRawKeyStrictAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string key, CancellationToken _) =>
            {
                _reads.Add(key);
                if (_rawKeysUnsupported)
                {
                    throw new NotSupportedException("local storage");
                }

                if (_failing.Contains(key))
                {
                    throw new IOException($"storage down for {key}");
                }

                return Task.FromResult<Stream?>(_stored.TryGetValue(key, out var bytes) ? new MemoryStream(bytes) : null);
            });
    }

    public async ValueTask DisposeAsync()
    {
        if (_db is not null)
            await _db.DisposeAsync();
        if (_serviceProvider is not null)
            await _serviceProvider.DisposeAsync();
        if (!string.IsNullOrEmpty(_databaseName))
        {
            try { await _fixture.DropIsolatedDatabaseAsync(_databaseName); }
            catch { /* best-effort cleanup */ }
        }
    }

    private GameTintSweep Sweep() => new(
        _db!,
        _blobs.Object,
        new CoverDominantColorExtractor(NullLogger<CoverDominantColorExtractor>.Instance),
        _caches.Object,
        NullLogger<GameTintSweep>.Instance);

    [Fact]
    public async Task A_game_with_a_pdf_cover_gets_the_tint_of_its_colour_and_the_key()
    {
        var game = await SeedGameAsync(pdfKey: "pdf-covers/verde");
        var physical = CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/verde");
        Store(physical, Png("#6fa35b"));

        var updated = await Sweep().RunBatchAsync(batchSize: 10, Ct);

        updated.Should().Be(1);
        var row = await RowAsync(game);
        row.TintAuto.Should().Be(GameTint.Bosco);
        row.TintSourceKey.Should().Be(physical);
        _caches.Verify(c => c.EvictDetailsAndListAsync(
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(game)), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_second_run_without_changes_reads_nothing()
    {
        await SeedGameAsync(pdfKey: "pdf-covers/verde");
        Store(CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/verde"), Png("#6fa35b"));
        await Sweep().RunBatchAsync(batchSize: 10, Ct);
        _reads.Clear();

        var updated = await Sweep().RunBatchAsync(batchSize: 10, Ct);

        updated.Should().Be(0);
        _reads.Should().BeEmpty("la firma delle copertine non è cambiata");
    }

    [Fact]
    public async Task A_changed_cover_is_recomputed()
    {
        var game = await SeedGameAsync(pdfKey: "pdf-covers/verde");
        Store(CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/verde"), Png("#6fa35b"));
        await Sweep().RunBatchAsync(batchSize: 10, Ct);

        await _db!.SharedGames.Where(g => g.Id == game)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.PdfCoverR2Key, "pdf-covers/giallo"), Ct);
        Store(CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/giallo"), Png("#f4e400"));

        var updated = await Sweep().RunBatchAsync(batchSize: 10, Ct);

        updated.Should().Be(1);
        (await RowAsync(game)).TintAuto.Should().Be(GameTint.Sabbia);
    }

    [Fact]
    public async Task A_missing_object_falls_to_the_next_source()
    {
        var game = await SeedGameAsync(pdfKey: "pdf-covers/sparita", wikidataKey: "wikidata-covers/blu");
        Store(CoverKeyBuilder.PhysicalKeyFor(CoverKind.Wikidata, "wikidata-covers/blu"), Png("#2f6fd0"));

        await Sweep().RunBatchAsync(batchSize: 10, Ct);

        (await RowAsync(game)).TintAuto.Should().Be(GameTint.Notte);
    }

    [Fact]
    public async Task The_card_crop_chosen_by_an_admin_wins()
    {
        var game = await SeedGameAsync(pdfKey: "pdf-covers/verde");
        Store(CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/verde"), Png("#6fa35b"));
        var crop = CoverKeyBuilder.ContextCropPhysicalKey(game, CoverContext.Card);
        Store(crop, Png("#7a4fb0"));
        _db!.GameCoverAssignments.Add(new GameCoverAssignmentEntity
        {
            Id = Guid.NewGuid(),
            SharedGameId = game,
            Context = CoverContext.Card,
            Source = CoverAssignmentSource.Pdf,
            GeneratedR2Key = crop,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = _admin,
        });
        await _db.SaveChangesAsync(Ct);

        await Sweep().RunBatchAsync(batchSize: 10, Ct);

        var row = await RowAsync(game);
        row.TintAuto.Should().Be(GameTint.Viola);
        row.TintSourceKey.Should().StartWith(crop);
    }

    [Fact]
    public async Task A_cover_that_is_not_an_image_is_recorded_as_the_house_tint_and_not_retried()
    {
        var game = await SeedGameAsync(pdfKey: "pdf-covers/rotta");
        Store(CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/rotta"), "non sono un'immagine"u8.ToArray());

        await Sweep().RunBatchAsync(batchSize: 10, Ct);
        _reads.Clear();
        await Sweep().RunBatchAsync(batchSize: 10, Ct);

        var row = await RowAsync(game);
        row.TintAuto.Should().Be(GameTint.Terracotta);
        row.TintSourceKey.Should().NotBeNull();
        _reads.Should().BeEmpty("un'immagine cattiva non si ritenta a ogni giro");
    }

    [Fact]
    public async Task A_game_without_covers_is_the_house_tint_without_reading_storage()
    {
        var game = await SeedGameAsync();

        await Sweep().RunBatchAsync(batchSize: 10, Ct);

        var row = await RowAsync(game);
        row.TintAuto.Should().Be(GameTint.Terracotta);
        row.TintSourceKey.Should().Be(string.Empty, "calcolata, senza copertine: diversa da NULL, mai calcolata");
        _reads.Should().BeEmpty();
    }

    [Fact]
    public async Task A_storage_failure_writes_nothing_and_does_not_stop_the_batch()
    {
        var broken = await SeedGameAsync(pdfKey: "pdf-covers/guasto");
        var fine = await SeedGameAsync(pdfKey: "pdf-covers/verde");
        _failing.Add(CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/guasto"));
        Store(CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/verde"), Png("#6fa35b"));

        var updated = await Sweep().RunBatchAsync(batchSize: 10, Ct);

        updated.Should().Be(1);
        var brokenRow = await RowAsync(broken);
        brokenRow.TintAuto.Should().BeNull("si ritenta al giro dopo");
        brokenRow.TintSourceKey.Should().BeNull();
        (await RowAsync(fine)).TintAuto.Should().Be(GameTint.Bosco);
    }

    [Fact]
    public async Task The_batch_size_is_respected()
    {
        for (var i = 0; i < 3; i++)
        {
            await SeedGameAsync();
        }

        (await Sweep().RunBatchAsync(batchSize: 2, Ct)).Should().Be(2);
        (await Sweep().RunBatchAsync(batchSize: 2, Ct)).Should().Be(1);
        (await Sweep().RunBatchAsync(batchSize: 2, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task The_admin_choice_is_left_alone()
    {
        var game = await SeedGameAsync(pdfKey: "pdf-covers/verde", tintOverride: GameTint.Sabbia);
        Store(CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/verde"), Png("#6fa35b"));

        await Sweep().RunBatchAsync(batchSize: 10, Ct);

        var row = await RowAsync(game);
        row.TintOverride.Should().Be(GameTint.Sabbia);
        row.TintAuto.Should().Be(GameTint.Bosco);
    }

    [Fact]
    public async Task Games_that_keep_failing_do_not_starve_the_rest_of_the_catalog()
    {
        // Revisione di #5305: chi fallisce resta «da calcolare» e in testa all'ordine. Con un lotto pieno
        // di giochi che falliscono, i giochi dopo non venivano mai raggiunti.
        var first = await SeedGameAsync(pdfKey: "pdf-covers/guasto-1", id: Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var second = await SeedGameAsync(pdfKey: "pdf-covers/guasto-2", id: Guid.Parse("00000000-0000-0000-0000-000000000002"));
        var fine = await SeedGameAsync(pdfKey: "pdf-covers/verde", id: Guid.Parse("00000000-0000-0000-0000-000000000003"));
        _failing.Add(CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/guasto-1"));
        _failing.Add(CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/guasto-2"));
        Store(CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/verde"), Png("#6fa35b"));

        var updated = await Sweep().RunBatchAsync(batchSize: 2, Ct);

        updated.Should().Be(1);
        (await RowAsync(fine)).TintAuto.Should().Be(GameTint.Bosco);
        (await RowAsync(first)).TintSourceKey.Should().BeNull();
        (await RowAsync(second)).TintSourceKey.Should().BeNull();
    }

    [Fact]
    public async Task A_run_stops_reading_after_twice_the_batch_of_attempts()
    {
        for (var i = 1; i <= 5; i++)
        {
            var key = $"pdf-covers/guasto-{i}";
            await SeedGameAsync(pdfKey: key);
            _failing.Add(CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, key));
        }

        await Sweep().RunBatchAsync(batchSize: 2, Ct);

        _reads.Should().HaveCount(4, "un giro non martella lo storage giù: al massimo il doppio del lotto");
    }

    [Fact]
    public async Task A_storage_that_cannot_read_raw_keys_stamps_no_cover()
    {
        // Revisione di #5305: con lo storage locale la lettura per chiave non esiste. Prima ogni gioco
        // veniva registrato in Terracotta con la sua firma, e non si ricalcolava più nemmeno passando a S3.
        var withCover = await SeedGameAsync(pdfKey: "pdf-covers/verde");
        var alsoWithCover = await SeedGameAsync(pdfKey: "pdf-covers/blu");
        var withoutCover = await SeedGameAsync();
        _rawKeysUnsupported = true;

        var updated = await Sweep().RunBatchAsync(batchSize: 10, Ct);

        updated.Should().Be(1, "solo il gioco senza copertine, che non legge niente");
        (await RowAsync(withCover)).TintSourceKey.Should().BeNull();
        (await RowAsync(alsoWithCover)).TintSourceKey.Should().BeNull();
        (await RowAsync(withoutCover)).TintAuto.Should().Be(GameTint.Terracotta);
        _reads.Should().HaveCount(1, "dopo il primo «non supportato» il giro non ci riprova");
    }

    [Fact]
    public async Task A_new_manual_cover_under_the_same_key_is_recomputed()
    {
        // Revisione di #5305: la copertina manuale ha una chiave fissa per gioco; la firma con le sole
        // chiavi non vedeva un'immagine nuova. La data dell'attestazione cambia a ogni copertina.
        var game = await SeedGameAsync(manualKey: "covers/manual/g/cover", manualAttestedAt: new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        await PinCardToAsync(game, CoverAssignmentSource.Manual);
        var physical = CoverKeyBuilder.PhysicalKeyFor(CoverKind.Manual, "covers/manual/g/cover");
        Store(physical, Png("#6fa35b"));
        await Sweep().RunBatchAsync(batchSize: 10, Ct);
        (await RowAsync(game)).TintAuto.Should().Be(GameTint.Bosco);

        Store(physical, Png("#2f6fd0"));
        await _db!.SharedGames.Where(g => g.Id == game)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.ManualCoverAttestedAt, new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc)), Ct);

        var updated = await Sweep().RunBatchAsync(batchSize: 10, Ct);

        updated.Should().Be(1);
        (await RowAsync(game)).TintAuto.Should().Be(GameTint.Notte);
    }

    [Fact]
    public async Task A_new_wikidata_image_under_the_same_key_is_recomputed()
    {
        var game = await SeedGameAsync(wikidataKey: "covers/g/cover", wikidataSourceUrl: "https://commons.example/a.jpg");
        var physical = CoverKeyBuilder.PhysicalKeyFor(CoverKind.Wikidata, "covers/g/cover");
        Store(physical, Png("#6fa35b"));
        await Sweep().RunBatchAsync(batchSize: 10, Ct);

        Store(physical, Png("#2f6fd0"));
        await _db!.SharedGames.Where(g => g.Id == game)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.WikidataCoverSourceUrl, "https://commons.example/b.jpg"), Ct);

        var updated = await Sweep().RunBatchAsync(batchSize: 10, Ct);

        updated.Should().Be(1);
        (await RowAsync(game)).TintAuto.Should().Be(GameTint.Notte);
    }

    [Fact]
    public async Task A_version_of_a_source_that_is_not_a_candidate_does_not_trigger_a_recompute()
    {
        // La copertina manuale non fissata sulla card non è fra le candidate: cambiarla non costa letture.
        var game = await SeedGameAsync(pdfKey: "pdf-covers/verde", manualKey: "covers/manual/g/cover", manualAttestedAt: new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        Store(CoverKeyBuilder.PhysicalKeyFor(CoverKind.Pdf, "pdf-covers/verde"), Png("#6fa35b"));
        await Sweep().RunBatchAsync(batchSize: 10, Ct);
        _reads.Clear();

        await _db!.SharedGames.Where(g => g.Id == game)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.ManualCoverAttestedAt, new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc)), Ct);

        (await Sweep().RunBatchAsync(batchSize: 10, Ct)).Should().Be(0);
        _reads.Should().BeEmpty();
    }

    private async Task PinCardToAsync(Guid game, CoverAssignmentSource source)
    {
        _db!.GameCoverAssignments.Add(new GameCoverAssignmentEntity
        {
            Id = Guid.NewGuid(),
            SharedGameId = game,
            Context = CoverContext.Card,
            Source = source,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = _admin,
        });
        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();
    }

    private void Store(string key, byte[] bytes) => _stored[key] = bytes;

    private static byte[] Png(string hex)
    {
        using var image = new MagickImage(new MagickColor(hex), 120, 180);
        return image.ToByteArray(MagickFormat.Png);
    }

    private async Task<Guid> SeedGameAsync(
        string? pdfKey = null,
        string? wikidataKey = null,
        GameTint? tintOverride = null,
        Guid? id = null,
        string? manualKey = null,
        DateTime? manualAttestedAt = null,
        string? wikidataSourceUrl = null)
    {
        var gameId = id ?? Guid.NewGuid();
        _db!.SharedGames.Add(new SharedGameEntity
        {
            Id = gameId,
            Title = $"Gioco {gameId:N}",
            Description = "desc",
            Status = (int)GameStatus.Published,
            CreatedBy = _admin,
            CreatedAt = DateTime.UtcNow,
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            PdfCoverR2Key = pdfKey,
            WikidataCoverR2Key = wikidataKey,
            WikidataCoverSourceUrl = wikidataSourceUrl,
            ManualCoverR2Key = manualKey,
            ManualCoverAttestedAt = manualAttestedAt,
            TintOverride = tintOverride,
        });
        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();
        return gameId;
    }

    private Task<SharedGameEntity> RowAsync(Guid id) =>
        _db!.SharedGames.AsNoTracking().SingleAsync(g => g.Id == id, Ct);
}
