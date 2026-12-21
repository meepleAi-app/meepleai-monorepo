using Api.BoundedContexts.DocumentProcessing.Application.Services;
using Api.BoundedContexts.DocumentProcessing.Domain.Services;
using Api.BoundedContexts.DocumentProcessing.Domain.ValueObjects;
using Api.BoundedContexts.DocumentProcessing.Infrastructure.External;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Chunking;
using Api.BoundedContexts.KnowledgeBase.Domain.Chunking;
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
/// #5472: the translation of the chunks sends their text to an external provider, so only a public PDF goes to the
/// translator (ADR-101). The input of each case breaks only that rule: the document is Italian, it has two chunks,
/// RAPTOR and Graph RAG are not configured, the translator would answer, and the embedding service gives one vector per
/// text. The verdict is the call to the translator; each case also checks that the pipeline got past the translation
/// step, and which chunks were indexed. The pipeline runs for the uploader, as it does after an upload, a retry, a
/// reindex or a stale recovery, so a rule that also translated «the uploader's own» PDFs would be caught.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "5472")]
public sealed class PdfProcessingPipelineTranslationPolicyTests : IDisposable
{
    private readonly MeepleAiDbContext _db;
    private readonly Mock<IPdfTextExtractor> _extractor = new();
    private readonly Mock<IEmbeddingService> _embeddings = new();
    private readonly Mock<IBlobStorageService> _storage = new();
    private readonly Mock<IAdvancedChunkingService> _chunking = new();
    private readonly Mock<IChunkTranslationService> _translator = new();
    private readonly Guid _pdfId = Guid.NewGuid();

    public PdfProcessingPipelineTranslationPolicyTests()
    {
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseInMemoryDatabase(databaseName: $"PdfPipelineTranslationPolicy_{Guid.NewGuid()}")
            .Options;
        _db = new MeepleAiDbContext(options, new Mock<IMediator>().Object, new Mock<IDomainEventCollector>().Object);

        _storage
            .Setup(b => b.RetrieveAsync(It.IsAny<string>(), It.IsAny<BlobCategory>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream([0x25, 0x50, 0x44, 0x46]));
        _extractor
            .Setup(e => e.ExtractPagedTextAsync(It.IsAny<Stream>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(PagedTextExtractionResult.CreateSuccess(
                pageChunks: [new PageTextChunk(1, "Preparazione. Metti le tessere.", 0, 31)],
                totalPages: 1,
                totalCharacters: 31,
                ocrTriggered: false,
                structuredElements: [new ExtractedElement("Preparazione", 1, "Title"), new ExtractedElement("Metti le tessere.", 1, "NarrativeText")]));
        var parent = HierarchicalChunk.CreateParent(
            "Preparazione",
            new ChunkMetadata { Page = 1, Heading = "Preparazione", ElementType = "Title", DocumentId = _pdfId });
        var child = HierarchicalChunk.CreateChild(
            "Metti le tessere.",
            level: 2,
            new ChunkMetadata { Page = 1, Heading = "Preparazione", ElementType = "NarrativeText", DocumentId = _pdfId },
            parent.Id);
        _chunking
            .Setup(s => s.ChunkDocumentAsync(It.IsAny<ExtractedDocument>(), It.IsAny<ChunkingConfiguration?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<HierarchicalChunk> { parent, child });
        _embeddings
            .Setup(e => e.GenerateEmbeddingsAsync(It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((List<string> texts, CancellationToken _) => new EmbeddingResult
            {
                Success = true,
                Embeddings = texts.Select(_ => new[] { 0.1f, 0.2f, 0.3f }).ToList(),
            });
        _translator
            .Setup(t => t.TranslateChunksAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<string> texts, string source, string target, CancellationToken _) =>
                texts.Select((text, index) => new TranslatedChunk(index, text, $"EN: {text}", source, target)).ToList());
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

    [Theory]
    [InlineData(GameKind.Private, "user")]
    [InlineData(GameKind.Catalog, "user")]
    [InlineData(GameKind.Catalog, "editor")] // an editor's PDF made private: who uploaded it does not make it public
    public async Task ProcessAsync_NonPublicNonEnglishPdf_DoesNotSendChunksToTheTranslator(GameKind game, string uploaderRole)
    {
        var uploaderId = SeedPdf(game, uploaderRole, isPublic: false);

        var outcome = await CreatePipeline().ProcessAsync(_pdfId, "/fake/path.pdf", uploaderId, TestContext.Current.CancellationToken);

        outcome.Should().Be(PdfPipelineOutcome.Processed, "the pipeline must get past the translation step for the case to mean anything");
        _translator.Verify(
            t => t.TranslateChunksAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        (await _db.TextChunks.CountAsync(c => c.PdfDocumentId == _pdfId, TestContext.Current.CancellationToken))
            .Should().Be(2, "the original chunks are indexed, without English copies");
    }

    [Theory]
    [InlineData(GameKind.Catalog, "editor")]
    [InlineData(GameKind.Private, "user")] // a private game's PDF its owner made public
    public async Task ProcessAsync_PublicNonEnglishPdf_IsTranslated(GameKind game, string uploaderRole)
    {
        var uploaderId = SeedPdf(game, uploaderRole, isPublic: true);

        var outcome = await CreatePipeline().ProcessAsync(_pdfId, "/fake/path.pdf", uploaderId, TestContext.Current.CancellationToken);

        outcome.Should().Be(PdfPipelineOutcome.Processed);
        _translator.Verify(
            t => t.TranslateChunksAsync(It.IsAny<IReadOnlyList<string>>(), "it", "en", It.IsAny<CancellationToken>()),
            Times.Once);
        (await _db.TextChunks.CountAsync(c => c.PdfDocumentId == _pdfId, TestContext.Current.CancellationToken))
            .Should().Be(4, "the two originals and their two English copies");
    }

    /// <returns>The uploader's id, which the cases pass as the user the pipeline runs for.</returns>
    private Guid SeedPdf(GameKind game, string uploaderRole, bool isPublic)
    {
        var uploaderId = Guid.NewGuid();
        _db.Users.Add(new UserEntity
        {
            Id = uploaderId,
            Email = $"uploader-{uploaderId:N}@meepleai.test",
            PasswordHash = "x",
            DisplayName = "Uploader #5472",
            Role = uploaderRole,
        });
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = _pdfId,
            PrivateGameId = game == GameKind.Private ? Guid.NewGuid() : null,
            SharedGameId = game == GameKind.Catalog ? Guid.NewGuid() : null,
            IsPublic = isPublic,
            FileName = "regole.pdf",
            FilePath = "/fake/path/regole.pdf",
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
        language.Setup(l => l.Detect(It.IsAny<string>())).Returns(new LanguageDetectionResult("it", true, 0.95));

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
            _translator.Object,
            Mock.Of<Api.BoundedContexts.KnowledgeBase.Application.Services.IPdfIndexingPipeline>(),
            Api.Tests.TestHelpers.UnitOfWorkMockExtensions.PassThrough(),
            advancedChunking: _chunking.Object);
    }
}
