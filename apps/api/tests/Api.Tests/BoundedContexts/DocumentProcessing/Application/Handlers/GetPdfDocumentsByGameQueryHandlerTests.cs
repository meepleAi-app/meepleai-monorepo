using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.DocumentProcessing.Application.Queries;
using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Application.DTOs;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.UserLibrary.Domain.Entities;
using Api.BoundedContexts.UserLibrary.Domain.Repositories;
using Api.Infrastructure.Entities;
using Api.Tests.BoundedContexts.DocumentProcessing.TestHelpers;
using Api.Tests.Constants;
using FluentAssertions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Application.Handlers;

/// <summary>
/// Comprehensive tests for GetPdfDocumentsByGameQueryHandler.
/// Tests document retrieval by game ID, list mapping, and filtering.
/// ISSUE-1818: Migrated to FluentAssertions for improved readability.
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class GetPdfDocumentsByGameQueryHandlerTests
{
    private readonly Mock<IPdfDocumentRepository> _documentRepositoryMock;
    private readonly Mock<IPrivateGameRepository> _privateGameRepositoryMock;
    private readonly Mock<IUserLibraryRepository> _userLibraryRepositoryMock = new();
    private readonly Mock<IRagAccessService> _ragAccessServiceMock = new();
    private readonly GetPdfDocumentsByGameQueryHandler _handler;

    public GetPdfDocumentsByGameQueryHandlerTests()
    {
        _documentRepositoryMock = new Mock<IPdfDocumentRepository>();
        // #5315: with a requester the list says which PDFs their answers read, from the searchable indexes, and whether
        // they may ask about the game at all. None and yes by default; the rule is tested on Postgres too
        // (GamePdfsViewerAnswersEndpointTests).
        _documentRepositoryMock
            .Setup(r => r.FindIdsWithSearchableIndexAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());
        // #5363: no index is being written by default, so a Ready PDF without a searchable index is NoText.
        _documentRepositoryMock
            .Setup(r => r.FindIdsWithIndexBeingWrittenAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());
        _ragAccessServiceMock
            .Setup(r => r.CanAccessRagAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<UserRole>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _privateGameRepositoryMock = new Mock<IPrivateGameRepository>();
        _handler = new GetPdfDocumentsByGameQueryHandler(
            _documentRepositoryMock.Object, _privateGameRepositoryMock.Object, _userLibraryRepositoryMock.Object,
            _ragAccessServiceMock.Object);
    }
    [Fact]
    public async Task Handle_WithMultipleDocuments_ReturnsAllMappedDtos()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var documents = new List<PdfDocument>
        {
            new PdfDocumentBuilder()
                .WithGameId(gameId)
                .WithFileName("rulebook-en.pdf")
                .ThatIsCompleted(pageCount: 24)
                .Build(),
            new PdfDocumentBuilder()
                .WithGameId(gameId)
                .WithFileName("quick-start.pdf")
                .ThatIsCompleted(pageCount: 4)
                .Build(),
            new PdfDocumentBuilder()
                .WithGameId(gameId)
                .WithFileName("reference-card.pdf")
                .ThatIsProcessing()
                .Build()
        };

        _documentRepositoryMock
            .Setup(r => r.FindByGameIdAsync(gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(documents);

        var query = new GetPdfDocumentsByGameQuery(gameId, RequesterIsAdmin: true);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Count.Should().Be(3);

        result[0].FileName.Should().Be("rulebook-en.pdf");
        result[0].GameId.Should().Be(gameId);
        result[0].ProcessingState.Should().Be("Ready");
        result[0].PageCount.Should().Be(24);

        result[1].FileName.Should().Be("quick-start.pdf");
        result[1].PageCount.Should().Be(4);

        result[2].FileName.Should().Be("reference-card.pdf");
        result[2].ProcessingState.Should().Be("Extracting");
        result[2].PageCount.Should().BeNull();

        _documentRepositoryMock.Verify(
            r => r.FindByGameIdAsync(gameId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_WithSingleDocument_ReturnsSingleElementList()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var documents = new List<PdfDocument>
        {
            new PdfDocumentBuilder()
                .WithGameId(gameId)
                .WithFileName("rulebook.pdf")
                .ThatIsCompleted(pageCount: 32)
                .Build()
        };

        _documentRepositoryMock
            .Setup(r => r.FindByGameIdAsync(gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(documents);

        var query = new GetPdfDocumentsByGameQuery(gameId, RequesterIsAdmin: true);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().ContainSingle();
        result[0].FileName.Should().Be("rulebook.pdf");
        result[0].PageCount.Should().Be(32);
    }

    [Fact]
    public async Task Handle_WithNoDocuments_ReturnsEmptyList()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var documents = new List<PdfDocument>();

        _documentRepositoryMock
            .Setup(r => r.FindByGameIdAsync(gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(documents);

        var query = new GetPdfDocumentsByGameQuery(gameId, RequesterIsAdmin: true);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WithMixedStatuses_MapsAllCorrectly()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var documents = new List<PdfDocument>
        {
            new PdfDocumentBuilder()
                .WithGameId(gameId)
                .WithFileName("pending-doc.pdf")
                .Build(), // Pending status

            new PdfDocumentBuilder()
                .WithGameId(gameId)
                .WithFileName("processing-doc.pdf")
                .ThatIsProcessing()
                .Build(),

            new PdfDocumentBuilder()
                .WithGameId(gameId)
                .WithFileName("completed-doc.pdf")
                .ThatIsCompleted(pageCount: 10)
                .Build(),

            new PdfDocumentBuilder()
                .WithGameId(gameId)
                .WithFileName("failed-doc.pdf")
                .ThatIsFailed("Error occurred")
                .Build()
        };

        _documentRepositoryMock
            .Setup(r => r.FindByGameIdAsync(gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(documents);

        var query = new GetPdfDocumentsByGameQuery(gameId, RequesterIsAdmin: true);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Count.Should().Be(4);
        result[0].ProcessingState.Should().Be("Pending");
        result[1].ProcessingState.Should().Be("Extracting");
        result[2].ProcessingState.Should().Be("Ready");
        result[3].ProcessingState.Should().Be("Failed");
    }

    [Fact]
    public async Task Handle_WithVaryingFileSizes_MapsCorrectly()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var documents = new List<PdfDocument>
        {
            new PdfDocumentBuilder()
                .WithGameId(gameId)
                .WithFileName("small.pdf")
                .ThatIsSmall() // 100 KB
                .ThatIsCompleted(pageCount: 2)
                .Build(),

            new PdfDocumentBuilder()
                .WithGameId(gameId)
                .WithFileName("large.pdf")
                .ThatIsLarge() // 10 MB
                .ThatIsCompleted(pageCount: 150)
                .Build()
        };

        _documentRepositoryMock
            .Setup(r => r.FindByGameIdAsync(gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(documents);

        var query = new GetPdfDocumentsByGameQuery(gameId, RequesterIsAdmin: true);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Count.Should().Be(2);
        result[0].FileSizeBytes.Should().Be(100 * 1024); // 100 KB
        result[1].FileSizeBytes.Should().Be(PdfUploadTestConstants.FileSizes.TestMaxBytes); // 10 MB
    }
    [Fact]
    public async Task Handle_WithEmptyGameId_ReturnsEmptyList()
    {
        // Arrange
        var gameId = Guid.Empty;
        var documents = new List<PdfDocument>();

        _documentRepositoryMock
            .Setup(r => r.FindByGameIdAsync(gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(documents);

        var query = new GetPdfDocumentsByGameQuery(gameId, RequesterIsAdmin: true);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WithNonExistentGame_ReturnsEmptyList()
    {
        // Arrange
        var nonExistentGameId = Guid.NewGuid();
        var documents = new List<PdfDocument>();

        _documentRepositoryMock
            .Setup(r => r.FindByGameIdAsync(nonExistentGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(documents);

        var query = new GetPdfDocumentsByGameQuery(nonExistentGameId, RequesterIsAdmin: true);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }
    [Fact]
    public async Task Handle_WithCancellationToken_PassesToRepository()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var documents = new List<PdfDocument>
        {
            new PdfDocumentBuilder()
                .WithGameId(gameId)
                .Build()
        };

        using var cts = new CancellationTokenSource();
        var cancellationToken = cts.Token;

        _documentRepositoryMock
            .Setup(r => r.FindByGameIdAsync(gameId, cancellationToken))
            .ReturnsAsync(documents);

        var query = new GetPdfDocumentsByGameQuery(gameId, RequesterIsAdmin: true);

        // Act
        var result = await _handler.Handle(query, cancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().ContainSingle();

        _documentRepositoryMock.Verify(
            r => r.FindByGameIdAsync(gameId, cancellationToken),
            Times.Once);
    }

    // ─── #4348: il gioco privato ───
    // I suoi PDF stanno in `PrivateGameId`, non nel gioco del catalogo, e li vede solo il proprietario.

    [Fact]
    public async Task Handle_PrivateGameOfTheCaller_ReturnsItsPdfs()
    {
        var ownerId = Guid.NewGuid();
        var privateGameId = Guid.NewGuid();
        GivenAPrivateGame(privateGameId, ownerId);
        var pdf = new PdfDocumentBuilder().WithFileName("prototipo.pdf").Build();
        _documentRepositoryMock
            .Setup(r => r.FindByPrivateGameIdAsync(privateGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PdfDocument> { pdf });

        var result = await _handler.Handle(
            new GetPdfDocumentsByGameQuery(privateGameId, ownerId), TestContext.Current.CancellationToken);

        result.Select(d => d.Id).Should().Equal(pdf.Id);
    }

    [Fact]
    public async Task Handle_PrivateGameOfSomeoneElse_ReturnsWhatANonexistentGameReturns()
    {
        var privateGameId = Guid.NewGuid();
        GivenAPrivateGame(privateGameId, ownerId: Guid.NewGuid());
        _documentRepositoryMock
            .Setup(r => r.FindByPrivateGameIdAsync(privateGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PdfDocument> { new PdfDocumentBuilder().Build() });

        var result = await _handler.Handle(
            new GetPdfDocumentsByGameQuery(privateGameId, Guid.NewGuid()), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
        _documentRepositoryMock.Verify(
            r => r.FindByPrivateGameIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>Senza chi chiede (la sandbox dell'admin) un gioco privato non apre i suoi PDF.</summary>
    [Fact]
    public async Task Handle_PrivateGameWithoutACaller_DoesNotReadItsPdfs()
    {
        var privateGameId = Guid.NewGuid();
        GivenAPrivateGame(privateGameId, ownerId: Guid.NewGuid());
        _documentRepositoryMock
            .Setup(r => r.FindByGameIdAsync(privateGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PdfDocument>());

        var result = await _handler.Handle(
            new GetPdfDocumentsByGameQuery(privateGameId, RequesterIsAdmin: true), TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
        _documentRepositoryMock.Verify(
            r => r.FindByPrivateGameIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ─── #5281: l'elenco dà i PDF che chi chiede può scaricare (ADR-101 §10) ───
    // È da qui che un utente apre o scarica un PDF: i pubblici, i suoi, tutti se ha dichiarato di possedere il gioco,
    // tutti per un admin. Prima elencava anche i PDF privati degli altri, con nome e id.

    [Fact]
    public async Task Handle_AUser_GetsThePublicPdfsAndTheirOwn_NotSomeoneElsesPrivateOne()
    {
        var (gameId, me, publicPdf, mine, theirs) = GivenACatalogGameWithThreePdfs();

        var result = await _handler.Handle(new GetPdfDocumentsByGameQuery(gameId, me), TestContext.Current.CancellationToken);

        result.Select(d => d.Id).Should().BeEquivalentTo([publicPdf.Id, mine.Id]);
        result.Select(d => d.Id).Should().NotContain(theirs.Id);
    }

    [Fact]
    public async Task Handle_ADeclaredOwnerOfTheGame_GetsEveryPdf()
    {
        var (gameId, me, publicPdf, mine, theirs) = GivenACatalogGameWithThreePdfs();
        var entry = new UserLibraryEntry(Guid.NewGuid(), me, gameId);
        entry.DeclareOwnership();
        _userLibraryRepositoryMock
            .Setup(r => r.GetByUserAndGameAsync(me, gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(entry);

        var result = await _handler.Handle(new GetPdfDocumentsByGameQuery(gameId, me), TestContext.Current.CancellationToken);

        result.Select(d => d.Id).Should().BeEquivalentTo([publicPdf.Id, mine.Id, theirs.Id]);
    }

    [Fact]
    public async Task Handle_ALibraryEntryWithoutADeclaration_DoesNotOpenSomeoneElsesPrivatePdf()
    {
        var (gameId, me, _, _, theirs) = GivenACatalogGameWithThreePdfs();
        _userLibraryRepositoryMock
            .Setup(r => r.GetByUserAndGameAsync(me, gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserLibraryEntry(Guid.NewGuid(), me, gameId));

        var result = await _handler.Handle(new GetPdfDocumentsByGameQuery(gameId, me), TestContext.Current.CancellationToken);

        result.Select(d => d.Id).Should().NotContain(theirs.Id);
    }

    [Fact]
    public async Task Handle_AnAdmin_GetsEveryPdf_WithoutReadingTheLibrary()
    {
        var (gameId, _, publicPdf, mine, theirs) = GivenACatalogGameWithThreePdfs();

        var result = await _handler.Handle(
            new GetPdfDocumentsByGameQuery(gameId, Guid.NewGuid(), RequesterIsAdmin: true), TestContext.Current.CancellationToken);

        result.Select(d => d.Id).Should().BeEquivalentTo([publicPdf.Id, mine.Id, theirs.Id]);
        _userLibraryRepositoryMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_NobodyAsking_GetsThePublicPdfsOnly()
    {
        var (gameId, _, publicPdf, _, _) = GivenACatalogGameWithThreePdfs();

        var result = await _handler.Handle(new GetPdfDocumentsByGameQuery(gameId), TestContext.Current.CancellationToken);

        result.Select(d => d.Id).Should().Equal(publicPdf.Id);
        _userLibraryRepositoryMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_WhenEveryPdfIsReadable_DoesNotReadTheLibrary()
    {
        var gameId = Guid.NewGuid();
        var me = Guid.NewGuid();
        var publicPdf = new PdfDocumentBuilder().WithGameId(gameId).Build();
        publicPdf.MakePublic();
        _documentRepositoryMock
            .Setup(r => r.FindByGameIdAsync(gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PdfDocument> { publicPdf, new PdfDocumentBuilder().WithGameId(gameId).WithUploadedBy(me).Build() });

        var result = await _handler.Handle(new GetPdfDocumentsByGameQuery(gameId, me), TestContext.Current.CancellationToken);

        result.Should().HaveCount(2);
        _userLibraryRepositoryMock.VerifyNoOtherCalls();
    }

    // ─── #5315: per ogni PDF, se le risposte di chi chiede lo leggono, lo leggeranno o mai ───
    // Decisione dell'utente del 2026-12-13 («tre valori»). Prima era un booleano, e il falso non distingueva «non ancora»
    // da «mai»: il PDF privato di un altro in lavorazione diceva «in lavorazione» come uno che le risposte leggeranno.

    [Fact]
    public async Task Handle_ADeclaredOwner_GetsForEachPdfWhetherTheirAnswersReadIt_WillReadIt_OrNever()
    {
        var gameId = Guid.NewGuid();
        var me = Guid.NewGuid();
        GivenADeclaredOwner(me, gameId);
        var indexed = PublicPdf(gameId, b => b.ThatIsCompleted());
        var readyWithoutIndex = PublicPdf(gameId, b => b.ThatIsCompleted());
        var inProgress = PublicPdf(gameId, b => b.ThatIsProcessing());
        var failed = PublicPdf(gameId, b => b.ThatIsFailed());
        var othersIndexed = new PdfDocumentBuilder().WithGameId(gameId).ThatIsCompleted().Build();
        var othersInProgress = new PdfDocumentBuilder().WithGameId(gameId).ThatIsProcessing().Build();
        var othersFailed = new PdfDocumentBuilder().WithGameId(gameId).ThatIsFailed().Build();
        var mineTakenOut = new PdfDocumentBuilder().WithGameId(gameId).WithUploadedBy(me).ThatIsProcessing().Build();
        mineTakenOut.SetActiveForRag(false);
        GivenTheCatalogPdfs(gameId,
            indexed, readyWithoutIndex, inProgress, failed, othersIndexed, othersInProgress, othersFailed, mineTakenOut);
        GivenSearchableIndexes(indexed, othersIndexed);

        var result = await _handler.Handle(new GetPdfDocumentsByGameQuery(gameId, me), TestContext.Current.CancellationToken);

        AnswersOf(result, indexed).Should().Be(PdfViewerAnswers.Read);
        AnswersOf(result, readyWithoutIndex).Should().Be(
            PdfViewerAnswers.NoText, "Ready, with no searchable index and none being written: nothing makes it searchable by itself");
        AnswersOf(result, inProgress).Should().Be(PdfViewerAnswers.NotYet);
        AnswersOf(result, failed).Should().Be(PdfViewerAnswers.NotYet);
        AnswersOf(result, othersIndexed).Should().Be(PdfViewerAnswers.Never, "another user's private PDF is not theirs to read");
        AnswersOf(result, othersInProgress).Should().Be(PdfViewerAnswers.Never, "its processing does not change who may read it");
        AnswersOf(result, othersFailed).Should().Be(PdfViewerAnswers.Never);
        AnswersOf(result, mineTakenOut).Should().Be(PdfViewerAnswers.Never, "a PDF taken out of the answers stays out");
        _documentRepositoryMock.Verify(
            r => r.FindIdsWithSearchableIndexAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()), Times.Once);
        // #5363: only the Ready PDFs the answers would read, and that have no searchable index, are asked about.
        _documentRepositoryMock.Verify(
            r => r.FindIdsWithIndexBeingWrittenAsync(
                It.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { readyWithoutIndex.Id })), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ─── #5363: NoText, il PDF pronto da cui non si è ricavato testo ───
    // Decisione dell'utente del 2026-12-14: un PDF Ready senza indice cercabile, il cui indice non è in scrittura, non è
    // «in attesa» (NotYet), perché nessun lavoro lo rielabora da solo. Precedenza: Never > Read > NoText > NotYet.

    [Fact]
    public async Task Handle_AReadyPdfWhoseIndexIsBeingWritten_IsNotYet()
    {
        var gameId = Guid.NewGuid();
        var me = Guid.NewGuid();
        var beingWritten = PublicPdf(gameId, b => b.ThatIsCompleted());
        var notBeingWritten = PublicPdf(gameId, b => b.ThatIsCompleted());
        GivenTheCatalogPdfs(gameId, beingWritten, notBeingWritten);
        _documentRepositoryMock
            .Setup(r => r.FindIdsWithIndexBeingWrittenAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid> { beingWritten.Id });

        var result = await _handler.Handle(new GetPdfDocumentsByGameQuery(gameId, me), TestContext.Current.CancellationToken);

        AnswersOf(result, beingWritten).Should().Be(PdfViewerAnswers.NotYet, "an index being written becomes searchable by itself");
        AnswersOf(result, notBeingWritten).Should().Be(PdfViewerAnswers.NoText);
    }

    [Fact]
    public async Task Handle_NeverComesBeforeNoText()
    {
        var gameId = Guid.NewGuid();
        var me = Guid.NewGuid();
        GivenADeclaredOwner(me, gameId);
        var othersReady = new PdfDocumentBuilder().WithGameId(gameId).ThatIsCompleted().Build();
        var takenOutReady = PublicPdf(gameId, b => b.ThatIsCompleted());
        takenOutReady.SetActiveForRag(false);
        GivenTheCatalogPdfs(gameId, othersReady, takenOutReady);

        var result = await _handler.Handle(new GetPdfDocumentsByGameQuery(gameId, me), TestContext.Current.CancellationToken);

        AnswersOf(result, othersReady).Should().Be(PdfViewerAnswers.Never, "another user's private PDF is never theirs to read");
        AnswersOf(result, takenOutReady).Should().Be(PdfViewerAnswers.Never, "a PDF taken out of the answers stays out");
    }

    [Fact]
    public async Task Handle_WithNoReadyPdfLackingAnIndex_DoesNotAskWhichIndexesAreBeingWritten()
    {
        var gameId = Guid.NewGuid();
        var me = Guid.NewGuid();
        var indexed = PublicPdf(gameId, b => b.ThatIsCompleted());
        var inProgress = PublicPdf(gameId, b => b.ThatIsProcessing());
        var failed = PublicPdf(gameId, b => b.ThatIsFailed());
        GivenTheCatalogPdfs(gameId, indexed, inProgress, failed);
        GivenSearchableIndexes(indexed);

        var result = await _handler.Handle(new GetPdfDocumentsByGameQuery(gameId, me), TestContext.Current.CancellationToken);

        AnswersOf(result, indexed).Should().Be(PdfViewerAnswers.Read);
        AnswersOf(result, inProgress).Should().Be(PdfViewerAnswers.NotYet);
        AnswersOf(result, failed).Should().Be(PdfViewerAnswers.NotYet);
        // The common case adds no query: only a Ready PDF without a searchable index needs it.
        _documentRepositoryMock.Verify(
            r => r.FindIdsWithIndexBeingWrittenAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_ARequesterWhoMayNotAskAboutTheGame_GetsNeverForEveryPdf_AskedForTheirRole_WithoutReadingIndexes()
    {
        var gameId = Guid.NewGuid();
        var me = Guid.NewGuid();
        var indexed = PublicPdf(gameId, b => b.ThatIsCompleted());
        var inProgress = PublicPdf(gameId, b => b.ThatIsProcessing());
        GivenTheCatalogPdfs(gameId, indexed, inProgress);
        GivenSearchableIndexes(indexed);
        _ragAccessServiceMock
            .Setup(r => r.CanAccessRagAsync(me, gameId, UserRole.User, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var result = await _handler.Handle(new GetPdfDocumentsByGameQuery(gameId, me), TestContext.Current.CancellationToken);

        AnswersOf(result, indexed).Should().Be(PdfViewerAnswers.Never, "the answers refuse every question on the game");
        AnswersOf(result, inProgress).Should().Be(PdfViewerAnswers.Never);
        // Revisione di F6: with the access denied every PDF is Never whatever its index, so the indexes are not read.
        _documentRepositoryMock.Verify(
            r => r.FindIdsWithSearchableIndexAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);
        _documentRepositoryMock.Verify(
            r => r.FindIdsWithIndexBeingWrittenAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_AnAdmin_IsAskedAboutTheGameAsAnAdmin()
    {
        var gameId = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var indexed = PublicPdf(gameId, b => b.ThatIsCompleted());
        GivenTheCatalogPdfs(gameId, indexed);
        GivenSearchableIndexes(indexed);
        _ragAccessServiceMock
            .Setup(r => r.CanAccessRagAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<UserRole>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _ragAccessServiceMock
            .Setup(r => r.CanAccessRagAsync(admin, gameId, UserRole.Admin, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await _handler.Handle(
            new GetPdfDocumentsByGameQuery(gameId, admin, RequesterIsAdmin: true), TestContext.Current.CancellationToken);

        AnswersOf(result, indexed).Should().Be(PdfViewerAnswers.Read);
    }

    [Fact]
    public async Task Handle_TheOwnerOfAPrivateGame_MayAskAboutIt_AndGetsTheFourValues()
    {
        var ownerId = Guid.NewGuid();
        var privateGameId = Guid.NewGuid();
        GivenAPrivateGame(privateGameId, ownerId);
        var indexed = new PdfDocumentBuilder().WithUploadedBy(ownerId).ThatIsCompleted().Build();
        var inProgress = new PdfDocumentBuilder().WithUploadedBy(ownerId).ThatIsProcessing().Build();
        var readyWithoutIndex = new PdfDocumentBuilder().WithUploadedBy(ownerId).ThatIsCompleted().Build();
        var takenOut = new PdfDocumentBuilder().WithUploadedBy(ownerId).ThatIsCompleted().Build();
        takenOut.SetActiveForRag(false);
        _documentRepositoryMock
            .Setup(r => r.FindByPrivateGameIdAsync(privateGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PdfDocument> { indexed, inProgress, readyWithoutIndex, takenOut });
        GivenSearchableIndexes(indexed);
        _ragAccessServiceMock.Reset();

        var result = await _handler.Handle(
            new GetPdfDocumentsByGameQuery(privateGameId, ownerId), TestContext.Current.CancellationToken);

        AnswersOf(result, indexed).Should().Be(PdfViewerAnswers.Read);
        AnswersOf(result, inProgress).Should().Be(PdfViewerAnswers.NotYet);
        AnswersOf(result, readyWithoutIndex).Should().Be(PdfViewerAnswers.NoText);
        AnswersOf(result, takenOut).Should().Be(PdfViewerAnswers.Never);
        // The owner of the private game: rule 4 of the access, which the branch has just checked.
        _ragAccessServiceMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_NobodyAsking_LeavesTheFieldOut_WithoutReadingIndexesOrAccess()
    {
        var gameId = Guid.NewGuid();
        var indexed = PublicPdf(gameId, b => b.ThatIsCompleted());
        GivenTheCatalogPdfs(gameId, indexed);

        var result = await _handler.Handle(
            new GetPdfDocumentsByGameQuery(gameId, RequesterIsAdmin: true), TestContext.Current.CancellationToken);

        result.Should().ContainSingle().Which.ViewerAnswers.Should().BeNull();
        _ragAccessServiceMock.VerifyNoOtherCalls();
        _documentRepositoryMock.Verify(
            r => r.FindIdsWithSearchableIndexAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);
        _documentRepositoryMock.Verify(
            r => r.FindIdsWithIndexBeingWrittenAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static PdfDocument PublicPdf(Guid gameId, Func<PdfDocumentBuilder, PdfDocumentBuilder> state)
    {
        var pdf = state(new PdfDocumentBuilder().WithGameId(gameId)).Build();
        pdf.MakePublic();
        return pdf;
    }

    private void GivenTheCatalogPdfs(Guid gameId, params PdfDocument[] pdfs) =>
        _documentRepositoryMock
            .Setup(r => r.FindByGameIdAsync(gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(pdfs.ToList());

    private void GivenSearchableIndexes(params PdfDocument[] pdfs) =>
        _documentRepositoryMock
            .Setup(r => r.FindIdsWithSearchableIndexAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(pdfs.Select(p => p.Id).ToHashSet());

    private void GivenADeclaredOwner(Guid userId, Guid gameId)
    {
        var entry = new UserLibraryEntry(Guid.NewGuid(), userId, gameId);
        entry.DeclareOwnership();
        _userLibraryRepositoryMock
            .Setup(r => r.GetByUserAndGameAsync(userId, gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(entry);
    }

    private static PdfViewerAnswers? AnswersOf(IEnumerable<PdfDocumentDto> result, PdfDocument pdf) =>
        result.Should().ContainSingle(d => d.Id == pdf.Id).Subject.ViewerAnswers;

    private (Guid GameId, Guid Me, PdfDocument PublicPdf, PdfDocument Mine, PdfDocument Theirs) GivenACatalogGameWithThreePdfs()
    {
        var gameId = Guid.NewGuid();
        var me = Guid.NewGuid();
        var publicPdf = new PdfDocumentBuilder().WithGameId(gameId).WithFileName("catalog.pdf").Build();
        publicPdf.MakePublic();
        var mine = new PdfDocumentBuilder().WithGameId(gameId).WithFileName("mine.pdf").WithUploadedBy(me).Build();
        var theirs = new PdfDocumentBuilder().WithGameId(gameId).WithFileName("theirs.pdf").Build();
        _documentRepositoryMock
            .Setup(r => r.FindByGameIdAsync(gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PdfDocument> { publicPdf, mine, theirs });
        return (gameId, me, publicPdf, mine, theirs);
    }

    private void GivenAPrivateGame(Guid privateGameId, Guid ownerId) =>
        _privateGameRepositoryMock
            .Setup(r => r.GetByIdAsync(privateGameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(PrivateGame.CreateManual(ownerId, "Il mio prototipo", minPlayers: 1, maxPlayers: 4));
}
