using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.DocumentProcessing.Application.Queries;
using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.UserLibrary.Domain.Entities;
using Api.BoundedContexts.UserLibrary.Domain.Repositories;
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
    private readonly GetPdfDocumentsByGameQueryHandler _handler;

    public GetPdfDocumentsByGameQueryHandlerTests()
    {
        _documentRepositoryMock = new Mock<IPdfDocumentRepository>();
        // #5315: with a requester the list says which PDFs their answers read, from the searchable indexes. None here:
        // the rule is tested on Postgres (GamePdfsReadByViewerAnswersEndpointTests).
        _documentRepositoryMock
            .Setup(r => r.FindIdsWithSearchableIndexAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());
        _privateGameRepositoryMock = new Mock<IPrivateGameRepository>();
        _handler = new GetPdfDocumentsByGameQueryHandler(
            _documentRepositoryMock.Object, _privateGameRepositoryMock.Object, _userLibraryRepositoryMock.Object);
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
