using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// #5280: the chat panel polled <c>GET /knowledge-base/{gameId}/status</c> every 2 s until the most recent PDF was
/// Completed or Failed, so a PDF that stays in between (the demo seed's rows, another user's upload) kept it polling for
/// as long as it was open. The status now also says how many PDFs the caller's answers can read
/// (<c>IndexedDocumentCount</c>, the criterion of the library and of the catalog flag) and whether a question would be
/// refused now (<c>ReadinessErrorCode</c>, the rule the answers apply): a client stops polling when nothing it waits for
/// is in progress.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5280")]
public sealed class GetKnowledgeBaseStatusReadinessTests : IDisposable
{
    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();
    private readonly GetKnowledgeBaseStatusQueryHandler _handler;
    private readonly Guid _me = Guid.NewGuid();
    private readonly Guid _someoneElse = Guid.NewGuid();
    private readonly Guid _game = Guid.NewGuid();

    public GetKnowledgeBaseStatusReadinessTests()
    {
        _handler = new GetKnowledgeBaseStatusQueryHandler(
            _db,
            new RagAccessService(_db),
            NullLogger<GetKnowledgeBaseStatusQueryHandler>.Instance);
        _db.SharedGames.Add(new SharedGameEntity
        {
            Id = _game,
            Title = "Wingspan",
            IsRagPublic = true, // anyone may ask about it (RagAccessService rule 2)
            CreatedAt = DateTime.UtcNow,
        });
        _db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private Task<Api.BoundedContexts.KnowledgeBase.Application.DTOs.KnowledgeBaseStatusDto?> StatusAsync() =>
        _handler.Handle(new GetKnowledgeBaseStatusQuery(_game, _me, "User", IsPrivateGame: false), CancellationToken.None);

    [Fact]
    public async Task AnotherUsersPrivateUploadStillProcessing_DoesNotKeepMeWaiting()
    {
        // The most recent PDF is someone else's private upload, mid-way: its state is what Status shows, but my
        // answers do not read it, so nothing I wait for is in progress.
        await AddPdfAsync(_someoneElse, isPublic: true, "Ready", index: ("completed", 4), minutesAgo: 60);
        await AddPdfAsync(_someoneElse, isPublic: false, "Embedding", index: null, minutesAgo: 1);

        var status = await StatusAsync();

        status!.Status.Should().Be("Embedding", "Status is still the most recent PDF's, for the upload indicators");
        status.ReadinessErrorCode.Should().BeNull();
        status.IndexedDocumentCount.Should().Be(1);
    }

    [Fact]
    public async Task MyOwnUploadStillProcessing_IsWhatIWaitFor()
    {
        await AddPdfAsync(_someoneElse, isPublic: true, "Ready", index: ("completed", 4), minutesAgo: 60);
        await AddPdfAsync(_me, isPublic: false, "Chunking", index: null, minutesAgo: 1);

        var status = await StatusAsync();

        status!.ReadinessErrorCode.Should().Be("DOCUMENT_PROCESSING");
        status.IndexedDocumentCount.Should().Be(1);
    }

    [Fact]
    public async Task AQueuedReindex_WithItsIndexStillThere_DoesNotKeepMeWaiting()
    {
        // #5288: the PDF is back to Pending, its completed index still answers.
        await AddPdfAsync(_someoneElse, isPublic: true, "Pending", index: ("completed", 4), minutesAgo: 1);

        var status = await StatusAsync();

        status!.ReadinessErrorCode.Should().BeNull();
        status.IndexedDocumentCount.Should().Be(1);
    }

    [Fact]
    public async Task EveryPdfIReadFailed_IsDocumentsFailed()
    {
        await AddPdfAsync(_someoneElse, isPublic: true, "Failed", index: null, minutesAgo: 10);
        await AddPdfAsync(_someoneElse, isPublic: false, "Ready", index: ("completed", 4), minutesAgo: 5);

        var status = await StatusAsync();

        status!.ReadinessErrorCode.Should().Be("DOCUMENTS_FAILED");
        status.IndexedDocumentCount.Should().Be(0, "another user's private index does not answer me");
    }

    [Fact]
    public async Task TheIndexedCount_IsWhatMyAnswersRead()
    {
        await AddPdfAsync(_someoneElse, isPublic: true, "Ready", index: ("completed", 4), minutesAgo: 50);
        await AddPdfAsync(_me, isPublic: false, "Ready", index: ("completed", 2), minutesAgo: 40);
        await AddPdfAsync(_someoneElse, isPublic: false, "Ready", index: ("completed", 3), minutesAgo: 30);
        await AddPdfAsync(_someoneElse, isPublic: true, "Ready", index: ("completed", 0), minutesAgo: 20);
        await AddPdfAsync(_someoneElse, isPublic: true, "Ready", index: null, minutesAgo: 10);

        var status = await StatusAsync();

        status!.IndexedDocumentCount.Should().Be(2, "the public indexed one and my own; not another's private one, nor an index with no chunk, nor a PDF with no index");
        status.ReadinessErrorCode.Should().BeNull();
    }

    [Fact]
    public async Task AGameWithNoPdf_HasNothingToWaitFor()
    {
        var status = await StatusAsync();

        status!.Status.Should().Be("Pending");
        status.ReadinessErrorCode.Should().BeNull();
        status.IndexedDocumentCount.Should().Be(0);
    }

    [Fact]
    public async Task APrivateGame_ReadsItsOwnPdfs()
    {
        // The owner's private game: its PDFs sit under PrivateGameId, and they are the owner's.
        var privateGame = Guid.NewGuid();
        _db.PrivateGames.Add(new Api.Infrastructure.Entities.UserLibrary.PrivateGameEntity
        {
            Id = privateGame,
            Title = "House rules",
            OwnerId = _me,
            Source = Api.BoundedContexts.UserLibrary.Domain.Enums.PrivateGameSource.Manual,
        });
        await _db.SaveChangesAsync();
        await AddPdfAsync(_me, isPublic: false, "Ready", index: ("completed", 4), minutesAgo: 60, privateGameId: privateGame);
        await AddPdfAsync(_me, isPublic: false, "Extracting", index: null, minutesAgo: 1, privateGameId: privateGame);

        var status = await _handler.Handle(
            new GetKnowledgeBaseStatusQuery(privateGame, _me, "User", IsPrivateGame: true), CancellationToken.None);

        status!.IndexedDocumentCount.Should().Be(1);
        status.ReadinessErrorCode.Should().Be("DOCUMENT_PROCESSING");
    }

    private async Task AddPdfAsync(
        Guid uploader, bool isPublic, string state, (string Status, int Chunks)? index, int minutesAgo, Guid? privateGameId = null)
    {
        var pdfId = Guid.NewGuid();
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = privateGameId is null ? _game : null,
            PrivateGameId = privateGameId,
            FileName = $"rules-{pdfId:N}.pdf",
            FilePath = $"/uploads/{pdfId:N}.pdf",
            FileSizeBytes = 1024,
            ContentType = "application/pdf",
            UploadedByUserId = uploader,
            UploadedAt = DateTime.UtcNow.AddMinutes(-minutesAgo),
            ProcessingState = state,
            IsPublic = isPublic,
            Language = "en",
        });
        if (index is { } vector)
        {
            _db.VectorDocuments.Add(new VectorDocumentEntity
            {
                Id = Guid.NewGuid(),
                PdfDocumentId = pdfId,
                SharedGameId = privateGameId is null ? _game : null,
                ChunkCount = vector.Chunks,
                IndexingStatus = vector.Status,
                IndexedAt = DateTime.UtcNow,
                EmbeddingModel = "test-model",
                EmbeddingDimensions = 768,
            });
        }

        await _db.SaveChangesAsync();
    }
}
