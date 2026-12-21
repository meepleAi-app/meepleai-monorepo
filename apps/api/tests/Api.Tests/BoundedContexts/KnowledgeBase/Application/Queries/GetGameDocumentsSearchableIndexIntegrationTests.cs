using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetGameDocuments;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// #5288: the documents of a game as <c>GET /api/v1/knowledge-base/{gameId}/documents</c> lists them. For a user the list
/// stands for what the answers read: the chat tab mounts only when a document is <c>indexed</c>, and the chat's document
/// filter offers these documents. So a user gets the PDFs they may read (public, or their own upload, #5281) that are
/// active for RAG, and a document is <c>indexed</c> when its index is searchable (<c>KbIndex</c>: completed, at least one
/// chunk), whatever the PDF's processing state. An admin keeps the pipeline view of the KB explorer: every PDF, the status
/// of its index as written.
/// </summary>
/// <remarks>
/// <para>
/// Before #5288 a user saw <c>indexed</c> for every completed index, an empty one included, and was offered the PDFs taken
/// out of the search (#5289): the chat mounted, and its answers had nothing to read.
/// </para>
/// <para>On Postgres because the rule is a subquery EF inlines into the projection: EF InMemory does not prove its translation.</para>
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5288")]
public sealed class GetGameDocumentsSearchableIndexIntegrationTests : IAsyncLifetime
{
    /// <summary>Who uploaded a PDF, for the <see cref="InlineDataAttribute"/> rows.</summary>
    public enum Uploader
    {
        Me,
        Other,
    }

    private readonly SharedTestcontainersFixture _fixture;
    private string _databaseName = string.Empty;
    private MeepleAiDbContext _db = null!;
    private ServiceProvider _serviceProvider = null!;

    /// <summary>The user asking.</summary>
    private readonly Guid _me = Guid.NewGuid();

    /// <summary>Another user, who uploads PDFs on the same game.</summary>
    private readonly Guid _other = Guid.NewGuid();

    /// <summary>The catalog game whose documents are asked for.</summary>
    private readonly Guid _gameId = Guid.NewGuid();

    /// <summary>Another catalog game.</summary>
    private readonly Guid _otherGameId = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public GetGameDocumentsSearchableIndexIntegrationTests(SharedTestcontainersFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_gamedocs_{Guid.NewGuid():N}";
        var conn = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);

        _serviceProvider = IntegrationServiceCollectionBuilder.CreateBase(conn).BuildServiceProvider();
        _db = _serviceProvider.GetRequiredService<MeepleAiDbContext>();
        await _db.Database.MigrateAsync(Ct);

        foreach (var (id, mail) in new[] { (_me, "me-gamedocs@meepleai.dev"), (_other, "other-gamedocs@meepleai.dev") })
        {
            _db.Users.Add(new UserEntity
            {
                Id = id,
                Email = mail,
                DisplayName = mail,
                Role = "User",
                Tier = "Free",
                CreatedAt = DateTime.UtcNow,
            });
        }

        foreach (var (id, title) in new[] { (_gameId, "The game"), (_otherGameId, "Another game") })
        {
            _db.SharedGames.Add(new SharedGameEntity
            {
                Id = id,
                Title = title,
                YearPublished = 2024,
                MinPlayers = 2,
                MaxPlayers = 4,
                PlayingTimeMinutes = 60,
                CreatedAt = DateTime.UtcNow,
            });
        }

        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _serviceProvider.DisposeAsync();
        if (!string.IsNullOrEmpty(_databaseName))
        {
            try { await _fixture.DropIsolatedDatabaseAsync(_databaseName); } catch { /* ignore */ }
        }
    }

    /// <summary>
    /// The rule on one PDF of the game, for a user. <paramref name="expectedStatus"/> null means the PDF is not listed.
    /// The PDF's processing state does not decide: a queued reindex leaves it <c>Pending</c>, a failed one <c>Failed</c>,
    /// and the old index still answers. Rows 2, 3 and 11 changed with #5288.
    /// </summary>
    [Theory]
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 3, true, "indexed")]    // a public searchable PDF
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 0, true, "failed")]     // an empty index
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 3, false, null)]        // taken out of the search (#5289)
    [InlineData(Uploader.Other, true, "Pending", KbIndex.CompletedStatus, 3, true, "indexed")]  // a queued reindex
    [InlineData(Uploader.Other, true, "Failed", KbIndex.CompletedStatus, 3, true, "indexed")]   // a failed reindex
    [InlineData(Uploader.Other, true, "Ready", "processing", 3, true, "processing")]            // an index being written
    [InlineData(Uploader.Other, true, "Pending", "pending", 0, true, "processing")]             // an index not started
    [InlineData(Uploader.Other, true, "Ready", "failed", 3, true, "failed")]                    // a failed index
    [InlineData(Uploader.Other, false, "Ready", KbIndex.CompletedStatus, 3, true, null)]        // someone else's private upload
    [InlineData(Uploader.Me, false, "Ready", KbIndex.CompletedStatus, 3, true, "indexed")]      // my own private upload
    [InlineData(Uploader.Me, false, "Ready", KbIndex.CompletedStatus, 3, false, null)]          // mine, taken out of the search
    public async Task ForAUser_ADocumentIsIndexed_WhenItsIndexIsSearchable_AndListedWhenTheAnswersMayReadIt(
        Uploader uploader,
        bool isPublic,
        string state,
        string indexStatus,
        int chunks,
        bool isActiveForRag,
        string? expectedStatus)
    {
        var vectorDocumentId = await SeedPdfAsync(
            uploader == Uploader.Me ? _me : _other, _gameId, isPublic, state, indexStatus, chunks, isActiveForRag);

        var documents = await DocumentsAsync(_me, userIsAdmin: false);

        if (expectedStatus is null)
        {
            documents.Should().BeEmpty("the chat must not offer a document its answers cannot read");
        }
        else
        {
            documents.Should().ContainSingle().Which.Should().Match<GameDocumentDto>(
                d => d.Id == vectorDocumentId && d.Status == expectedStatus);
        }
    }

    /// <summary>
    /// The admin KB explorer reads the same route: a moderation view of the pipeline (ADR-101 §8), unchanged by #5288. Every
    /// PDF of the game, another user's private one and one taken out of the search included, with the status of its index
    /// as written — an empty completed index is <c>indexed</c> there.
    /// </summary>
    [Theory]
    [InlineData(false, "Ready", KbIndex.CompletedStatus, 3, false, "indexed")] // private, taken out of the search
    [InlineData(true, "Ready", KbIndex.CompletedStatus, 0, true, "indexed")]   // an empty index
    [InlineData(true, "Pending", KbIndex.CompletedStatus, 3, false, "indexed")] // a queued reindex, taken out
    [InlineData(true, "Ready", "processing", 3, false, "processing")]         // an index being written, taken out
    [InlineData(true, "Ready", "failed", 3, false, "failed")]                 // a failed index, taken out
    public async Task ForAnAdmin_TheListIsThePipelineView_Unchanged(
        bool isPublic,
        string state,
        string indexStatus,
        int chunks,
        bool isActiveForRag,
        string expectedStatus)
    {
        var vectorDocumentId = await SeedPdfAsync(_other, _gameId, isPublic, state, indexStatus, chunks, isActiveForRag);

        var documents = await DocumentsAsync(_me, userIsAdmin: true);

        documents.Should().ContainSingle().Which.Should().Match<GameDocumentDto>(
            d => d.Id == vectorDocumentId && d.Status == expectedStatus);
    }

    /// <summary>
    /// Each document's status is its own PDF's index, not the game's: next to a searchable PDF, an empty index stays
    /// <c>failed</c>. The list keeps its order (latest index first) and stays on the game asked for.
    /// </summary>
    [Fact]
    public async Task EachDocument_IsJudgedByItsOwnIndex_InTheOrderOfIndexing()
    {
        var searchable = await SeedPdfAsync(_other, _gameId, isPublic: true, chunks: 30, indexedAt: Utc(2026, 1, 1));
        var empty = await SeedPdfAsync(_other, _gameId, isPublic: true, chunks: 0, indexedAt: Utc(2026, 3, 1));
        var mine = await SeedPdfAsync(_me, _gameId, isPublic: false, state: "Pending", chunks: 5, indexedAt: Utc(2026, 2, 1));
        await SeedPdfAsync(_other, _otherGameId, isPublic: true, chunks: 7, indexedAt: Utc(2026, 4, 1));

        var documents = await DocumentsAsync(_me, userIsAdmin: false);

        documents.Select(d => (d.Id, d.Status)).Should().Equal(
            (empty, "failed"),
            (mine, "indexed"),
            (searchable, "indexed"));
    }

    /// <summary>The other fields of a document are those of its PDF and its index, as before #5288.</summary>
    [Fact]
    public async Task ADocument_CarriesItsPdfsTitlePagesCategoryAndVersion()
    {
        var indexedAt = Utc(2026, 6, 7);
        var vectorDocumentId = await SeedPdfAsync(
            _other, _gameId, isPublic: true, indexedAt: indexedAt, fileName: "rules-v2.pdf", pageCount: 24,
            category: "Expansion", versionLabel: "2nd edition");

        var document = (await DocumentsAsync(_me, userIsAdmin: false)).Should().ContainSingle().Subject;

        document.Should().Be(new GameDocumentDto(
            vectorDocumentId, "rules-v2.pdf", "indexed", 24, indexedAt, "Expansion", "2nd edition"));
    }

    private Task<IReadOnlyList<GameDocumentDto>> DocumentsAsync(Guid userId, bool userIsAdmin) =>
        new GetGameDocumentsHandler(_db, NullLogger<GetGameDocumentsHandler>.Instance)
            .Handle(new GetGameDocumentsQuery(_gameId, userId, userIsAdmin), Ct);

    private static DateTime Utc(int year, int month, int day) => new(year, month, day, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// A PDF of a catalog game and its vector_document, written the way <c>IndexPdfCommandHandler</c> writes it: the
    /// catalog game in <c>GameId</c> and <c>SharedGameId</c>. Returns the vector_document's id, which the list reports as
    /// <c>Id</c>.
    /// </summary>
    private async Task<Guid> SeedPdfAsync(
        Guid uploader,
        Guid sharedGameId,
        bool isPublic,
        string state = "Ready",
        string indexStatus = KbIndex.CompletedStatus,
        int chunks = 3,
        bool isActiveForRag = true,
        DateTime? indexedAt = null,
        string? fileName = null,
        int pageCount = 12,
        string category = "Rulebook",
        string? versionLabel = null)
    {
        var pdfId = Guid.NewGuid();
        var vectorDocumentId = Guid.NewGuid();
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = sharedGameId,
            UploadedByUserId = uploader,
            IsPublic = isPublic,
            IsActiveForRag = isActiveForRag,
            FileName = fileName ?? $"rules-{pdfId:N}.pdf",
            FilePath = $"/test/rules-{pdfId:N}.pdf",
            FileSizeBytes = 1024,
            ContentType = "application/pdf",
            ContentHash = $"hash-{pdfId:N}",
            UploadedAt = DateTime.UtcNow,
            ProcessingState = state,
            PageCount = pageCount,
            DocumentCategory = category,
            VersionLabel = versionLabel,
        });

        _db.VectorDocuments.Add(new VectorDocumentEntity
        {
            Id = vectorDocumentId,
            GameId = sharedGameId,
            SharedGameId = sharedGameId,
            PdfDocumentId = pdfId,
            ChunkCount = chunks,
            TotalCharacters = chunks * 100,
            IndexingStatus = indexStatus,
            IndexedAt = indexedAt ?? DateTime.UtcNow,
            EmbeddingModel = "test-model",
            EmbeddingDimensions = 1024,
        });

        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();
        return vectorDocumentId;
    }
}
