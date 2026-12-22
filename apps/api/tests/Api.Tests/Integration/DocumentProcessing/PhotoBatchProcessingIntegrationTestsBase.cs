using System.Collections.Concurrent;
using System.Text;
using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.DocumentProcessing.Application.Services;
using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.DocumentProcessing.Domain.ValueObjects;
using Api.BoundedContexts.DocumentProcessing.Infrastructure.Persistence;
using Api.BoundedContexts.DocumentProcessing.Infrastructure.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Services;
using Api.Services.Pdf;
using Api.Tests.Infrastructure;
using FluentAssertions;
using FluentAssertions.Execution;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Api.Tests.Integration.DocumentProcessing;

/// <summary>
/// #5543 su Postgres vero, una volta per ciascuno storage: un lotto di foto caricato con
/// <see cref="UploadPhotoBatchCommand"/> e fatto girare dal processore in background, per la stessa
/// strada della produzione (comando di accodamento, scope nuovo, <see cref="IPhotoBatchProcessor"/>).
/// </summary>
/// <remarks>
/// <para>
/// Il difetto: il caricamento salvava ogni pagina come <c>{fileId casuale}_photo-batch-…jpg</c> e
/// ignorava il <c>FileId</c> restituito; il processore rileggeva passando come <c>fileId</c> il nome
/// del file, che lo storage cerca come prefisso <c>{fileId}_*</c> e che
/// <c>PathSecurity.ValidateIdentifier</c> rifiuta per il punto. Ogni pagina veniva saltata.
/// </para>
/// <para>
/// L'OCR è un doppio, perché è un servizio HTTP esterno. Ricava il testo dai byte che riceve, così
/// il testo di ogni pagina dimostra quale foto ha letto il processore. Il testo di un lotto resta in
/// <c>photo_batch_pages</c>: non va nella KB (#5543).
/// </para>
/// </remarks>
public abstract class PhotoBatchProcessingIntegrationTestsBase : IAsyncLifetime
{
    protected static readonly Guid TestUserId = new("A0000000-0000-0000-0000-000000005543");
    protected static readonly Guid TestGameId = new("B0000000-0000-0000-0000-000000005543");

    private static readonly string[] PageTexts =
    [
        "Paragrafo 1. Il cavaliere entra nella foresta.",
        "Paragrafo 2. Una voce chiama dal pozzo.",
        "Paragrafo 3. La porta del castello è chiusa.",
    ];

    private readonly SharedTestcontainersFixture _fixture;
    private readonly CapturingBackgroundTaskService _background = new();
    private readonly TextFromBytesOcr _ocr = new();
    private readonly ErrorLogCapture _errors = new();
    private string _databaseName = string.Empty;
    private ServiceProvider? _provider;
    private int _errorsBeforeTheTest;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected PhotoBatchProcessingIntegrationTestsBase(SharedTestcontainersFixture fixture) => _fixture = fixture;

    /// <summary>Lo storage sotto test; <c>null</c> se non è partito (vedi <see cref="RequireStorage"/>).</summary>
    private protected IBlobStorageService? Storage { get; set; }

    /// <summary>Breve: entra nel nome del database di test, che Postgres tronca oltre i 63 byte.</summary>
    protected abstract string StorageName { get; }

    protected abstract Task StartStorageAsync();

    protected abstract ValueTask DisposeStorageAsync();

    /// <summary>Fa fallire il test se lo storage non è partito: per un servizio L1 non si salta.</summary>
    protected abstract void RequireStorage();

    public async ValueTask InitializeAsync()
    {
        await StartStorageAsync();

        _databaseName = $"test_photobatch_{StorageName}_{Guid.NewGuid():N}";
        var connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);

        var services = IntegrationServiceCollectionBuilder.CreateBase(connectionString);
        services.AddLogging(builder => builder.AddProvider(_errors));
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["PhotoBatch:MaxParallelism"] = "4" })
            .Build());
        services.AddScoped<IPhotoBatchUploadRepository, PhotoBatchUploadRepository>();
        services.AddSingleton<IBackgroundTaskService>(_background);
        services.AddSingleton<IPhotoPreprocessor>(_ocr);
        services.AddSingleton<IParagraphNumberExtractor, RegexParagraphNumberExtractor>();
        services.AddScoped<IPhotoBatchProcessor, PhotoBatchProcessor>();
        if (Storage is not null)
        {
            services.AddSingleton(Storage);
        }

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        await TestMigrationHelper.MigrateWithRetryAsync(db, Ct);
        // photo_batch_uploads.user_id ha la chiave esterna verso users (#5369): senza l'utente il
        // caricamento fallirebbe al primo salvataggio, prima di arrivare allo storage.
        db.Set<UserEntity>().Add(new UserEntity
        {
            Id = TestUserId,
            Email = "photo-batch-5543@meepleai.test",
            PasswordHash = "x",
            DisplayName = "Photo batch #5543",
        });
        await db.SaveChangesAsync(Ct);
        // La migrazione registra come errore la lettura di __EFMigrationsHistory che non esiste ancora: non è del test.
        _errorsBeforeTheTest = _errors.Entries.Count;
    }

    public async ValueTask DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }

        if (!string.IsNullOrEmpty(_databaseName))
        {
            try
            {
                await _fixture.DropIsolatedDatabaseAsync(_databaseName);
            }
            catch
            {
                // L'isolamento c'è già: il database è uno per test.
            }
        }

        await DisposeStorageAsync();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task UploadedBatch_IsReadPageByPage_AndCompletes()
    {
        RequireStorage();
        var photos = PageTexts.Select(t => Encoding.UTF8.GetBytes(t)).ToArray();

        var result = await UploadAsync(photos);
        _background.Count.Should().Be(1, "il caricamento accoda il lotto per il processore");
        await _background.RunAllAsync(Ct);

        var (batch, pages) = await ReadBatchAsync(result.BatchId);
        var errors = string.Join(Environment.NewLine, _errors.Entries.Skip(_errorsBeforeTheTest));
        using (new AssertionScope())
        {
            _ocr.Received.Should().BeEquivalentTo(PageTexts,
                "il processore deve rileggere dallo storage ogni pagina salvata dal caricamento. Errori nei log: {0}", errors);
            batch.Status.Should().Be(PhotoBatchStatus.Completed, "errori nei log: {0}", errors);
            batch.IndexedPages.Should().Be(PageTexts.Length);
            pages.Select(p => p.PageNumber).Should().Equal(1, 2, 3);
            pages.Select(p => p.ExtractedText).Should().Equal(PageTexts,
                "la pagina N porta il testo della foto N: il processore ha letto il file giusto per ciascuna");
            pages.Should().OnlyContain(p => !string.IsNullOrWhiteSpace(p.StorageFileId),
                "il FileId dello storage è ciò con cui la pagina si rilegge");
            errors.Should().BeEmpty();
        }
    }

    // Un lotto caricato prima di #5543 non ha righe di pagina: il caricamento perdeva i FileId, e le pagine
    // del processore non venivano scritte. Al rilancio il lotto finisce Failed, e lo stato si salva.
    [Fact]
    public async Task BatchUploadedWithoutTheFileIds_EndsFailed_WhenProcessedAgain()
    {
        RequireStorage();
        var legacy = PhotoBatchUpload.Create(TestUserId, TestGameId, "it", totalPages: 2);
        using (var scope = _provider!.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            db.PhotoBatchUploads.Add(legacy);
            await db.SaveChangesAsync(Ct);
        }

        using (var scope = _provider!.CreateScope())
        {
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            await mediator.Send(new EnqueuePhotoBatchProcessingCommand(legacy.Id), Ct);
        }

        await _background.RunAllAsync(Ct);

        var (batch, pages) = await ReadBatchAsync(legacy.Id);
        batch.Status.Should().Be(PhotoBatchStatus.Failed,
            "errori nei log: {0}", string.Join(Environment.NewLine, _errors.Entries.Skip(_errorsBeforeTheTest)));
        batch.FailureReason.Should().Be(PhotoBatchProcessor.PagesWithoutStorageFileIdReason);
        pages.Should().BeEmpty();
        _ocr.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task StoredPage_IsRetrievableWithTheFileIdTheUploadSaved_UnderTheUnchangedName()
    {
        RequireStorage();
        var photo = Encoding.UTF8.GetBytes(PageTexts[0]);

        var result = await UploadAsync([photo]);

        var (_, pages) = await ReadBatchAsync(result.BatchId);
        pages.Should().ContainSingle();
        var page = pages[0];
        // #5515 cancella i file dei lotti per nome insieme all'account: il nome sullo storage resta
        // quello di prima, e il FileId è solo il modo di ritrovarlo.
        page.BlobKey.Should().Be($"photo-batch-{result.BatchId}-page-000.jpg");
        await using var stored = await Storage!.RetrieveAsync(page.StorageFileId!, BlobCategory.PhotoBatch, TestGameId.ToString(), Ct);
        stored.Should().NotBeNull("il FileId salvato è quello che lo storage ha restituito");
        (await ReadAllAsync(stored!)).Should().Equal(photo);
    }

    private async Task<UploadPhotoBatchResult> UploadAsync(byte[][] photos)
    {
        using var scope = _provider!.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        return await mediator.Send(
            new UploadPhotoBatchCommand(
                TestUserId,
                TestGameId,
                "it",
                photos.Select((bytes, i) => new PhotoUploadDto($"pagina_{i + 1}.jpg", Convert.ToBase64String(bytes))).ToArray()),
            Ct);
    }

    private async Task<(PhotoBatchUpload Batch, IReadOnlyList<PhotoBatchPage> Pages)> ReadBatchAsync(Guid batchId)
    {
        using var scope = _provider!.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var batch = await db.PhotoBatchUploads.AsNoTracking().SingleAsync(b => b.Id == batchId, Ct);
        var pages = await db.PhotoBatchPages.AsNoTracking()
            .Where(p => p.PhotoBatchUploadId == batchId)
            .OrderBy(p => p.PageNumber)
            .ToListAsync(Ct);
        return (batch, pages);
    }

    private static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    /// <summary>
    /// Trattiene i compiti che il comando di accodamento passa al servizio in background, e li esegue
    /// quando il test lo chiede: il compito è lo stesso della produzione, scope nuovo compreso.
    /// </summary>
    private sealed class CapturingBackgroundTaskService : IBackgroundTaskService
    {
        private readonly ConcurrentQueue<Func<CancellationToken, Task>> _tasks = new();

        public int Count => _tasks.Count;

        public void Execute(Func<Task> task) => _tasks.Enqueue(_ => task());

        public void ExecuteWithCancellation(string taskId, Func<CancellationToken, Task> taskFactory) => _tasks.Enqueue(taskFactory);

        public bool CancelTask(string taskId) => false;

        public async Task RunAllAsync(CancellationToken ct)
        {
            while (_tasks.TryDequeue(out var task))
            {
                await task(ct);
            }
        }
    }

    /// <summary>
    /// L'OCR finto: il testo estratto sono i byte dell'immagine letti come UTF-8. Ricorda cosa ha letto.
    /// </summary>
    private sealed class TextFromBytesOcr : IPhotoPreprocessor
    {
        private readonly ConcurrentQueue<string> _received = new();

        public IReadOnlyCollection<string> Received => _received;

        public Task<PhotoPreprocessResult> PreprocessAsync(byte[] imageData, CancellationToken ct = default)
        {
            var text = Encoding.UTF8.GetString(imageData);
            _received.Enqueue(text);
            return Task.FromResult(new PhotoPreprocessResult(
                ProcessedImage: imageData,
                ExtractedText: text,
                ConfidenceScore: 0.92,
                DetectedOrientation: PageOrientation.Portrait,
                IsBlankPage: false,
                Warnings: []));
        }
    }
}
