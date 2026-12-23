using Api.BoundedContexts.DocumentProcessing.Application.Services;
using Api.BoundedContexts.DocumentProcessing.Domain.Services;
using Api.BoundedContexts.DocumentProcessing.Domain.ValueObjects;
using Api.BoundedContexts.DocumentProcessing.Infrastructure.External;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Chunking;
using Api.BoundedContexts.KnowledgeBase.Domain.Chunking;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Enhancements;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Services;
using Api.Services.Pdf;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Application.Services;

/// <summary>
/// #5477: RAPTOR, Graph RAG and the role classifier send a PDF's text to the model through the gateway, which picks an
/// external provider (Balanced goes to DeepSeek), so only a public PDF goes to them (ADR-101 §12), as for the chunk
/// translation (#5472, §11). RAPTOR and Graph RAG also need a catalog game: their tables point to <c>shared_games</c>,
/// so the summaries and relations of a private game cannot be saved, and its text would leave for nothing.
/// <para>
/// The input of each case breaks only the rule it names. The document is English, so nothing is translated. It has
/// five chunks whose heading matches no rule of the classifier, so the classifier would ask the model about all of
/// them. Its text is longer than the 200 characters Graph RAG needs, and both enhancement flags are on. The verdict is
/// the call to each double. The pipeline runs for the uploader, as after an upload, a retry or a reindex.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "5477")]
public sealed class PdfProcessingPipelineExternalModelPolicyTests : IDisposable
{
    private const string Heading = "The market"; // no heading rule of RoleClassifierService matches it
    private const int ChunkCount = 5; // a parent and four children: RAPTOR needs more than three

    private static readonly string PageText = string.Join(' ', Enumerable.Repeat("Buy one good, then pass the market card.", 8));

    private readonly MeepleAiDbContext _db;
    private readonly Mock<IPdfTextExtractor> _extractor = new();
    private readonly Mock<IEmbeddingService> _embeddings = new();
    private readonly Mock<IBlobStorageService> _storage = new();
    private readonly Mock<IAdvancedChunkingService> _chunking = new();
    private readonly Mock<IRaptorIndexer> _raptor = new();
    private readonly Mock<IEntityExtractor> _entities = new();
    private readonly Mock<IFeatureFlagService> _flags = new();
    private readonly Mock<ILlmService> _classifierModel = new();
    private readonly Guid _pdfId = Guid.NewGuid();

    public PdfProcessingPipelineExternalModelPolicyTests()
    {
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseInMemoryDatabase(databaseName: $"PdfPipelineExternalModelPolicy_{Guid.NewGuid()}")
            .Options;
        _db = new MeepleAiDbContext(options, new Mock<IMediator>().Object, new Mock<IDomainEventCollector>().Object);

        _storage
            .Setup(b => b.RetrieveAsync(It.IsAny<string>(), It.IsAny<BlobCategory>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream([0x25, 0x50, 0x44, 0x46]));
        _extractor
            .Setup(e => e.ExtractPagedTextAsync(It.IsAny<Stream>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(PagedTextExtractionResult.CreateSuccess(
                pageChunks: [new PageTextChunk(1, PageText, 0, PageText.Length)],
                totalPages: 1,
                totalCharacters: PageText.Length,
                ocrTriggered: false,
                structuredElements: [new ExtractedElement(Heading, 1, "Title"), new ExtractedElement(PageText, 1, "NarrativeText")]));
        var parent = HierarchicalChunk.CreateParent(
            Heading,
            new ChunkMetadata { Page = 1, Heading = Heading, ElementType = "Title", DocumentId = _pdfId });
        var children = Enumerable.Range(1, ChunkCount - 1)
            .Select(i => HierarchicalChunk.CreateChild(
                $"Turn {i}: buy one good, then pass the market card.",
                level: 2,
                new ChunkMetadata { Page = 1, Heading = Heading, ElementType = "NarrativeText", DocumentId = _pdfId },
                parent.Id));
        _chunking
            .Setup(s => s.ChunkDocumentAsync(It.IsAny<ExtractedDocument>(), It.IsAny<ChunkingConfiguration?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<HierarchicalChunk> { parent }.Concat(children).ToList());
        _embeddings
            .Setup(e => e.GenerateEmbeddingsAsync(It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((List<string> texts, CancellationToken _) => new EmbeddingResult
            {
                Success = true,
                Embeddings = texts.Select(_ => new[] { 0.1f, 0.2f, 0.3f }).ToList(),
            });
        _flags.Setup(f => f.IsEnabledAsync("rag.enhancement.raptor-retrieval", null)).ReturnsAsync(true);
        _flags.Setup(f => f.IsEnabledAsync("rag.enhancement.graph-traversal", null)).ReturnsAsync(true);
        _raptor
            .Setup(r => r.BuildTreeAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RaptorTreeResult(0, 0, []));
        _entities
            .Setup(e => e.ExtractEntitiesAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityExtractionResult([], 0));
    }

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    public enum GameKind
    {
        Private,
        Catalog,
    }

    // --- RAPTOR ---

    [Theory]
    [InlineData("user")]
    [InlineData("editor")] // an editor's PDF made private: who uploaded it does not make it public
    public async Task ProcessAsync_NonPublicPdfOfACatalogGame_IsNotSentToRaptor(string uploaderRole)
    {
        var uploaderId = SeedPdf(GameKind.Catalog, uploaderRole, isPublic: false);

        await ProcessAndExpectProcessedAsync(uploaderId);

        VerifyRaptor(Times.Never());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the private game's PDF also carries the catalog game: it is still not the catalog's
    public async Task ProcessAsync_PublicPdfOfAPrivateGame_IsNotSentToRaptor(bool alsoOnACatalogGame)
    {
        var uploaderId = SeedPdf(GameKind.Private, "editor", isPublic: true, alsoOnACatalogGame);

        await ProcessAndExpectProcessedAsync(uploaderId);

        VerifyRaptor(Times.Never());
    }

    [Fact]
    public async Task ProcessAsync_PublicPdfOfACatalogGame_IsSentToRaptor()
    {
        var uploaderId = SeedPdf(GameKind.Catalog, "editor", isPublic: true);

        await ProcessAndExpectProcessedAsync(uploaderId);

        VerifyRaptor(Times.Once());
    }

    // --- Graph RAG ---

    [Theory]
    [InlineData("user")]
    [InlineData("editor")]
    public async Task ProcessAsync_NonPublicPdfOfACatalogGame_IsNotSentToGraphRag(string uploaderRole)
    {
        var uploaderId = SeedPdf(GameKind.Catalog, uploaderRole, isPublic: false);

        await ProcessAndExpectProcessedAsync(uploaderId);

        VerifyGraphRag(Times.Never());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessAsync_PublicPdfOfAPrivateGame_IsNotSentToGraphRag(bool alsoOnACatalogGame)
    {
        var uploaderId = SeedPdf(GameKind.Private, "editor", isPublic: true, alsoOnACatalogGame);

        await ProcessAndExpectProcessedAsync(uploaderId);

        VerifyGraphRag(Times.Never());
    }

    [Fact]
    public async Task ProcessAsync_PublicPdfOfACatalogGame_IsSentToGraphRag()
    {
        var uploaderId = SeedPdf(GameKind.Catalog, "editor", isPublic: true);

        await ProcessAndExpectProcessedAsync(uploaderId);

        VerifyGraphRag(Times.Once());
    }

    // --- Role classifier ---

    [Theory]
    [InlineData(GameKind.Private, "user")]
    [InlineData(GameKind.Catalog, "user")]
    [InlineData(GameKind.Catalog, "editor")]
    public async Task ProcessAsync_NonPublicPdf_TheRoleClassifierDoesNotAskTheModel(GameKind game, string uploaderRole)
    {
        var uploaderId = SeedPdf(game, uploaderRole, isPublic: false);

        await ProcessAndExpectProcessedAsync(uploaderId);

        VerifyClassifierModel(Times.Never());
        (await RoleTagsAsync()).Should().OnlyContain(
            role => role == GameBookRole.RulesReference,
            "the chunks are still classified: no heading rule matches, so each takes the default the model's failure gives");
    }

    [Theory]
    [InlineData(GameKind.Catalog, "editor")]
    [InlineData(GameKind.Private, "user")] // a private game's PDF its owner made public
    public async Task ProcessAsync_PublicPdf_TheRoleClassifierAsksTheModel(GameKind game, string uploaderRole)
    {
        var uploaderId = SeedPdf(game, uploaderRole, isPublic: true);

        await ProcessAndExpectProcessedAsync(uploaderId);

        VerifyClassifierModel(Times.Once());
    }

    private async Task ProcessAndExpectProcessedAsync(Guid uploaderId)
    {
        var outcome = await CreatePipeline().ProcessAsync(_pdfId, "/fake/path.pdf", uploaderId, TestContext.Current.CancellationToken);

        outcome.Should().Be(PdfPipelineOutcome.Processed, "the pipeline must get to the end for the case to mean anything");
        (await _db.TextChunks.CountAsync(c => c.PdfDocumentId == _pdfId, TestContext.Current.CancellationToken))
            .Should().Be(ChunkCount, "every chunk is indexed whatever the visibility");
    }

    private void VerifyRaptor(Times times) =>
        _raptor.Verify(
            r => r.BuildTreeAsync(_pdfId, It.IsAny<Guid>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            times);

    private void VerifyGraphRag(Times times) =>
        _entities.Verify(
            e => e.ExtractEntitiesAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            times);

    private void VerifyClassifierModel(Times times) =>
        _classifierModel.Verify(
            m => m.GenerateJsonAsync<string[][]>(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()),
            times);

    private async Task<List<GameBookRole>> RoleTagsAsync() =>
        await _db.TextChunks
            .Where(c => c.PdfDocumentId == _pdfId)
            .Select(c => c.RoleTags)
            .ToListAsync(TestContext.Current.CancellationToken);

    /// <param name="alsoOnACatalogGame">For a private game's PDF: whether it also carries a catalog game's id. The data
    /// allows both ids, and a PDF with a private game is not on the catalog (<c>PdfVisibility.IsOnCatalogGame</c>).</param>
    /// <returns>The uploader's id, which the cases pass as the user the pipeline runs for.</returns>
    private Guid SeedPdf(GameKind game, string uploaderRole, bool isPublic, bool alsoOnACatalogGame = false)
    {
        var uploaderId = Guid.NewGuid();
        _db.Users.Add(new UserEntity
        {
            Id = uploaderId,
            Email = $"uploader-{uploaderId:N}@meepleai.test",
            PasswordHash = "x",
            DisplayName = "Uploader #5477",
            Role = uploaderRole,
        });
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = _pdfId,
            PrivateGameId = game == GameKind.Private ? Guid.NewGuid() : null,
            SharedGameId = game == GameKind.Catalog || alsoOnACatalogGame ? Guid.NewGuid() : null,
            IsPublic = isPublic,
            FileName = "rules.pdf",
            FilePath = "/fake/path/rules.pdf",
            ContentType = "application/pdf",
            FileSizeBytes = 1024,
            UploadedByUserId = uploaderId,
            ProcessingState = "Pending",
            UploadedAt = DateTime.UtcNow,
        });
        _db.SaveChanges();
        return uploaderId;
    }

    private PdfProcessingPipelineService CreatePipeline()
    {
        var language = new Mock<ILanguageDetector>();
        language.Setup(l => l.Detect(It.IsAny<string>())).Returns(new LanguageDetectionResult("en", true, 0.95));

        return new PdfProcessingPipelineService(
            _db,
            new Api.Tests.TestHelpers.InMemoryPdfClaimService(_db),
            _extractor.Object,
            Mock.Of<ITextChunkingService>(),
            _embeddings.Object,
            _storage.Object,
            TimeProvider.System,
            NullLogger<PdfProcessingPipelineService>.Instance,
            language.Object,
            Mock.Of<IChunkTranslationService>(),
            Mock.Of<IPdfIndexingPipeline>(),
            Api.Tests.TestHelpers.UnitOfWorkMockExtensions.PassThrough(),
            raptorIndexer: _raptor.Object,
            entityExtractor: _entities.Object,
            featureFlagService: _flags.Object,
            roleClassifier: new RoleClassifierService(_classifierModel.Object, NullLogger<RoleClassifierService>.Instance),
            advancedChunking: _chunking.Object);
    }
}
