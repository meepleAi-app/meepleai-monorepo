using System.Data.Common;
using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.DocumentProcessing.Infrastructure.Persistence;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using Pgvector.EntityFrameworkCore;
using Xunit;

namespace Api.Tests.Integration.DocumentProcessing;

/// <summary>
/// #5398, on Postgres: the two reads of the PDFs that an answer of the chat makes before its <c>Complete</c> and before
/// its retrieval, <see cref="IPdfDocumentRepository.FindIdsVisibleToAsync"/> for the references and
/// <see cref="IPdfDocumentRepository.GetReadinessRowsAsync"/> for the rule that refuses a question while a PDF is
/// processed. They used to load whole rows, extracted text included, and keep three columns of them. Here: they bring
/// the right PDFs with the right facts, and the SQL they send names none of the heavy columns.
/// </summary>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "5398")]
public sealed class PdfDocumentRepositoryProjectionTests : IAsyncLifetime
{
    /// <summary>The columns of <c>pdf_documents</c> that carry the extracted content or the progress: never read here.</summary>
    private static readonly string[] HeavyColumns =
    [
        "\"ExtractedText\"", "structured_elements_json", "page_spans_json", "\"ProcessingProgressJson\"", "\"Metadata\"",
    ];

    /// <summary>What a rulebook's extracted text weighs: the cost a whole row brought to every answer.</summary>
    private static readonly string AMegabyteOfText =
        string.Concat(Enumerable.Repeat("Setup the board and deal five cards to every player. ", 20_000));

    private readonly SharedTestcontainersFixture _fixture;
    private readonly SqlCapture _sql = new();
    private string _databaseName = null!;
    private string _connectionString = null!;
    private MeepleAiDbContext _readContext = null!;

    private readonly Guid _asker = Guid.NewGuid();
    private readonly Guid _stranger = Guid.NewGuid();
    private readonly Guid _game = Guid.NewGuid();
    private readonly Guid _otherGame = Guid.NewGuid();
    private readonly Guid _privateGame = Guid.NewGuid();

    private readonly Guid _publicIndexed = Guid.NewGuid();
    private readonly Guid _askersOwnPending = Guid.NewGuid();
    private readonly Guid _strangersFailed = Guid.NewGuid();
    private readonly Guid _takenOutWithAnIndex = Guid.NewGuid();
    private readonly Guid _ofTheOtherGame = Guid.NewGuid();
    private readonly Guid _ofThePrivateGame = Guid.NewGuid();

    public PdfDocumentRepositoryProjectionTests(SharedTestcontainersFixture fixture)
    {
        _fixture = fixture;
    }

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"pdf_projection_{Guid.NewGuid():N}";
        _connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);
        await using (var seed = _fixture.CreateDbContext(_connectionString))
        {
            await seed.Database.MigrateAsync();
            await SeedAsync(seed);
        }

        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseNpgsql(_connectionString, o => o.UseVector())
            .AddInterceptors(_sql)
            .Options;
        _readContext = new MeepleAiDbContext(options, new Mock<IMediator>().Object, new Mock<IDomainEventCollector>().Object);
    }

    public async ValueTask DisposeAsync()
    {
        await _readContext.DisposeAsync();
        await _fixture.DropIsolatedDatabaseAsync(_databaseName);
    }

    private PdfDocumentRepository Repository() => new(_readContext, new Mock<IDomainEventCollector>().Object);

    [Fact]
    public async Task FindIdsVisibleTo_AUser_KeepsThePublicPdfAndTheirOwn()
    {
        var notAPdf = Guid.NewGuid();

        var visible = await Repository().FindIdsVisibleToAsync(
            [_publicIndexed, _askersOwnPending, _strangersFailed, notAPdf], PdfViewer.User(_asker),
            TestContext.Current.CancellationToken);

        visible.Should().BeEquivalentTo(
            [_publicIndexed, _askersOwnPending],
            "another user's PDF that is not public is theirs, and an id that is not a PDF names nothing");
        TheSqlReadsNoHeavyColumn(expectedCommands: 1);
    }

    [Fact]
    public async Task FindIdsVisibleTo_Nobody_KeepsThePublicPdfOnly()
    {
        var visible = await Repository().FindIdsVisibleToAsync(
            [_publicIndexed, _askersOwnPending, _strangersFailed], PdfViewer.PublicOnly,
            TestContext.Current.CancellationToken);

        visible.Should().BeEquivalentTo([_publicIndexed]);
    }

    /// <summary>
    /// #5398: the references of an answer keep a PDF taken out of the RAG. The rule is only who may read it; an answer
    /// served from the cache can cite a PDF that was searchable when it was written. Asking also for
    /// <c>IsActiveForRag</c>, the filter of the searchable PDFs, would drop it here in silence.
    /// </summary>
    [Fact]
    public async Task FindIdsVisibleTo_KeepsAPublicPdfTakenOutOfTheRag()
    {
        var visible = await Repository().FindIdsVisibleToAsync(
            [_publicIndexed, _takenOutWithAnIndex], PdfViewer.PublicOnly, TestContext.Current.CancellationToken);

        visible.Should().BeEquivalentTo([_publicIndexed, _takenOutWithAnIndex]);
    }

    [Fact]
    public async Task FindIdsVisibleTo_NoId_AsksTheDatabaseNothing()
    {
        var visible = await Repository().FindIdsVisibleToAsync([], PdfViewer.User(_asker), TestContext.Current.CancellationToken);

        visible.Should().BeEmpty();
        _sql.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task ReadinessRows_OfACatalogGame_AreEveryPdfOfTheGame_WithTheFactsOfTheRule()
    {
        var rows = await Repository().GetReadinessRowsAsync(_game, null, TestContext.Current.CancellationToken);

        rows.Should().BeEquivalentTo(
            new[]
            {
                new PdfReadinessRow(_publicIndexed, true, _stranger, PdfProcessingState.Ready, true, true),
                new PdfReadinessRow(_askersOwnPending, false, _asker, PdfProcessingState.Extracting, true, false),
                new PdfReadinessRow(_strangersFailed, false, _stranger, PdfProcessingState.Failed, true, false),
                // KbIndex: an index the search does not read is not searchable (#5289).
                new PdfReadinessRow(_takenOutWithAnIndex, true, _stranger, PdfProcessingState.Ready, false, false),
            },
            "every PDF of the game, whoever may read it: who may is the rule's to decide, not the read's");
        TheSqlReadsNoHeavyColumn(expectedCommands: 1);
    }

    [Fact]
    public async Task ReadinessRows_OfAPrivateGame_AreItsPdfs()
    {
        var rows = await Repository().GetReadinessRowsAsync(_privateGame, null, TestContext.Current.CancellationToken);

        rows.Should().BeEquivalentTo(
            [new PdfReadinessRow(_ofThePrivateGame, false, _asker, PdfProcessingState.Pending, true, true)],
            "a private game's PDFs sit under PrivateGameId, and a reindex that put one back to Pending keeps its index");
        TheSqlReadsNoHeavyColumn(expectedCommands: 1);
    }

    [Fact]
    public async Task ReadinessRows_OfThePdfsAQuestionNames_AreThosePdfs()
    {
        var rows = await Repository().GetReadinessRowsAsync(
            _game, [_askersOwnPending, _ofTheOtherGame], TestContext.Current.CancellationToken);

        rows.Select(r => r.Id).Should().BeEquivalentTo(
            [_askersOwnPending, _ofTheOtherGame],
            "the ids name the PDFs whatever their game, as GetByIdsAsync did: the caller resolved them on the game");
        TheSqlReadsNoHeavyColumn(expectedCommands: 1);
    }

    [Fact]
    public async Task ReadinessRows_OfAnEmptyListOfPdfs_AskTheDatabaseNothing()
    {
        var rows = await Repository().GetReadinessRowsAsync(_game, [], TestContext.Current.CancellationToken);

        rows.Should().BeEmpty("the question named documents, and none of them is a PDF");
        _sql.Commands.Should().BeEmpty();
    }

    private void TheSqlReadsNoHeavyColumn(int expectedCommands)
    {
        _sql.Commands.Should().HaveCount(expectedCommands);
        foreach (var command in _sql.Commands)
        {
            command.Should().Contain("pdf_documents", "the command is the read of the PDFs");
            foreach (var column in HeavyColumns)
            {
                command.Should().NotContain(column, "a whole row carries the extracted text, and the read needs none of it");
            }
        }
    }

    // ─── Seed ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// Users and games first: they are foreign keys of <c>pdf_documents</c> (pitfall #2620). Every PDF carries heavy
    /// columns, so a read that loaded the whole row would name them.
    /// </summary>
    private async Task SeedAsync(MeepleAiDbContext db)
    {
        db.Users.AddRange(UserRow(_asker), UserRow(_stranger));
        db.SharedGames.AddRange(
            new SharedGameEntity { Id = _game, Title = "Gioco del catalogo" },
            new SharedGameEntity { Id = _otherGame, Title = "Un altro gioco" });
        db.PrivateGames.Add(new PrivateGameEntity
        {
            Id = _privateGame,
            OwnerId = _asker,
            Title = "Il mio prototipo",
            MinPlayers = 1,
            MaxPlayers = 4,
            Source = PrivateGameSource.Manual,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        db.PdfDocuments.AddRange(
            PdfRow(_publicIndexed, _stranger, "Ready", isPublic: true, sharedGameId: _game),
            PdfRow(_askersOwnPending, _asker, "Extracting", isPublic: false, sharedGameId: _game),
            PdfRow(_strangersFailed, _stranger, "Failed", isPublic: false, sharedGameId: _game),
            PdfRow(_takenOutWithAnIndex, _stranger, "Ready", isPublic: true, sharedGameId: _game, isActiveForRag: false),
            PdfRow(_ofTheOtherGame, _stranger, "Ready", isPublic: true, sharedGameId: _otherGame),
            PdfRow(_ofThePrivateGame, _asker, "Pending", isPublic: false, privateGameId: _privateGame));
        db.VectorDocuments.AddRange(
            CompletedIndex(_publicIndexed, sharedGameId: _game),
            CompletedIndex(_takenOutWithAnIndex, sharedGameId: _game),
            CompletedIndex(_ofThePrivateGame, privateGameId: _privateGame));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static UserEntity UserRow(Guid id) => new()
    {
        Id = id,
        Email = $"pdf-projection-{id:N}@meepleai.test",
        DisplayName = "Pdf Projection Test User",
        PasswordHash = "test-hash",
        Role = "user",
        Tier = "free",
        CreatedAt = DateTime.UtcNow,
    };

    private static PdfDocumentEntity PdfRow(
        Guid id,
        Guid uploadedBy,
        string processingState,
        bool isPublic,
        Guid? sharedGameId = null,
        Guid? privateGameId = null,
        bool isActiveForRag = true) => new()
    {
        Id = id,
        SharedGameId = sharedGameId,
        PrivateGameId = privateGameId,
        UploadedByUserId = uploadedBy,
        IsPublic = isPublic,
        IsActiveForRag = isActiveForRag,
        FileName = $"{id:N}.pdf",
        FilePath = $"/test/{id:N}.pdf",
        FileSizeBytes = 1024,
        ContentType = "application/pdf",
        UploadedAt = DateTime.UtcNow,
        ProcessingState = processingState,
        ExtractedText = AMegabyteOfText,
        CharacterCount = AMegabyteOfText.Length,
        StructuredElementsJson = """[{"text":"Setup","page":1,"type":"Title"}]""",
        PageSpansJson = """[{"page":1,"start":0,"end":1000000}]""",
        ProcessingProgressJson = """{"CurrentStep":"Extracting","PercentComplete":40}""",
        Metadata = """{"source":"test"}""",
    };

    private static VectorDocumentEntity CompletedIndex(Guid pdfId, Guid? sharedGameId = null, Guid? privateGameId = null) => new()
    {
        Id = Guid.NewGuid(),
        PdfDocumentId = pdfId,
        GameId = sharedGameId,
        SharedGameId = sharedGameId,
        PrivateGameId = privateGameId,
        ChunkCount = 5,
        TotalCharacters = 2500,
        IndexingStatus = "completed",
        IndexedAt = DateTime.UtcNow,
        EmbeddingModel = "test-embed",
        EmbeddingDimensions = 768,
    };

    /// <summary>Every command the repository sends that reads rows, as text.</summary>
    private sealed class SqlCapture : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Commands.Add(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
