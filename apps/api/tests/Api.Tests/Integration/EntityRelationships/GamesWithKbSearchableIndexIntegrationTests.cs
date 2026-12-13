using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.BoundedContexts.EntityRelationships.Domain.Aggregates;
using Api.BoundedContexts.EntityRelationships.Domain.Enums;
using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.EntityRelationships;

/// <summary>
/// #5288: in the chat's game picker (<c>GET /users/{userId}/games/with-kb</c>) a rulebook is "ready" when its index is
/// searchable (<c>KbIndex</c>: a completed vector_document with at least one chunk, of a PDF active for RAG), not when
/// the PDF's processing state is <c>Ready</c>. A queued reindex (the PDF back to <c>Pending</c>) and a failed one (left
/// <c>Failed</c>) keep the old index, which the answers read; a <c>Ready</c> PDF with no index, or an empty one, has
/// nothing to answer from. A PDF taken out of the search (#5289) is not offered, and the readiness of a game is the
/// readiness of the PDFs its user may read (#5281, ADR-101).
/// </summary>
/// <remarks>
/// On Postgres because the index is a subquery inlined into the join: EF InMemory does not prove its translation.
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5288")]
public sealed class GamesWithKbSearchableIndexIntegrationTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private string _databaseName = string.Empty;
    private MeepleAiDbContext _db = null!;
    private ServiceProvider _serviceProvider = null!;

    private readonly Guid _gameId = Guid.NewGuid();
    private readonly Guid _me = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private static readonly DateTime ProcessedAt = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime IndexedAt = new(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public GamesWithKbSearchableIndexIntegrationTests(SharedTestcontainersFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_withkbidx_{Guid.NewGuid():N}";
        var conn = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);

        _serviceProvider = IntegrationServiceCollectionBuilder.CreateBase(conn).BuildServiceProvider();
        _db = _serviceProvider.GetRequiredService<MeepleAiDbContext>();
        await _db.Database.MigrateAsync(Ct);

        foreach (var (id, mail) in new[] { (_me, "me-withkbidx@meepleai.dev"), (_other, "other-withkbidx@meepleai.dev") })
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
            _db.UserLibraryEntries.Add(new UserLibraryEntryEntity
            {
                Id = Guid.NewGuid(),
                UserId = id,
                SharedGameId = _gameId,
                OwnershipDeclaredAt = DateTime.UtcNow,
            });
        }

        _db.SharedGames.Add(new SharedGameEntity
        {
            Id = _gameId,
            Title = "A game with an index",
            YearPublished = 2024,
            MinPlayers = 2,
            MaxPlayers = 4,
            PlayingTimeMinutes = 60,
            CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(Ct);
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
    /// A rulebook of the game, linked Game→KbCard by its uploader, with an index when <paramref name="indexStatus"/> is
    /// set.
    /// </summary>
    private async Task<Guid> SeedRulebookAsync(
        Guid uploader,
        PdfProcessingState state,
        string? indexStatus,
        int chunks,
        bool isPublic = true,
        bool isActiveForRag = true)
    {
        var pdfId = Guid.NewGuid();
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = _gameId,
            UploadedByUserId = uploader,
            FileName = $"rules-{pdfId:N}.pdf",
            FilePath = $"/test/rules-{pdfId:N}.pdf",
            FileSizeBytes = 1024,
            UploadedAt = DateTime.UtcNow,
            // As the writers leave it: a queued reindex clears ProcessedAt, a failed run stamps it with the failure.
            ProcessedAt = state == PdfProcessingState.Pending ? null : ProcessedAt,
            ContentHash = $"hash-{pdfId:N}",
            ProcessingState = state.ToString(),
            IsPublic = isPublic,
            IsActiveForRag = isActiveForRag,
        });
        if (indexStatus is not null)
        {
            _db.VectorDocuments.Add(new VectorDocumentEntity
            {
                Id = Guid.NewGuid(),
                GameId = _gameId,
                SharedGameId = _gameId,
                PdfDocumentId = pdfId,
                ChunkCount = chunks,
                TotalCharacters = chunks * 100,
                IndexingStatus = indexStatus,
                IndexedAt = IndexedAt,
                EmbeddingModel = "test-model",
                EmbeddingDimensions = 1024,
            });
        }

        _db.EntityLinks.Add(EntityLink.Create(
            MeepleEntityType.Game, _gameId, MeepleEntityType.KbCard, pdfId,
            EntityLinkType.RelatedTo, EntityLinkScope.User, uploader));
        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();
        return pdfId;
    }

    private Task<IReadOnlyList<GameWithKbDto>> AskAsAsync(Guid userId) =>
        new GetGamesWithKbQueryHandler(_db).Handle(new GetGamesWithKbQuery(userId), Ct);

    /// <summary>
    /// The rulebook's status, and the game's, from its index and then its state. Rows 1-5 were wrong before #5288: the
    /// state decided, so a Ready PDF with nothing to search was "ready", and an indexed PDF being reindexed was not. A
    /// Ready PDF with no index, or an empty one, has nothing under way: "failed", as the chat's documents say of an
    /// empty index, not a "processing" that never ends (review of #5288). Only an index being written is "processing".
    /// </summary>
    [Theory]
    [InlineData(PdfProcessingState.Ready, null, 0, "failed", "failed")]
    [InlineData(PdfProcessingState.Ready, "completed", 0, "failed", "failed")]
    [InlineData(PdfProcessingState.Ready, "processing", 3, "processing", "processing")]
    [InlineData(PdfProcessingState.Pending, "completed", 3, "ready", "ready")]
    [InlineData(PdfProcessingState.Failed, "completed", 3, "ready", "ready")]
    // Controls: the cases the state already got right.
    [InlineData(PdfProcessingState.Ready, "completed", 3, "ready", "ready")]
    [InlineData(PdfProcessingState.Pending, null, 0, "pending", "processing")]
    [InlineData(PdfProcessingState.Failed, null, 0, "failed", "failed")]
    public async Task TheRulebook_IsReady_WhenItsIndexIsSearchable(
        PdfProcessingState state, string? indexStatus, int chunks, string expectedRulebook, string expectedGame)
    {
        var pdfId = await SeedRulebookAsync(_me, state, indexStatus, chunks);

        var games = await AskAsAsync(_me);

        var game = games.Should().ContainSingle().Subject;
        game.OverallKbStatus.Should().Be(expectedGame);
        var rulebook = game.Rulebooks.Should().ContainSingle().Subject;
        rulebook.PdfDocumentId.Should().Be(pdfId);
        rulebook.KbStatus.Should().Be(expectedRulebook);
        // IndexedAt says when the index the answers read was made — the index's date, which a queued or failed reindex
        // leaves alone, not the PDF's ProcessedAt — and none without a searchable index.
        rulebook.IndexedAt.Should().Be(expectedRulebook == "ready" ? IndexedAt : null);
    }

    /// <summary>
    /// #5289: a PDF taken out of the search keeps its vectors and is not read by the answers. A game whose only rulebook
    /// is out is not offered, not even as "processing" — the rule of GetKbReadiness, not even in the descriptive state.
    /// </summary>
    [Fact]
    public async Task AGameWhoseOnlyRulebookIsOutOfTheSearch_IsNotOffered()
    {
        await SeedRulebookAsync(_me, PdfProcessingState.Ready, "completed", 3, isActiveForRag: false);

        var games = await AskAsAsync(_me);

        games.Should().BeEmpty("the only PDF of the game is taken out of the search");
    }

    /// <summary>Next to an active rulebook, the one taken out of the search is not listed and does not count.</summary>
    [Fact]
    public async Task ARulebookOutOfTheSearch_IsNotListed_NextToAnActiveOne()
    {
        var active = await SeedRulebookAsync(_me, PdfProcessingState.Pending, null, 0);
        await SeedRulebookAsync(_me, PdfProcessingState.Ready, "completed", 3, isActiveForRag: false);

        var games = await AskAsAsync(_me);

        var game = games.Should().ContainSingle().Subject;
        game.Rulebooks.Select(r => r.PdfDocumentId).Should().Equal(active);
        game.OverallKbStatus.Should().Be("processing", "the PDF out of the search does not make the game ready");
    }

    /// <summary>
    /// #5281: another user's private PDF, indexed, does not make the game ready for me: the answers would not read it.
    /// My public PDF, pending with no index, is all I have. Its uploader sees both, and theirs is ready.
    /// </summary>
    [Fact]
    public async Task AnotherUsersPrivateIndex_DoesNotMakeTheGameReady_ForMe()
    {
        var mine = await SeedRulebookAsync(_me, PdfProcessingState.Pending, null, 0, isPublic: true);
        var theirs = await SeedRulebookAsync(_other, PdfProcessingState.Ready, "completed", 3, isPublic: false);

        var asMe = await AskAsAsync(_me);
        var asOther = await AskAsAsync(_other);

        var myGame = asMe.Should().ContainSingle().Subject;
        myGame.Rulebooks.Select(r => r.PdfDocumentId).Should().Equal(mine);
        myGame.OverallKbStatus.Should().Be("processing");

        var theirGame = asOther.Should().ContainSingle().Subject;
        theirGame.Rulebooks.Select(r => r.PdfDocumentId).Should().BeEquivalentTo([mine, theirs]);
        theirGame.Rulebooks.Single(r => r.PdfDocumentId == theirs).KbStatus.Should().Be("ready");
        theirGame.OverallKbStatus.Should().Be("ready");
    }
}
