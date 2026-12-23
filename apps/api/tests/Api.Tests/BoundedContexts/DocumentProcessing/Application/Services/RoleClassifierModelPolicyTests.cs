using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.DocumentProcessing.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Chunking;
using Api.BoundedContexts.KnowledgeBase.Domain.Chunking;
using Api.Configuration;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Services;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Application.Services;

/// <summary>
/// #5477: the role classifier asks the model about the chunks no heading rule recognises, with their heading and the
/// first 200 characters of their text, and the gateway sends that to an external provider. Only a public PDF's chunks
/// go there (ADR-101 §12). Besides the queued pipeline (<see cref="PdfProcessingPipelineExternalModelPolicyTests"/>),
/// two paths classify chunks, and each one passes the PDF's visibility on its own:
/// <list type="bullet">
/// <item>the reindex, <see cref="IndexPdfCommandHandler"/> (the staff <c>/index</c> endpoint and the KB reindex);</item>
/// <item>the in-process upload, <see cref="PdfChunkPersistence"/> (<c>/ingest/pdf</c>), whose PDFs are all born private:
/// a user's upload on a catalog game and every private game's.</item>
/// </list>
/// The chunks have no heading, so every one of them is a question for the model. The real classifier runs, and the
/// verdict is the call to the model it is given. Each red case differs from its green twin only by the PDF's
/// visibility.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "5477")]
public sealed class RoleClassifierModelPolicyTests : IDisposable
{
    private const int ChunkCount = 4;

    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();
    private readonly Mock<ILlmService> _model = new();
    private readonly Guid _pdfId = Guid.NewGuid();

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

    // --- Reindex: IndexPdfCommandHandler ---

    [Theory]
    [InlineData(GameKind.Catalog)]
    [InlineData(GameKind.Private)]
    public async Task Reindex_NonPublicPdf_TheClassifierDoesNotAskTheModel(GameKind game)
    {
        await SeedPdfAsync(game, isPublic: false);

        await ReindexAsync();

        VerifyModel(Times.Never());
        (await RoleTagsAsync()).Should().Equal(
            Enumerable.Repeat(GameBookRole.RulesReference, ChunkCount),
            "the chunks are still classified: with no heading, each takes the default the model's failure gives");
    }

    [Theory]
    [InlineData(GameKind.Catalog)]
    [InlineData(GameKind.Private)]
    public async Task Reindex_PublicPdf_TheClassifierAsksTheModel(GameKind game)
    {
        await SeedPdfAsync(game, isPublic: true);

        await ReindexAsync();

        VerifyModel(Times.Once());
    }

    // --- In-process upload: PdfChunkPersistence ---

    [Theory]
    [InlineData(GameKind.Catalog)]
    [InlineData(GameKind.Private)]
    public async Task UploadSave_NonPublicPdf_TheClassifierDoesNotAskTheModel(GameKind game)
    {
        var pdf = await SeedPdfAsync(game, isPublic: false);

        await UploadSaveAsync(pdf);

        VerifyModel(Times.Never());
        (await RoleTagsAsync()).Should().Equal(
            Enumerable.Repeat(GameBookRole.RulesReference, ChunkCount),
            "the chunks are still classified: with no heading, each takes the default the model's failure gives");
    }

    [Theory]
    [InlineData(GameKind.Catalog)]
    [InlineData(GameKind.Private)]
    public async Task UploadSave_PublicPdf_TheClassifierAsksTheModel(GameKind game)
    {
        var pdf = await SeedPdfAsync(game, isPublic: true);

        await UploadSaveAsync(pdf);

        VerifyModel(Times.Once());
    }

    private RoleClassifierService Classifier() => new(_model.Object, NullLogger<RoleClassifierService>.Instance);

    private async Task ReindexAsync()
    {
        var chunking = new Mock<IAdvancedChunkingService>();
        chunking
            .Setup(c => c.ChunkDocumentAsync(It.IsAny<ExtractedDocument>(), It.IsAny<ChunkingConfiguration?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Enumerable.Range(1, ChunkCount)
                .Select(i => HierarchicalChunk.CreateParent(
                    $"Chunk {i}: buy one good, then pass the market card.",
                    new ChunkMetadata { Page = 1, CharStart = (i - 1) * 100, CharEnd = i * 100 }))
                .ToList());
        var embeddings = new Mock<IEmbeddingService>();
        embeddings
            .Setup(e => e.GenerateEmbeddingsAsync(It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((List<string> texts, CancellationToken _) =>
                new EmbeddingResult { Success = true, Embeddings = texts.Select(_ => Vector()).ToList() });
        embeddings.Setup(e => e.GetEmbeddingDimensions()).Returns(3);
        embeddings.Setup(e => e.GetModelName()).Returns("test-embedding-model");
        var settings = new Mock<IOptions<IndexingSettings>>();
        settings.Setup(s => s.Value).Returns(new IndexingSettings { EmbeddingBatchSize = 100 });

        var handler = new IndexPdfCommandHandler(
            _db,
            chunking.Object,
            embeddings.Object,
            NullLogger<IndexPdfCommandHandler>.Instance,
            settings.Object,
            Mock.Of<ISemanticResponseCache>(),
            Mock.Of<IPdfIndexingPipeline>(),
            UnitOfWorkMockExtensions.PassThrough(),
            timeProvider: null,
            roleClassifier: Classifier());

        var result = await handler.Handle(new IndexPdfCommand(_pdfId.ToString()), TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue("the reindex must get to the classification for the case to mean anything");
    }

    private async Task UploadSaveAsync(PdfDocumentEntity pdf)
    {
        _db.VectorDocuments.Add(new VectorDocumentEntity
        {
            Id = Guid.NewGuid(),
            PdfDocumentId = _pdfId,
            GameId = pdf.SharedGameId,
            SharedGameId = pdf.SharedGameId,
            IndexingStatus = "processing",
            EmbeddingModel = "test-embedding-model",
            EmbeddingDimensions = 3,
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var chunks = Enumerable.Range(1, ChunkCount)
            .Select(i => new DocumentChunkInput { Text = $"Chunk {i}: buy one good, then pass the market card.", Page = 1 })
            .ToList();

        await PdfChunkPersistence.SaveAsync(
            _db,
            UnitOfWorkMockExtensions.PassThrough(),
            _pdfId,
            pdf,
            chunks,
            chunks.Select(_ => Vector()).ToList(),
            "test-embedding-model",
            Classifier(),
            TimeProvider.System,
            NullLogger.Instance,
            nameof(RoleClassifierModelPolicyTests),
            TestContext.Current.CancellationToken);
    }

    private void VerifyModel(Times times) =>
        _model.Verify(
            m => m.GenerateJsonAsync<string[][]>(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()),
            times);

    private async Task<List<GameBookRole>> RoleTagsAsync() =>
        await _db.TextChunks
            .Where(c => c.PdfDocumentId == _pdfId)
            .OrderBy(c => c.ChunkIndex)
            .Select(c => c.RoleTags)
            .ToListAsync(TestContext.Current.CancellationToken);

    private async Task<PdfDocumentEntity> SeedPdfAsync(GameKind game, bool isPublic)
    {
        var pdf = new PdfDocumentEntity
        {
            Id = _pdfId,
            PrivateGameId = game == GameKind.Private ? Guid.NewGuid() : null,
            SharedGameId = game == GameKind.Catalog ? Guid.NewGuid() : null,
            IsPublic = isPublic,
            FileName = "rules.pdf",
            FilePath = "/fake/path/rules.pdf",
            ContentType = "application/pdf",
            FileSizeBytes = 1024,
            UploadedByUserId = Guid.NewGuid(),
            ProcessingState = "Ready",
            UploadedAt = DateTime.UtcNow,
            ExtractedText = string.Join(' ', Enumerable.Repeat("Buy one good, then pass the market card.", 20)),
        };
        _db.PdfDocuments.Add(pdf);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return pdf;
    }

    private static float[] Vector() => [0.1f, 0.2f, 0.3f];
}
