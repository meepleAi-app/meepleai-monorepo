using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Services;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace Api.Tests.Integration.KnowledgeBase;

/// <summary>
/// #5281 (ADR-101) — a PDF reaches an answer when it is public, or when the one asking uploaded it. The retrieval
/// filtered by game only, so a user's private upload on a catalog game answered everyone, while the KB views refused to
/// show it to them. The rule is in the SQL of every arm, before the LIMIT, so it needs Postgres: the game here has a
/// public PDF of the staff (<c>P_pub</c>) and a private PDF of a user U (<c>P_priv</c>), and V is another user.
/// </summary>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5281")]
public sealed class PdfVisibilityRetrievalIntegrationTests : IAsyncLifetime
{
    private const int Dims = 768;
    private const string Question = "How do conservation projects score?";
    private const string PublicText = "Conservation projects score points on the conservation track.";
    // The private passage repeats the words of the question, so it ranks first on the lexical arm too: the tests on the
    // LIMIT need it ahead of the public one, or they would pass with the filter after the LIMIT as well.
    private const string PrivateText =
        "Conservation projects score points: in the house variant conservation projects score twice.";

    private readonly SharedTestcontainersFixture _fixture;
    private string _databaseName = string.Empty;
    private MeepleAiDbContext? _dbContext;
    private ServiceProvider? _serviceProvider;

    private Guid _staff;
    private Guid _owner;    // U, who uploaded the private PDF
    private Guid _stranger; // V
    private Guid _gameId;
    private Guid _publicPdf;
    private Guid _privatePdf;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public PdfVisibilityRetrievalIntegrationTests(SharedTestcontainersFixture fixture)
    {
        _fixture = fixture;
    }

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_pdf_visibility_{Guid.NewGuid():N}";
        var connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);

        var services = IntegrationServiceCollectionBuilder.CreateBase(connectionString);
        services.AddScoped<IVectorStoreAdapter, PgVectorStoreAdapter>();
        _serviceProvider = services.BuildServiceProvider();
        _dbContext = _serviceProvider.GetRequiredService<MeepleAiDbContext>();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await _dbContext.Database.MigrateAsync(Ct);
                break;
            }
            catch (NpgsqlException) when (attempt < 2)
            {
                await Task.Delay(500, Ct);
            }
        }

        _staff = await AddUserAsync("staff");
        _owner = await AddUserAsync("owner");
        _stranger = await AddUserAsync("stranger");
        _gameId = await AddGameAsync();
        // The private passage is the closer one to the question: with a filter applied after the LIMIT it would push the
        // public one out of a top-1 for everyone else.
        _publicPdf = await AddIndexedPdfAsync(_staff, isPublic: true, PublicText, primary: 0.9f);
        _privatePdf = await AddIndexedPdfAsync(_owner, isPublic: false, PrivateText, primary: 1f);
    }

    public async ValueTask DisposeAsync()
    {
        if (_dbContext is not null)
            await _dbContext.DisposeAsync();
        if (_serviceProvider is not null)
            await _serviceProvider.DisposeAsync();
        if (!string.IsNullOrEmpty(_databaseName))
        {
            try { await _fixture.DropIsolatedDatabaseAsync(_databaseName); }
            catch { /* best-effort cleanup */ }
        }
    }

    // --- Vector arm -------------------------------------------------------------------------------

    [Fact]
    public async Task VectorArm_AnotherUser_GetsThePublicPdf_NotSomeoneElsesPrivateOne()
    {
        (await VectorPdfsAsync(PdfViewer.User(_stranger))).Should().BeEquivalentTo([_publicPdf]);
    }

    [Fact]
    public async Task VectorArm_TheUploader_GetsTheirPrivatePdf_AndThePublicOne()
    {
        (await VectorPdfsAsync(PdfViewer.User(_owner))).Should().BeEquivalentTo([_publicPdf, _privatePdf]);
    }

    [Fact]
    public async Task VectorArm_NobodyAsking_GetsThePublicPdfsOnly()
    {
        (await VectorPdfsAsync(PdfViewer.PublicOnly)).Should().BeEquivalentTo([_publicPdf]);
    }

    [Fact]
    public async Task VectorArm_TheFilterIsBeforeTheLimit_SoAPrivatePassageDoesNotPushThePublicOneOut()
    {
        (await VectorPdfsAsync(PdfViewer.User(_stranger), topK: 1)).Should().BeEquivalentTo([_publicPdf],
            "the private passage is the closer one; filtered after the LIMIT, the top 1 would be empty for everyone else");
    }

    [Fact]
    public async Task VectorArm_TheUnscoredSearch_AppliesTheSameRule()
    {
        var store = _serviceProvider!.GetRequiredService<IVectorStoreAdapter>();
        var found = await store.SearchAsync(_gameId, QueryVector(), 10, 0.1, PdfViewer.User(_stranger), cancellationToken: Ct);

        found.Select(e => e.TextContent).Should().BeEquivalentTo([PublicText]);
    }

    [Fact]
    public async Task VectorArm_TheSearchAcrossGames_AppliesTheSameRule()
    {
        var store = _serviceProvider!.GetRequiredService<IVectorStoreAdapter>();
        var found = await store.SearchByMultipleGameIdsAsync(
            [_gameId], QueryVector(), 10, 0.1, PdfViewer.User(_stranger), cancellationToken: Ct);

        found.Select(e => e.TextContent).Should().BeEquivalentTo([PublicText]);
    }

    [Fact]
    public async Task VectorArm_AGameWithOnlySomeoneElsesPrivatePdf_AnswersThemNothing()
    {
        var otherGame = await AddGameAsync();
        await AddIndexedPdfAsync(_owner, isPublic: false, PrivateText, primary: 1f, gameId: otherGame);

        var store = _serviceProvider!.GetRequiredService<IVectorStoreAdapter>();
        var found = await store.SearchWithScoresAsync(otherGame, QueryVector(), 10, 0.1, PdfViewer.User(_stranger), cancellationToken: Ct);

        found.Should().BeEmpty("an empty set of readable PDFs is zero results, not «no filter»");
    }

    // --- Keyword arm ------------------------------------------------------------------------------

    [Fact]
    public async Task KeywordArm_AnotherUser_GetsThePublicPdf_NotSomeoneElsesPrivateOne()
    {
        (await KeywordPdfsAsync(PdfViewer.User(_stranger))).Should().BeEquivalentTo([_publicPdf]);
    }

    [Fact]
    public async Task KeywordArm_TheUploader_GetsTheirPrivatePdf_AndThePublicOne()
    {
        (await KeywordPdfsAsync(PdfViewer.User(_owner))).Should().BeEquivalentTo([_publicPdf, _privatePdf]);
    }

    [Fact]
    public async Task KeywordArm_TheFilterIsBeforeTheLimit()
    {
        (await KeywordPdfsAsync(PdfViewer.User(_stranger), limit: 1)).Should().BeEquivalentTo([_publicPdf]);
    }

    // --- Full-text search of the in-session answer ------------------------------------------------

    [Fact]
    public async Task FullTextSearch_AnotherUser_GetsThePublicPdf_NotSomeoneElsesPrivateOne()
    {
        var search = new TextChunkSearchService(_dbContext!, NullLogger<TextChunkSearchService>.Instance);

        var found = await search.FullTextSearchAsync(_gameId, "conservation projects score", 10, PdfViewer.User(_stranger), Ct);

        found.Select(m => m.PdfDocumentId).Distinct().Should().BeEquivalentTo([_publicPdf]);
    }

    [Fact]
    public async Task FullTextSearch_TheUploader_GetsTheirPrivatePdf()
    {
        var search = new TextChunkSearchService(_dbContext!, NullLogger<TextChunkSearchService>.Instance);

        var found = await search.FullTextSearchAsync(_gameId, "conservation projects score", 10, PdfViewer.User(_owner), Ct);

        found.Select(m => m.PdfDocumentId).Distinct().Should().BeEquivalentTo([_publicPdf, _privatePdf]);
    }

    // --- #5289: a PDF taken out of the search -----------------------------------------------------
    // SetActiveForRagCommand promised «excluded from search» and no search read the flag. Taken out, a PDF answers
    // nobody — its uploader included, on every arm; put back, it answers again.

    [Fact]
    public async Task APdfTakenOutOfTheSearch_AnswersNobody_OnEveryArm()
    {
        await SetActiveForRagAsync(_publicPdf, false);
        await SetActiveForRagAsync(_privatePdf, false);
        var store = _serviceProvider!.GetRequiredService<IVectorStoreAdapter>();
        var fullText = new TextChunkSearchService(_dbContext!, NullLogger<TextChunkSearchService>.Instance);

        foreach (var viewer in new[] { PdfViewer.User(_owner), PdfViewer.User(_stranger), PdfViewer.PublicOnly })
        {
            (await VectorPdfsAsync(viewer)).Should().BeEmpty(viewer.ToString());
            (await store.SearchAsync(_gameId, QueryVector(), 10, 0.1, viewer, cancellationToken: Ct)).Should().BeEmpty();
            (await store.SearchByMultipleGameIdsAsync([_gameId], QueryVector(), 10, 0.1, viewer, cancellationToken: Ct))
                .Should().BeEmpty();
            (await KeywordPdfsAsync(viewer)).Should().BeEmpty(viewer.ToString());
            (await fullText.FullTextSearchAsync(_gameId, "conservation projects score", 10, viewer, Ct)).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task APdfTakenOut_LeavesTheOthersAnswering_AndPutBackItAnswersAgain()
    {
        await SetActiveForRagAsync(_privatePdf, false);

        (await VectorPdfsAsync(PdfViewer.User(_owner))).Should().BeEquivalentTo([_publicPdf]);
        (await KeywordPdfsAsync(PdfViewer.User(_owner))).Should().BeEquivalentTo([_publicPdf]);

        await SetActiveForRagAsync(_privatePdf, true);

        (await VectorPdfsAsync(PdfViewer.User(_owner))).Should().BeEquivalentTo([_publicPdf, _privatePdf]);
        (await KeywordPdfsAsync(PdfViewer.User(_owner))).Should().BeEquivalentTo([_publicPdf, _privatePdf]);
    }

    [Fact]
    public async Task APdfTakenOut_IsNotBeforeTheLimit_SoItDoesNotPushAnActiveOneOut()
    {
        // The private passage ranks first; taken out, it must not take the only slot.
        await SetActiveForRagAsync(_privatePdf, false);

        (await VectorPdfsAsync(PdfViewer.User(_owner), topK: 1)).Should().BeEquivalentTo([_publicPdf]);
        (await KeywordPdfsAsync(PdfViewer.User(_owner), limit: 1)).Should().BeEquivalentTo([_publicPdf]);
    }

    // --- Support ----------------------------------------------------------------------------------

    private async Task SetActiveForRagAsync(Guid pdfId, bool isActive)
    {
        await _dbContext!.PdfDocuments
            .Where(p => p.Id == pdfId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActiveForRag, isActive), Ct);
    }

    private async Task<List<Guid>> VectorPdfsAsync(PdfViewer viewer, int topK = 10)
    {
        var store = _serviceProvider!.GetRequiredService<IVectorStoreAdapter>();
        var found = await store.SearchWithScoresAsync(_gameId, QueryVector(), topK, 0.1, viewer, cancellationToken: Ct);
        return found.Select(s => s.Embedding.PdfDocumentId).Distinct().ToList();
    }

    private async Task<List<Guid>> KeywordPdfsAsync(PdfViewer viewer, int limit = 10)
    {
        var service = new KeywordSearchService(_dbContext!, NullLogger<KeywordSearchService>.Instance);
        var found = await service.SearchAsync(Question, _gameId, viewer, limit, cancellationToken: Ct);
        return found.Select(r => Guid.Parse(r.PdfDocumentId)).Distinct().ToList();
    }

    private async Task<Guid> AddUserAsync(string name)
    {
        var id = Guid.NewGuid();
        _dbContext!.Users.Add(new UserEntity { Id = id, Email = $"{name}-{id:N}@test.local", CreatedAt = DateTime.UtcNow });
        await _dbContext.SaveChangesAsync(Ct);
        return id;
    }

    private async Task<Guid> AddGameAsync()
    {
        var game = new SharedGameEntity
        {
            Id = Guid.NewGuid(),
            Title = "Visibility Test Game",
            YearPublished = 2024,
            Description = string.Empty,
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            MinPlayers = 1,
            MaxPlayers = 4,
            PlayingTimeMinutes = 60,
            MinAge = 10,
            Status = 1,
            CreatedBy = _staff,
            CreatedAt = DateTime.UtcNow,
        };
        _dbContext!.SharedGames.Add(game);
        await _dbContext.SaveChangesAsync(Ct);
        return game.Id;
    }

    private async Task<Guid> AddIndexedPdfAsync(Guid uploader, bool isPublic, string text, float primary, Guid? gameId = null)
    {
        var game = gameId ?? _gameId;
        var pdfId = Guid.NewGuid();
        _dbContext!.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            FileName = $"rules-{pdfId:N}.pdf",
            FilePath = $"/tmp/rules-{pdfId:N}.pdf",
            FileSizeBytes = 2048,
            ContentType = "application/pdf",
            UploadedByUserId = uploader,
            UploadedAt = DateTime.UtcNow,
            ProcessingState = "Ready",
            ProcessedAt = DateTime.UtcNow,
            SharedGameId = game,
            IsPublic = isPublic,
            Language = "en",
        });
        var chunkId = Guid.NewGuid();
        _dbContext.TextChunks.Add(new TextChunkEntity
        {
            Id = chunkId,
            PdfDocumentId = pdfId,
            GameId = game,
            SharedGameId = game,
            ChunkIndex = 0,
            PageNumber = 1,
            Content = text,
            CharacterCount = text.Length,
            Level = 0,
            ParentChunkId = null,
            CreatedAt = DateTime.UtcNow,
        });
        var vectorDocumentId = Guid.NewGuid();
        _dbContext.VectorDocuments.Add(new VectorDocumentEntity
        {
            Id = vectorDocumentId,
            GameId = game,
            PdfDocumentId = pdfId,
            ChunkCount = 1,
            TotalCharacters = text.Length,
            IndexingStatus = "completed",
            IndexedAt = DateTime.UtcNow,
            EmbeddingModel = "test-model",
            EmbeddingDimensions = Dims,
        });
        await _dbContext.SaveChangesAsync(Ct);

        var conn = _dbContext.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync(Ct);
        await using var cmd = (NpgsqlCommand)conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO pgvector_embeddings
                (id, vector_document_id, game_id, text_content, vector, model,
                 chunk_index, page_number, created_at, lang, is_translation, role_tags, source_chunk_id)
            VALUES
                (@id, @vdId, @gameId, @text, @vec, 'test-model', 0, 1, NOW(), 'en', false, 0, @sourceChunkId)
            """;
        cmd.Parameters.AddWithValue("@id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("@vdId", vectorDocumentId);
        cmd.Parameters.AddWithValue("@gameId", game);
        cmd.Parameters.AddWithValue("@text", text);
        cmd.Parameters.AddWithValue("@vec", new Pgvector.Vector(MakeVector(primary)));
        cmd.Parameters.AddWithValue("@sourceChunkId", chunkId);
        await cmd.ExecuteNonQueryAsync(Ct);

        return pdfId;
    }

    private static Vector QueryVector() => new(MakeVector(1f));

    /// <summary>A unit-ish vector: <paramref name="primary"/> on the first axis, the rest on the second.</summary>
    private static float[] MakeVector(float primary)
    {
        var values = new float[Dims];
        values[0] = primary;
        values[1] = MathF.Sqrt(Math.Max(0f, 1f - (primary * primary)));
        return values;
    }
}
