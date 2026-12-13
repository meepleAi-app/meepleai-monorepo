using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.SharedKernel.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.DocumentProcessing.Application.DTOs;
using Api.BoundedContexts.DocumentProcessing.Application.Queries;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.DocumentProcessing.Domain.Services;
using Api.BoundedContexts.DocumentProcessing.Infrastructure.External;
using Api.BoundedContexts.DocumentProcessing.Infrastructure.Persistence;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetKbChunks;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Chunking;
using Api.BoundedContexts.KnowledgeBase.Domain.Events;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.Configuration;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Services;
using Microsoft.Extensions.Options;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Npgsql;
using Xunit;
using AuthRole = Api.SharedKernel.Domain.ValueObjects.Role;

namespace Api.Tests.Integration.DocumentProcessing;

/// <summary>
/// Uses SharedTestcontainersFixture for optimized performance and Docker hijack prevention (Issue #2031).
/// Comprehensive integration tests for PDF indexing workflow (Issue #1690).
/// Tests the complete indexing pipeline using SharedTestcontainersFixture and pgvector container.
/// Uses SharedTestcontainersFixture for PostgreSQL (Docker hijack prevention, Issue #2031).
///
/// Test Categories:
/// 1. Happy Path: Index valid PDF with all steps
/// 2. Text Extraction: Index with text extraction completion check
/// 3. Vector Generation: Index with embedding generation
/// 4. pgvector Storage: Index with pgvector persistence
/// 5. Large PDF: Index large PDF with chunking
/// 6. Failure Recovery: Index with failure scenarios
/// 7. Re-indexing: Re-index existing PDF
///
/// Infrastructure: SharedTestcontainersFixture (PostgreSQL) + pgvector (individual container)
/// Coverage Target: ≥90% for IndexPdfCommandHandler
/// Execution Time Target: <20s
/// </summary>
[Collection("Integration-GroupA")]
[Trait("Issue", "2031")]
[Trait("Category", TestCategories.Integration)]
public sealed class IndexPdfIntegrationTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private string _isolatedDbConnectionString = string.Empty;
    private string _databaseName = string.Empty;
    private MeepleAiDbContext? _dbContext;
    private IServiceProvider? _serviceProvider;

    private static CancellationToken TestCancellationToken => TestContext.Current.CancellationToken;

    private static IOptions<IndexingSettings> CreateIndexingSettings()
    {
        var settings = new IndexingSettings { EmbeddingBatchSize = 100 };
        var optionsMock = new Mock<IOptions<IndexingSettings>>();
        optionsMock.Setup(x => x.Value).Returns(settings);
        return optionsMock.Object;
    }

    public IndexPdfIntegrationTests(SharedTestcontainersFixture fixture)
    {
        _fixture = fixture;
    }

    public async ValueTask InitializeAsync()
    {
        // Issue #2031: Migrated PostgreSQL to SharedTestcontainersFixture for Docker hijack prevention
        _databaseName = $"test_indexpdf_{Guid.NewGuid():N}";
        _isolatedDbConnectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);

        // Setup services
        var services = IntegrationServiceCollectionBuilder.CreateBase(_isolatedDbConnectionString);

        // Register repositories
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IPdfDocumentRepository, PdfDocumentRepository>();

        // Register the handler explicitly for test access
        services.AddScoped<IndexPdfCommandHandler>();

        // Register mock services
        RegisterMockServices(services);

        _serviceProvider = services.BuildServiceProvider();
        _dbContext = _serviceProvider.GetRequiredService<MeepleAiDbContext>();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await _dbContext.Database.MigrateAsync(TestCancellationToken);
                break;
            }
            catch (NpgsqlException) when (attempt < 2)
            {
                await Task.Delay(TestConstants.Timing.RetryDelay, TestCancellationToken);
            }
        }

        // Seed test data
        await SeedTestDataAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_dbContext != null)
            await _dbContext.DisposeAsync();

        if (_serviceProvider is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync();
        else
            (_serviceProvider as IDisposable)?.Dispose();

        // Issue #2031: Use SharedTestcontainersFixture for PostgreSQL cleanup
        if (!string.IsNullOrEmpty(_databaseName))
        {
            try
            {
                await _fixture.DropIsolatedDatabaseAsync(_databaseName);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }
    }

    private void RegisterMockServices(IServiceCollection services)
    {
        // Issue #3281: IndexPdfCommandHandler no longer calls ITextChunkingService directly —
        // it chunks via HeadingAwareChunker.BuildAsync(IAdvancedChunkingService). Register the
        // REAL chunking stack (not a mock) so ChunkCount assertions reflect genuine chunker
        // output proportional to input size (relative thresholds like "> 10"/"> 100" rely on
        // this). ITextChunkingService is still needed as AdvancedChunkingService's own
        // sentence-splitting dependency.
        services.AddSingleton<ITextChunkingService, TextChunkingService>();
        services.AddScoped<ChunkingStrategySelector>();
        services.AddScoped<IAdvancedChunkingService, AdvancedChunkingService>();

        // ISemanticResponseCache: only exercised for the post-index InvalidateGameAsync
        // cache-bust call; not asserted by these tests, so a bare mock is sufficient.
        services.AddScoped<ISemanticResponseCache>(_ => Mock.Of<ISemanticResponseCache>());

        // IPdfIndexingPipeline (#2244/#2242): centralised VectorDocument processing->completed
        // write path. Real implementation so the "completed" transition actually happens
        // (asserted via vectorDoc.IndexingStatus) and VectorDocumentIndexedEvent is published.
        services.AddScoped<IPdfIndexingPipeline, PdfIndexingPipeline>();

        // #4244: MediatR consegna l'evento a ogni gestore registrato; questo lo mette da parte,
        // così un test può leggere quale gioco è stato annunciato.
        services.AddSingleton<IndexedEventRecorder>();
        services.AddSingleton<MediatR.INotificationHandler<VectorDocumentIndexedEvent>>(
            sp => sp.GetRequiredService<IndexedEventRecorder>());

        // VectorDocumentIndexedEvent (published by PdfIndexingPipeline.IndexAsync on every
        // successful index) fans out to 2 notification handlers:
        //  - VectorDocumentIndexedForKbFlagHandler needs ICacheInvalidationRetryPolicy.
        //  - VectorDocumentIndexedEventHandler needs IVectorDocumentRepository; a bare
        //    unconfigured mock returns null from GetByIdAsync, which makes the handler
        //    short-circuit before it publishes the downstream VectorDocumentReadyIntegrationEvent
        //    (5 further handlers spanning UserNotifications/GameManagement/Administration) —
        //    deliberately avoids wiring that whole cascade for these tests.
        services.AddScoped<Api.Services.ICacheInvalidationRetryPolicy>(_ => new PassthroughRetryPolicy());
        services.AddScoped(_ =>
            Mock.Of<Api.BoundedContexts.KnowledgeBase.Domain.Repositories.IVectorDocumentRepository>());

        // Mock Embedding service (returns mock embeddings). Dimensions MUST match the real
        // pgvector schema's vector(768) column (PgVectorEmbeddingEntityConfiguration.cs) —
        // a mismatched dimension fails at INSERT time with a Postgres error ("expected 768
        // dimensions, not N"), surfacing as an opaque DbUpdateException/UnexpectedError from
        // IndexPdfCommandHandler's top-level catch. This was the stale-file drift (previously
        // 384) that made every real-Postgres indexing scenario in this class fail.
        var embeddingMock = new Mock<IEmbeddingService>();
        embeddingMock.Setup(e => e.GetEmbeddingDimensions()).Returns(768);
        embeddingMock.Setup(e => e.GetModelName()).Returns("test-embedding-model");
        embeddingMock.Setup(e => e.GenerateEmbeddingsAsync(It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((List<string> texts, CancellationToken ct) =>
            {
                var embeddings = texts.Select(_ =>
                {
                    // Generate deterministic 768-dimensional embeddings for testing
                    return Enumerable.Range(0, 768).Select(i => (float)(i * 0.001)).ToArray();
                }).ToList();

                return new EmbeddingResult
                {
                    Success = true,
                    Embeddings = embeddings,
                    ErrorMessage = null
                };
            });
        services.AddSingleton<IEmbeddingService>(embeddingMock.Object);

        // ISSUE-3197: Register IndexingSettings for batch processing configuration
        var indexingSettings = new IndexingSettings { EmbeddingBatchSize = 100 };
        services.AddSingleton(Options.Create(indexingSettings));
    }

    private async Task SeedTestDataAsync()
    {
        // Seed user
        var userId = Guid.NewGuid();
        var user = new UserEntity
        {
            Id = userId,
            Email = "test@meepleai.dev",
            DisplayName = "TestUser",
            Role = "Editor",
            Tier = "Free",
            CreatedAt = DateTime.UtcNow
        };
        _dbContext!.Users.Add(user);

        // Seed game
        var gameId = Guid.NewGuid();
        var game = new SharedGameEntity
        {
            Id = gameId,
            Title = "Test Game for Indexing",
            YearPublished = 2024,
            MinPlayers = 2,
            MaxPlayers = 4,
            PlayingTimeMinutes = 60,
                        CreatedAt = DateTime.UtcNow
        };
        _dbContext.SharedGames.Add(game);

        await _dbContext.SaveChangesAsync(TestCancellationToken);

        // Issue #3866: production starts every request with an empty change tracker. Leaving the
        // seed tracked here means the code under test — which reads with the production NoTracking
        // default and then attaches what it read — gets a SECOND instance of the same row and
        // throws an identity conflict that no real scope can produce.
        _dbContext.ChangeTracker.Clear();
    }

    private async Task<Guid> CreateTestPdfAsync(
        string name = "Test.pdf",
        string? extractedText = "This is test extracted text.\n\nIt has multiple paragraphs.\n\nEach paragraph will become a chunk during indexing.",
        string status = "completed",
        bool withVectorDoc = false,
        int pageCount = 10)
    {
        var gameId = (await _dbContext!.SharedGames.FirstAsync()).Id;
        var userId = (await _dbContext.Users.FirstAsync()).Id;

        var pdfDoc = new PdfDocumentEntity
        {
            Id = Guid.NewGuid(),
            SharedGameId = gameId,
            UploadedByUserId = userId,
            FileName = name,
            FilePath = $"/test/{name}",
            FileSizeBytes = 1024,
            UploadedAt = DateTime.UtcNow,
            PageCount = pageCount,
            // Note: the default value lives on the parameter (not via `?? fallback` in the
            // initializer) so callers can pass extractedText: null and actually get a null
            // ExtractedText — previously `extractedText ?? "default text"` silently replaced
            // an explicit null with the default, defeating IndexPdfWithoutExtractedText_
            // ReturnsTextExtractionRequired (issue #3281 stale-file drift).
            //
            // status != "completed" (e.g. "pending"/"processing") forces ExtractedText to null
            // regardless of what the caller passed: IndexPdfCommandHandler's current validation
            // (ValidateAndPreparePdfForIndexingAsync) determines "extraction not done" purely by
            // ExtractedText being empty — it does not read a separate status/ProcessingState
            // field (that check predates the 7-state PdfProcessingState model, issue #4215).
            // Mirroring that here keeps IndexPdfWithIncompleteProcessing_ReturnsTextExtractionRequired's
            // "processing" scenario meaningful against the current handler.
            ExtractedText = string.Equals(status, "completed", StringComparison.Ordinal) ? extractedText : null
        };

        _dbContext.PdfDocuments.Add(pdfDoc);

        if (withVectorDoc)
        {
            var indexedAt = DateTime.UtcNow;
            var vectorDoc = new VectorDocumentEntity
            {
                Id = Guid.NewGuid(),
                PdfDocumentId = pdfDoc.Id,
                GameId = gameId,
                ChunkCount = 5,
                TotalCharacters = pdfDoc.ExtractedText?.Length ?? 0,
                IndexedAt = indexedAt,
                FirstIndexedAt = indexedAt, // #5324: indexed once so far
                IndexingStatus = "completed",
                EmbeddingModel = "test-model",
                EmbeddingDimensions = 768
            };
            _dbContext.Set<VectorDocumentEntity>().Add(vectorDoc);
        }

        await _dbContext.SaveChangesAsync(TestCancellationToken);
        return pdfDoc.Id;
    }

    private async Task ResetDatabaseAsync()
    {
        // Clear all data
        _dbContext!.Set<VectorDocumentEntity>().RemoveRange(_dbContext.Set<VectorDocumentEntity>());
        _dbContext.PdfDocuments.RemoveRange(_dbContext.PdfDocuments);
        _dbContext.SharedGames.RemoveRange(_dbContext.SharedGames);
        _dbContext.Users.RemoveRange(_dbContext.Users);
        await _dbContext.SaveChangesAsync(TestCancellationToken);

        // Re-seed base data
        await SeedTestDataAsync();
    }
    [Fact]
    public async Task IndexValidPdf_WithExtractedText_Success()
    {
        // Arrange
        await ResetDatabaseAsync();
        var text = "Game setup instructions.\n\nPlace components on board.\n\nEach player takes 5 cards.";
        var pdfId = await CreateTestPdfAsync("ValidPdf.pdf", text, "completed", withVectorDoc: false);
        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();
        var command = new IndexPdfCommand(pdfId.ToString());

        // Act
        var result = await handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Success.Should().BeTrue();
        result.ChunkCount.Should().BeGreaterThan(0);
        result.ErrorMessage.Should().BeNull();

        // Verify vector document created
        var vectorDoc = await _dbContext!.Set<VectorDocumentEntity>()
            .FirstOrDefaultAsync(v => v.PdfDocumentId == pdfId, TestCancellationToken);
        vectorDoc.Should().NotBeNull();
        vectorDoc!.IndexingStatus.Should().Be("completed");
        vectorDoc.ChunkCount.Should().BeGreaterThan(0);
    }

    /// <summary>
    /// #5289: un reindex rimetteva nelle risposte un PDF che un admin, o il suo autore, aveva tolto dalla ricerca: l'indice
    /// forzava <c>IsActiveForRag</c> a vero, scavalcando la guardia del comando.
    /// </summary>
    [Fact]
    public async Task IndexPdf_OfAPdfTakenOutOfTheSearch_LeavesItOut()
    {
        await ResetDatabaseAsync();
        var text = "Game setup instructions.\n\nPlace components on board.\n\nEach player takes 5 cards.";
        var pdfId = await CreateTestPdfAsync("TakenOut.pdf", text, "completed", withVectorDoc: false);
        await _dbContext!.PdfDocuments
            .Where(p => p.Id == pdfId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActiveForRag, false), TestCancellationToken);
        // The row was written around the tracker: the entity it holds is stale (IsActiveForRag, xmin).
        _dbContext.ChangeTracker.Clear();
        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();

        var result = await handler.Handle(new IndexPdfCommand(pdfId.ToString()), TestCancellationToken);

        result.Success.Should().BeTrue(result.ErrorMessage);
        (await _dbContext.PdfDocuments.AsNoTracking().Where(p => p.Id == pdfId).Select(p => p.IsActiveForRag)
            .SingleAsync(TestCancellationToken)).Should().BeFalse();
    }

    /// <summary>
    /// #4782: un documento PIATTO (testo senza elementi strutturati e senza mappa delle pagine) di più pagine non ha una
    /// pagina per i suoi passaggi. Prima li salvava tutti a pagina 1, e «p. 1» usciva per qualunque domanda. Ora
    /// <c>text_chunks.PageNumber</c> è NULL (non 0: il contratto di #4827), mentre le righe vettoriali, che non
    /// hanno «ignota», restano a 1 come sono sempre state.
    /// </summary>
    [Fact]
    public async Task IndexPdf_OfAFlatDocumentOfManyPagesWithNoPageMap_StoresNoPage_AndTheVectorRowsStayOnPageOne()
    {
        await ResetDatabaseAsync();
        var text = "Game setup instructions.\n\nPlace components on board.\n\nEach player takes 5 cards.";
        var pdfId = await CreateTestPdfAsync("FlatManyPages.pdf", text, "completed", withVectorDoc: false, pageCount: 12);
        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();

        var result = await handler.Handle(new IndexPdfCommand(pdfId.ToString()), TestCancellationToken);

        result.Success.Should().BeTrue();
        var pages = await _dbContext!.TextChunks
            .AsNoTracking()
            .Where(c => c.PdfDocumentId == pdfId)
            .Select(c => c.PageNumber)
            .ToListAsync(TestCancellationToken);
        pages.Should().NotBeEmpty();
        pages.Should().OnlyContain(p => p == null, "nobody measured the page of a flat document of twelve pages");

        var vectorDoc = await _dbContext.Set<VectorDocumentEntity>()
            .AsNoTracking()
            .FirstAsync(v => v.PdfDocumentId == pdfId, TestCancellationToken);
        var vectorPages = await _dbContext.PgVectorEmbeddings
            .AsNoTracking()
            .Where(e => e.VectorDocumentId == vectorDoc.Id)
            .Select(e => e.PageNumber)
            .ToListAsync(TestCancellationToken);
        vectorPages.Should().NotBeEmpty();
        vectorPages.Should().OnlyContain(p => p == 1, "the vector rows cannot say «unknown»: they are clamped to 1");
    }

    [Fact]
    public async Task IndexPdf_OfAFlatDocumentOfOnePage_StoresPageOne_BecauseThereIsNoOtherPage()
    {
        await ResetDatabaseAsync();
        var text = "Game setup instructions.\n\nPlace components on board.\n\nEach player takes 5 cards.";
        var pdfId = await CreateTestPdfAsync("FlatOnePage.pdf", text, "completed", withVectorDoc: false, pageCount: 1);
        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();

        var result = await handler.Handle(new IndexPdfCommand(pdfId.ToString()), TestCancellationToken);

        result.Success.Should().BeTrue();
        var pages = await _dbContext!.TextChunks
            .AsNoTracking()
            .Where(c => c.PdfDocumentId == pdfId)
            .Select(c => c.PageNumber)
            .ToListAsync(TestCancellationToken);
        pages.Should().NotBeEmpty();
        pages.Should().OnlyContain(p => p == 1);
    }

    /// <summary>
    /// Issue #4244, il primo «rosso prima». Il PDF di un gioco PRIVATO si indicizza come quello di un
    /// gioco del catalogo: i passaggi finiscono in <c>text_chunks</c> e il documento vettoriale è
    /// completo. Su Postgres, perché il difetto è una chiave esterna: <c>text_chunks.GameId</c> punta
    /// a <c>shared_games</c>, e il provider in memoria non applica chiavi esterne.
    /// </summary>
    [Fact]
    public async Task IndexPdfOfAPrivateGame_Success()
    {
        // Arrange
        await ResetDatabaseAsync();
        var (privateGameId, pdfId) = await SeedPrivateGamePdfAsync();
        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();

        // Act
        var result = await handler.Handle(new IndexPdfCommand(pdfId.ToString()), TestCancellationToken);

        // Assert
        result.Success.Should().BeTrue($"{result.ErrorCode}: {result.ErrorMessage}");

        // i passaggi ci sono, e il gioco privato sta nella sua colonna: GameId è una chiave esterna
        // verso shared_games e per un gioco privato resta vuota
        var chunks = await _dbContext!.TextChunks
            .Where(c => c.PdfDocumentId == pdfId)
            .Select(c => new { c.GameId, c.PrivateGameId })
            .ToListAsync(TestCancellationToken);
        chunks.Should().NotBeEmpty("i passaggi del PDF privato sono in text_chunks");
        chunks.Should().OnlyContain(c => c.GameId == null && c.PrivateGameId == privateGameId);

        var vectorDoc = await _dbContext.Set<VectorDocumentEntity>()
            .FirstOrDefaultAsync(v => v.PdfDocumentId == pdfId, TestCancellationToken);
        vectorDoc.Should().NotBeNull();
        vectorDoc!.IndexingStatus.Should().Be("completed");
        vectorDoc.GameId.Should().BeNull();
        vectorDoc.PrivateGameId.Should().Be(privateGameId);
    }

    /// <summary>
    /// Issue #4244. Tre percorsi di indicizzazione (upload con elaborazione, upload a blocchi,
    /// pipeline di elaborazione) non creano prima la riga «processing»: chiedono alla pipeline di
    /// crearla già completa, passandole il gioco del PDF. Per un PDF privato quel gioco è l'id
    /// privato, e scriverlo in <c>GameId</c> violava la chiave esterna verso <c>shared_games</c>.
    /// La pipeline legge dal PDF se il gioco è privato, così nessun chiamante può sbagliare.
    /// </summary>
    [Fact]
    public async Task PipelineIndex_OfAPrivateGamePdf_WithNoRowYet_StoresThePrivateGameInItsOwnColumn()
    {
        // Arrange
        await ResetDatabaseAsync();
        var (privateGameId, pdfId) = await SeedPrivateGamePdfAsync();
        var pipeline = _serviceProvider!.GetRequiredService<IPdfIndexingPipeline>();

        // Act
        await pipeline.IndexAsync(
            pdfDocumentId: pdfId,
            gameId: privateGameId,
            sharedGameId: null,
            chunkCount: 3,
            totalCharacters: 80,
            language: "en",
            cancellationToken: TestCancellationToken);

        // Assert
        _dbContext!.ChangeTracker.Clear();
        var vectorDoc = await _dbContext.Set<VectorDocumentEntity>()
            .FirstOrDefaultAsync(v => v.PdfDocumentId == pdfId, TestCancellationToken);
        vectorDoc.Should().NotBeNull();
        vectorDoc!.IndexingStatus.Should().Be("completed");
        vectorDoc.GameId.Should().BeNull();
        vectorDoc.PrivateGameId.Should().Be(privateGameId);
    }

    /// <summary>
    /// Issue #4244. L'upload a blocchi e la pipeline di elaborazione passano alla pipeline
    /// <c>pdf.SharedGameId</c>, che per un PDF privato è null. L'evento «documento indicizzato»
    /// usciva con il gioco vuoto, e la notifica all'utente portava a
    /// <c>/library/00000000-0000-0000-0000-000000000000</c>.
    /// </summary>
    [Fact]
    public async Task PipelineIndex_OfAPrivateGamePdf_WhenTheCallerKnowsOnlyTheSharedGame_AnnouncesThePrivateGame()
    {
        // Arrange
        await ResetDatabaseAsync();
        var (privateGameId, pdfId) = await SeedPrivateGamePdfAsync();
        var pipeline = _serviceProvider!.GetRequiredService<IPdfIndexingPipeline>();

        // Act
        await pipeline.IndexAsync(
            pdfDocumentId: pdfId,
            gameId: null,
            sharedGameId: null,
            chunkCount: 3,
            totalCharacters: 80,
            language: "en",
            cancellationToken: TestCancellationToken);

        // Assert
        var announced = _serviceProvider!.GetRequiredService<IndexedEventRecorder>().Events;
        announced.Should().ContainSingle().Which.GameId.Should().Be(privateGameId);
    }

    /// <summary>
    /// Lo stesso, sul percorso di <c>IndexPdfCommandHandler</c>: la riga esiste già in
    /// «processing» e l'evento nasce dalla sua transizione a «completed».
    /// </summary>
    [Fact]
    public async Task IndexPdfOfAPrivateGame_AnnouncesThePrivateGame()
    {
        // Arrange
        await ResetDatabaseAsync();
        var (privateGameId, pdfId) = await SeedPrivateGamePdfAsync();
        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();

        // Act
        var result = await handler.Handle(new IndexPdfCommand(pdfId.ToString()), TestCancellationToken);

        // Assert
        result.Success.Should().BeTrue($"{result.ErrorCode}: {result.ErrorMessage}");
        var announced = _serviceProvider!.GetRequiredService<IndexedEventRecorder>().Events;
        announced.Should().ContainSingle().Which.GameId.Should().Be(privateGameId);
    }

    /// <summary>Un gioco privato dell'utente del test e un suo PDF con il testo già estratto.</summary>
    private async Task<(Guid PrivateGameId, Guid PdfId)> SeedPrivateGamePdfAsync()
    {
        var userId = (await _dbContext!.Users.FirstAsync(TestCancellationToken)).Id;
        var privateGame = new Api.Infrastructure.Entities.UserLibrary.PrivateGameEntity
        {
            Id = Guid.NewGuid(),
            OwnerId = userId,
            Title = "Gioco privato da indicizzare",
            MinPlayers = 1,
            MaxPlayers = 4,
            Source = Api.BoundedContexts.UserLibrary.Domain.Enums.PrivateGameSource.Manual,
        };
        _dbContext.PrivateGames.Add(privateGame);
        var pdfId = Guid.NewGuid();
        _dbContext.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            PrivateGameId = privateGame.Id,
            UploadedByUserId = userId,
            FileName = "PrivateRules.pdf",
            FilePath = "/test/PrivateRules.pdf",
            FileSizeBytes = 1024,
            UploadedAt = DateTime.UtcNow,
            PageCount = 3,
            ExtractedText = "Game setup instructions.\n\nPlace components on board.\n\nEach player takes 5 cards.",
        });
        await _dbContext.SaveChangesAsync(TestCancellationToken);
        _dbContext.ChangeTracker.Clear();
        return (privateGame.Id, pdfId);
    }

    [Fact]
    public async Task IndexPdfWithoutExtractedText_ReturnsTextExtractionRequired()
    {
        // Arrange
        await ResetDatabaseAsync();
        var pdfId = await CreateTestPdfAsync("NoText.pdf", extractedText: null, status: "pending");
        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();
        var command = new IndexPdfCommand(pdfId.ToString());

        // Act
        var result = await handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(PdfIndexingErrorCode.TextExtractionRequired);
        result.ErrorMessage.Should().Contain("extraction");
    }

    [Fact]
    public async Task IndexPdfWithIncompleteProcessing_ReturnsTextExtractionRequired()
    {
        // Arrange
        await ResetDatabaseAsync();
        var text = "Some text";
        var pdfId = await CreateTestPdfAsync("Incomplete.pdf", text, status: "processing");
        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();
        var command = new IndexPdfCommand(pdfId.ToString());

        // Act
        var result = await handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(PdfIndexingErrorCode.TextExtractionRequired);
        // Re-baselined (#3281): the current handler uses one generic message for "no text yet"
        // regardless of cause (no separate ProcessingState check — see CreateTestPdfAsync note
        // above), so this no longer asserts the old "not completed" substring.
        result.ErrorMessage.Should().Contain("extraction");
    }
    [Fact]
    public async Task IndexPdf_GeneratesEmbeddings_Success()
    {
        // Arrange
        await ResetDatabaseAsync();
        var text = "Player 1 moves.\n\nPlayer 2 responds.\n\nGame continues.";
        var pdfId = await CreateTestPdfAsync("Embeddings.pdf", text, "completed");
        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();
        var command = new IndexPdfCommand(pdfId.ToString());

        // Act
        var result = await handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Success.Should().BeTrue();

        // Verify embeddings were generated (chunk count > 0)
        var vectorDoc = await _dbContext!.Set<VectorDocumentEntity>()
            .FirstOrDefaultAsync(v => v.PdfDocumentId == pdfId, TestCancellationToken);
        vectorDoc.Should().NotBeNull();
        vectorDoc!.ChunkCount.Should().BeGreaterThan(0);
        vectorDoc.EmbeddingModel.Should().Be("test-embedding-model");
        vectorDoc.EmbeddingDimensions.Should().Be(768);
    }

    [Fact]
    public async Task IndexPdfWithEmbeddingFailure_ReturnsEmbeddingFailed()
    {
        // Arrange
        await ResetDatabaseAsync();
        var text = "Test text for embedding failure.";
        var pdfId = await CreateTestPdfAsync("EmbedFail.pdf", text, "completed");

        // Create handler with failing embedding service
        var embeddingMock = new Mock<IEmbeddingService>();
        embeddingMock.Setup(e => e.GetEmbeddingDimensions()).Returns(768);
        embeddingMock.Setup(e => e.GetModelName()).Returns("test-model");
        embeddingMock.Setup(e => e.GenerateEmbeddingsAsync(It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmbeddingResult
            {
                Success = false,
                Embeddings = new List<float[]>(),
                ErrorMessage = "Embedding service unavailable"
            });

        var handler = new IndexPdfCommandHandler(
            _dbContext!,
            _serviceProvider!.GetRequiredService<IAdvancedChunkingService>(),
            embeddingMock.Object,
            _serviceProvider!.GetRequiredService<ILogger<IndexPdfCommandHandler>>(),
            CreateIndexingSettings(),
            _serviceProvider!.GetRequiredService<ISemanticResponseCache>(),
            _serviceProvider!.GetRequiredService<IPdfIndexingPipeline>(),
            new EfCoreUnitOfWork(_dbContext!)
        );

        var command = new IndexPdfCommand(pdfId.ToString());

        // Act
        var result = await handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(PdfIndexingErrorCode.EmbeddingFailed);
        result.ErrorMessage.Should().Contain("Embedding generation failed");
    }
    [Fact]
    public async Task IndexPdf_StoresInQdrant_Success()
    {
        // Arrange
        await ResetDatabaseAsync();
        var text = "Rule 1: Setup.\n\nRule 2: Gameplay.\n\nRule 3: Scoring.";
        var pdfId = await CreateTestPdfAsync("QdrantStore.pdf", text, "completed");
        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();
        var command = new IndexPdfCommand(pdfId.ToString());

        // Act
        var result = await handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Success.Should().BeTrue();

        // Verify Qdrant indexing completed
        var vectorDoc = await _dbContext!.Set<VectorDocumentEntity>()
            .FirstOrDefaultAsync(v => v.PdfDocumentId == pdfId, TestCancellationToken);
        vectorDoc.Should().NotBeNull();
        vectorDoc!.IndexingStatus.Should().Be("completed");
    }

    // IndexPdfWithQdrantFailure_ReturnsQdrantIndexingFailed removed — IQdrantService no longer exists
    [Fact]
    public async Task IndexLargePdf_HandlesChunkingCorrectly()
    {
        // Arrange
        await ResetDatabaseAsync();

        // Generate large text (10,000 characters)
        var largeText = string.Join("\n\n", Enumerable.Range(1, 50)
            .Select(i => $"Section {i}: " + new string('A', 200)));

        var pdfId = await CreateTestPdfAsync("LargePdf.pdf", largeText, "completed");
        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();
        var command = new IndexPdfCommand(pdfId.ToString());

        // Act
        var result = await handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Success.Should().BeTrue();
        result.ChunkCount.Should().BeGreaterThan(10, "large text should create multiple chunks");

        // Verify chunking worked
        var vectorDoc = await _dbContext!.Set<VectorDocumentEntity>()
            .FirstOrDefaultAsync(v => v.PdfDocumentId == pdfId, TestCancellationToken);
        vectorDoc.Should().NotBeNull();
        vectorDoc!.ChunkCount.Should().Be(result.ChunkCount);
        vectorDoc.TotalCharacters.Should().Be(largeText.Length);
    }

    [Fact]
    public async Task IndexPdf_With602KbEquivalent_CompletesWithBatchProcessing()
    {
        // Arrange: Reproduce Issue #3197 scenario
        // 602KB PDF → ~600,000 characters → ~1,200 chunks (512 chars/chunk)
        await ResetDatabaseAsync();

        // Generate 600KB text (1,200 paragraphs of 500 chars each)
        var paragraphs = Enumerable.Range(1, 1200)
            .Select(i => $"Paragraph {i}: " + string.Join(" ",
                Enumerable.Range(1, 50).Select(w => $"Word{w}")));
        var largeText = string.Join("\n\n", paragraphs);

        var pdfId = await CreateTestPdfAsync("Large602KB.pdf", largeText, "completed");
        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();
        var command = new IndexPdfCommand(pdfId.ToString());

        // Act: Should complete without OutOfMemoryException
        var result = await handler.Handle(command, TestCancellationToken);

        // Assert: Indexing completes successfully without OutOfMemoryException
        result.Should().NotBeNull();
        result.Success.Should().BeTrue("indexing should succeed with batch processing");
        result.ChunkCount.Should().BeGreaterThan(100, "large text should generate many chunks");
        result.ErrorMessage.Should().BeNullOrEmpty();
        result.ErrorCode.Should().BeNull();

        // Verify: VectorDocument created with batch processing
        var vectorDoc = await _dbContext!.Set<VectorDocumentEntity>()
            .FirstOrDefaultAsync(v => v.PdfDocumentId == pdfId, TestCancellationToken);

        vectorDoc.Should().NotBeNull();
        vectorDoc!.IndexingStatus.Should().Be("completed", "batch processing should complete successfully");
        vectorDoc.ChunkCount.Should().Be(result.ChunkCount);
        vectorDoc.TotalCharacters.Should().BeGreaterThan(100000, "large text has many characters");
        vectorDoc.IndexedAt.Should().NotBeNull();
        vectorDoc.IndexingError.Should().BeNull("no errors should occur with batch processing");

        // Verify: Text chunks saved to PostgreSQL for hybrid search
        var textChunks = await _dbContext.TextChunks
            .Where(tc => tc.PdfDocumentId == pdfId)
            .CountAsync(TestCancellationToken);
        textChunks.Should().Be(result.ChunkCount, "all chunks should be persisted to PostgreSQL");
    }
    [Fact]
    public async Task IndexNonExistentPdf_ReturnsPdfNotFound()
    {
        // Arrange
        await ResetDatabaseAsync();
        var nonExistentId = Guid.NewGuid().ToString();
        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();
        var command = new IndexPdfCommand(nonExistentId);

        // Act
        var result = await handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(PdfIndexingErrorCode.PdfNotFound);
        result.ErrorMessage.Should().Contain("not found");
    }
    [Fact]
    public async Task ReindexExistingPdf_UpdatesVectors()
    {
        // Arrange
        await ResetDatabaseAsync();
        var text = "Original text for re-indexing test.";
        var pdfId = await CreateTestPdfAsync("Reindex.pdf", text, "completed", withVectorDoc: true);

        // Get original vector doc
        var originalVectorDoc = await _dbContext!.Set<VectorDocumentEntity>()
            .FirstOrDefaultAsync(v => v.PdfDocumentId == pdfId, TestCancellationToken);
        originalVectorDoc.Should().NotBeNull();
        var originalIndexedAt = originalVectorDoc!.IndexedAt;
        var originalFirstIndexedAt = originalVectorDoc.FirstIndexedAt;
        originalFirstIndexedAt.Should().NotBeNull();

        // Wait a moment to ensure timestamp difference
        await Task.Delay(TestConstants.Timing.RetryDelay, TestCancellationToken);

        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();
        var command = new IndexPdfCommand(pdfId.ToString());

        // Act
        var result = await handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Success.Should().BeTrue();

        // Verify vector document updated (not recreated)
        var updatedVectorDoc = await _dbContext.Set<VectorDocumentEntity>()
            .FirstOrDefaultAsync(v => v.PdfDocumentId == pdfId, TestCancellationToken);
        updatedVectorDoc.Should().NotBeNull();
        updatedVectorDoc!.Id.Should().Be(originalVectorDoc.Id, "same entity should be updated");
        updatedVectorDoc.IndexedAt.Should().BeAfter(originalIndexedAt!.Value, "IndexedAt should be updated");
        updatedVectorDoc.IndexingStatus.Should().Be("completed");
        // #5324: the handler sets the row back to processing first, so the pipeline sees a transition into completed;
        // a reindex is still no new KB.
        updatedVectorDoc.FirstIndexedAt.Should().Be(originalFirstIndexedAt, "a reindex keeps the first index date");
    }

    /// <summary>
    /// Issue #3281 (Task 6): real-Postgres round-trip proving the recursive HeadingPath CTE
    /// (<see cref="GetKbChunksHandler"/>) resolves for chunks produced by the heading-aware
    /// ingest path. Seeds a PdfDocument with a non-empty StructuredElementsJson (a titled
    /// document), indexes it via IndexPdfCommandHandler (real IAdvancedChunkingService), then
    /// asserts both the raw persisted columns AND the CTE-backed retrieval query surface the
    /// heading hierarchy.
    /// </summary>
    [Fact]
    public async Task IndexPdf_WithStructuredElements_PersistsHeadingAwareChunksAndCteResolvesHeadingPath()
    {
        // Arrange
        await ResetDatabaseAsync();
        var gameId = (await _dbContext!.SharedGames.FirstAsync(TestCancellationToken)).Id;
        var userId = (await _dbContext.Users.FirstAsync(TestCancellationToken)).Id;

        var text = "Setup\n\nPlace your components on the board and read the rules carefully before starting the game.";
        var structuredElements = new List<ExtractedElement>
        {
            new("Setup", 1, "Title"),
            new("Place your components on the board and read the rules carefully before starting the game.", 1, "NarrativeText")
        };

        var pdfDoc = new PdfDocumentEntity
        {
            Id = Guid.NewGuid(),
            SharedGameId = gameId,
            UploadedByUserId = userId,
            FileName = "HeadingAware.pdf",
            FilePath = "/test/HeadingAware.pdf",
            FileSizeBytes = 1024,
            UploadedAt = DateTime.UtcNow,
            PageCount = 1,
            ExtractedText = text,
            // Mirrors PdfProcessingPipelineService.cs:496-498 serialization convention.
            StructuredElementsJson = System.Text.Json.JsonSerializer.Serialize(structuredElements)
        };
        _dbContext.PdfDocuments.Add(pdfDoc);
        await _dbContext.SaveChangesAsync(TestCancellationToken);

        var handler = _serviceProvider!.GetRequiredService<IndexPdfCommandHandler>();
        var command = new IndexPdfCommand(pdfDoc.Id.ToString());

        // Act
        var result = await handler.Handle(command, TestCancellationToken);

        // Assert: indexing succeeded
        result.Should().NotBeNull();
        result.Success.Should().BeTrue($"indexing must succeed for a titled document. Error='{result.ErrorMessage}'");

        // Direct column check (real Postgres): the titled section produces a Level-0 parent
        // chunk (Heading="Setup") and at least one Level-2 child chunk (Heading="Setup",
        // ParentChunkId=parent.Id) — see AdvancedChunkingService.ProcessSections.
        var chunks = await _dbContext.TextChunks.AsNoTracking()
            .Where(t => t.PdfDocumentId == pdfDoc.Id)
            .ToListAsync(TestCancellationToken);
        chunks.Should().Contain(c => c.Heading != null, "the titled section's parent/child chunks must carry the heading");
        chunks.Should().Contain(c => c.ParentChunkId != null, "child chunks must reference the parent chunk id");

        // CTE via retrieval handler. Instantiated directly (rather than resolved through the
        // shared _serviceProvider, which registers a bare Mock.Of<IHybridCacheService>() that
        // returns null WITHOUT invoking the factory) with PassthroughHybridCache so
        // GetOrCreateAsync actually runs ComputeAsync — and therefore the recursive
        // HeadingPath CTE — instead of silently short-circuiting to a cache miss.
        var kbLogger = _serviceProvider.GetRequiredService<ILogger<GetKbChunksHandler>>();
        var kbChunksHandler = new GetKbChunksHandler(_dbContext, new PassthroughHybridCache(), kbLogger);
        var resp = await kbChunksHandler.Handle(
            new GetKbChunksQuery(
                DocumentId: pdfDoc.Id,
                RequestingUserId: userId,
                Cursor: null,
                Limit: 100,
                UserIsAdmin: true),
            TestCancellationToken);

        resp.Items.Should().Contain(c => c.HeadingPath.Count > 0, "the recursive CTE must resolve the heading path for at least one chunk");
    }

    /// <summary>Mette da parte gli eventi «documento indicizzato» pubblicati durante un test.</summary>
    private sealed class IndexedEventRecorder : MediatR.INotificationHandler<VectorDocumentIndexedEvent>
    {
        public List<VectorDocumentIndexedEvent> Events { get; } = [];

        public Task Handle(VectorDocumentIndexedEvent notification, CancellationToken cancellationToken)
        {
            Events.Add(notification);
            return Task.CompletedTask;
        }
    }
}
