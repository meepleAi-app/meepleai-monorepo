using Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Infrastructure.Services;

/// <summary>
/// #5288: <see cref="RagAccessService.GetAccessibleKbCardsAsync"/> lists the KB cards a user's answers read on a game:
/// the vector_documents of the PDFs whose index is searchable (<c>KbIndex</c>: completed, at least one chunk, active for
/// RAG) and that the user may read (<c>PdfVisibility</c>, #5281: public, or their own upload — no admin override,
/// ADR-101), scoped to the game the way the search scopes it (a PDF of the game, by either of its game columns).
/// </summary>
/// <remarks>
/// <para>
/// Its callers act on the count. <c>POST /api/v1/library/{gameId}/declare-ownership</c> returns it as
/// <c>KbCardCount</c>, and the chat resends the denied question or says there is no manual; the toolkit generation
/// answers 409 when the list is empty, and otherwise runs five searches and a paid LLM call. Before #5288 the list was
/// every <c>completed</c> vector_document whose <c>SharedGameId</c> or <c>GameId</c> matched: other users' private
/// uploads, empty indexes and PDFs taken out of the search.
/// </para>
/// <para>On Postgres because the rule is a pair of subqueries EF inlines: EF InMemory does not prove their translation.</para>
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5288")]
public sealed class RagAccessServiceKbCardsIntegrationTests : IAsyncLifetime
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

    /// <summary>The user asking: they declared to own <see cref="_gameId"/> and own <see cref="_myPrivateGameId"/>.</summary>
    private readonly Guid _me = Guid.NewGuid();

    /// <summary>Another user, who uploads PDFs on the same game.</summary>
    private readonly Guid _other = Guid.NewGuid();

    /// <summary>A user with no access to <see cref="_gameId"/>: no declared ownership, and the game is not RAG-public.</summary>
    private readonly Guid _stranger = Guid.NewGuid();

    /// <summary>The catalog game the user declared to own. Not RAG-public: access comes from the declaration.</summary>
    private readonly Guid _gameId = Guid.NewGuid();

    /// <summary>Another catalog game, nobody's.</summary>
    private readonly Guid _otherGameId = Guid.NewGuid();

    /// <summary>A private game of <see cref="_me"/>.</summary>
    private readonly Guid _myPrivateGameId = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public RagAccessServiceKbCardsIntegrationTests(SharedTestcontainersFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_kbcards_{Guid.NewGuid():N}";
        var conn = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);

        _serviceProvider = IntegrationServiceCollectionBuilder.CreateBase(conn).BuildServiceProvider();
        _db = _serviceProvider.GetRequiredService<MeepleAiDbContext>();
        await _db.Database.MigrateAsync(Ct);

        foreach (var (id, mail) in new[]
                 {
                     (_me, "me-kbcards@meepleai.dev"),
                     (_other, "other-kbcards@meepleai.dev"),
                     (_stranger, "stranger-kbcards@meepleai.dev"),
                 })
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

        foreach (var (id, title) in new[] { (_gameId, "A game I own"), (_otherGameId, "Another game") })
        {
            _db.SharedGames.Add(new SharedGameEntity
            {
                Id = id,
                Title = title,
                YearPublished = 2024,
                MinPlayers = 2,
                MaxPlayers = 4,
                PlayingTimeMinutes = 60,
                IsRagPublic = false,
                CreatedAt = DateTime.UtcNow,
            });
        }

        _db.UserLibraryEntries.Add(new UserLibraryEntryEntity
        {
            Id = Guid.NewGuid(),
            UserId = _me,
            SharedGameId = _gameId,
            OwnershipDeclaredAt = DateTime.UtcNow,
        });

        _db.PrivateGames.Add(new PrivateGameEntity
        {
            Id = _myPrivateGameId,
            OwnerId = _me,
            Title = "My private game",
            MinPlayers = 1,
            MaxPlayers = 4,
            Source = PrivateGameSource.Manual,
            CreatedAt = DateTime.UtcNow,
        });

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
    /// The rule on one PDF of the game I own. Rows 1-3 were cards before #5288: the list read the vector_document's
    /// status only. The others are controls: the state of the PDF does not decide (a queued reindex leaves it
    /// <c>Pending</c>, a failed one <c>Failed</c>, and the old index is still searchable), and an index still in
    /// progress, or none, was never a card.
    /// </summary>
    [Theory]
    [InlineData(Uploader.Other, false, "Ready", KbIndex.CompletedStatus, 3, true, false)] // someone else's private upload
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 0, true, false)]  // an empty index
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 3, false, false)] // taken out of the search (#5289)
    [InlineData(Uploader.Me, false, "Ready", KbIndex.CompletedStatus, 3, true, true)]     // my own private upload
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 3, true, true)]   // a public PDF
    [InlineData(Uploader.Other, true, "Pending", KbIndex.CompletedStatus, 3, true, true)] // a queued reindex
    [InlineData(Uploader.Other, true, "Failed", KbIndex.CompletedStatus, 3, true, true)]  // a failed reindex
    [InlineData(Uploader.Other, true, "Ready", "processing", 3, true, false)]             // an index being written
    [InlineData(Uploader.Other, true, "Ready", null, 0, true, false)]                     // no index at all
    public async Task APdfOfTheGame_IsACard_WhenTheAnswersReadIt(
        Uploader uploader,
        bool isPublic,
        string state,
        string? indexStatus,
        int chunks,
        bool isActiveForRag,
        bool expectedCard)
    {
        var (_, vectorId) = await SeedPdfAsync(
            uploader == Uploader.Me ? _me : _other, _gameId, privateGameId: null, isPublic, state, indexStatus, chunks,
            isActiveForRag);

        var cards = await CardsAsync(_me, _gameId);

        if (expectedCard)
        {
            cards.Should().Equal(vectorId!.Value);
        }
        else
        {
            cards.Should().BeEmpty();
        }
    }

    /// <summary>
    /// The cards are the vector_documents of the PDFs the answers read, and only those: next to the PDFs that do not
    /// count, and to an indexed public PDF of another game.
    /// </summary>
    [Fact]
    public async Task TheCards_AreTheVectorDocumentsOfTheReadablePdfs_AndNothingElse()
    {
        var (mineId, mine) = await SeedPdfAsync(_me, _gameId, null, isPublic: false);
        var (_, everyones) = await SeedPdfAsync(_other, _gameId, null, isPublic: true, state: "Pending");
        await SeedPdfAsync(_other, _gameId, null, isPublic: false);
        await SeedPdfAsync(_other, _gameId, null, isPublic: true, chunks: 0);
        await SeedPdfAsync(_other, _gameId, null, isPublic: true, isActiveForRag: false);
        await SeedPdfAsync(_other, _otherGameId, null, isPublic: true);

        var cards = await CardsAsync(_me, _gameId);

        cards.Should().BeEquivalentTo([mine!.Value, everyones!.Value]);
        cards.Should().NotContain(mineId, "a card is a vector_document id, not a PDF id");
    }

    /// <summary>
    /// A legacy PDF that names both a catalog game and a private game (no current upload path creates one). The search
    /// reads it on both. The keyword arm matches its chunks on either column (<c>"GameId" = @gameId OR
    /// "PrivateGameId" = @gameId</c>, and the chunks carry both ids). The vector arm reads its embeddings under the
    /// game their writer chose: the COPY of the pipeline takes <c>COALESCE(shared_game_id, GameId, PrivateGameId)</c>, while
    /// <c>IndexPdfCommandHandler</c> and the upload path write <c>PrivateGameId ?? SharedGameId</c>. So it is a card of
    /// both games; on the catalog game, as for the session gate and the KB badge (<c>GameKbForViewer</c>).
    /// </summary>
    [Fact]
    public async Task APdfOfAPrivateGameLinkedToTheCatalogGame_IsACardOfBothGames_AsTheSearchReadsItOnBoth()
    {
        var (_, vectorId) = await SeedPdfAsync(_me, _gameId, _myPrivateGameId, isPublic: false);

        var ofTheCatalogGame = await CardsAsync(_me, _gameId);
        var ofThePrivateGame = await CardsAsync(_me, _myPrivateGameId);

        // Review of #5288: an earlier version filed it under the catalog game only, from the COPY's COALESCE. The EF
        // writers put the private id first, and the keyword arm reads either column.
        ofTheCatalogGame.Should().Equal([vectorId!.Value], "the keyword arm reads its chunks by GameId = SharedGameId");
        ofThePrivateGame.Should().Equal(
            [vectorId.Value],
            "the keyword arm reads its chunks by PrivateGameId, and the EF writers file its embeddings there");
    }

    /// <summary>
    /// The owner of a private game has its indexed PDF as a card. Before #5288 it had none: the vector_document of a
    /// private PDF has neither <c>SharedGameId</c> nor <c>GameId</c> (#4244: an FK to <c>shared_games</c>), only
    /// <c>PrivateGameId</c>, which the list did not read.
    /// </summary>
    [Fact]
    public async Task MyPrivateGamesIndexedPdf_IsACard()
    {
        var (_, vectorId) = await SeedPdfAsync(_me, sharedGameId: null, _myPrivateGameId, isPublic: false);

        var cards = await CardsAsync(_me, _myPrivateGameId);

        cards.Should().Equal(vectorId!.Value);
    }

    /// <summary>
    /// The role opens the access check, not the PDFs (ADR-101): an admin, who has not declared to own the game, reads
    /// the public PDF and not another user's private upload — the toolkit generation calls with <c>UserRole.Admin</c>,
    /// and its searches read the requester's PDFs only.
    /// </summary>
    [Theory]
    [InlineData(UserRole.Admin)]
    [InlineData(UserRole.SuperAdmin)]
    public async Task AnAdmin_ReadsThePublicPdfs_NotAnotherUsersPrivateUpload(UserRole role)
    {
        await SeedPdfAsync(_other, _otherGameId, null, isPublic: false);
        var (_, everyones) = await SeedPdfAsync(_other, _otherGameId, null, isPublic: true);

        var cards = await CardsAsync(_me, _otherGameId, role);

        cards.Should().Equal(everyones!.Value);
    }

    /// <summary>Without access to the game, no card, not even a public indexed PDF.</summary>
    [Fact]
    public async Task WithoutAccessToTheGame_ThereIsNoCard()
    {
        await SeedPdfAsync(_other, _gameId, null, isPublic: true);

        var cards = await CardsAsync(_stranger, _gameId);

        cards.Should().BeEmpty("the stranger neither declared to own the game nor is it RAG-public");
    }

    /// <summary>
    /// The filtered variant intersects with the same list: selecting another user's private card does not bring it in.
    /// </summary>
    [Fact]
    public async Task TheFilteredCards_AreASubsetOfTheCards()
    {
        var (_, theirs) = await SeedPdfAsync(_other, _gameId, null, isPublic: false);
        var (_, everyones) = await SeedPdfAsync(_other, _gameId, null, isPublic: true);

        var cards = await new RagAccessService(_db).GetAccessibleKbCardsFilteredAsync(
            _me, _gameId, UserRole.User, [theirs!.Value, everyones!.Value], Ct);

        cards.Should().Equal(everyones.Value);
    }

    private Task<List<Guid>> CardsAsync(Guid userId, Guid gameId, UserRole role = UserRole.User) =>
        new RagAccessService(_db).GetAccessibleKbCardsAsync(userId, gameId, role, Ct);

    /// <summary>
    /// A PDF and, when <paramref name="indexStatus"/> is set, its vector_document, written the way
    /// <c>IndexPdfCommandHandler</c> writes it: the catalog game in <c>GameId</c> and <c>SharedGameId</c>, the private
    /// game in its own column (#4244). Returns the PDF's id and the vector_document's.
    /// </summary>
    private async Task<(Guid PdfId, Guid? VectorId)> SeedPdfAsync(
        Guid uploader,
        Guid? sharedGameId,
        Guid? privateGameId,
        bool isPublic,
        string state = "Ready",
        string? indexStatus = KbIndex.CompletedStatus,
        int chunks = 3,
        bool isActiveForRag = true)
    {
        var pdfId = Guid.NewGuid();
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = sharedGameId,
            PrivateGameId = privateGameId,
            UploadedByUserId = uploader,
            IsPublic = isPublic,
            IsActiveForRag = isActiveForRag,
            FileName = $"rules-{pdfId:N}.pdf",
            FilePath = $"/test/rules-{pdfId:N}.pdf",
            FileSizeBytes = 1024,
            ContentType = "application/pdf",
            ContentHash = $"hash-{pdfId:N}",
            UploadedAt = DateTime.UtcNow,
            ProcessingState = state,
        });

        Guid? vectorId = null;
        if (indexStatus is not null)
        {
            vectorId = Guid.NewGuid();
            _db.VectorDocuments.Add(new VectorDocumentEntity
            {
                Id = vectorId.Value,
                GameId = sharedGameId,
                SharedGameId = sharedGameId,
                PrivateGameId = privateGameId,
                PdfDocumentId = pdfId,
                ChunkCount = chunks,
                TotalCharacters = chunks * 100,
                IndexingStatus = indexStatus,
                IndexedAt = DateTime.UtcNow,
                EmbeddingModel = "test-model",
                EmbeddingDimensions = 1024,
            });
        }

        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();
        return (pdfId, vectorId);
    }
}
