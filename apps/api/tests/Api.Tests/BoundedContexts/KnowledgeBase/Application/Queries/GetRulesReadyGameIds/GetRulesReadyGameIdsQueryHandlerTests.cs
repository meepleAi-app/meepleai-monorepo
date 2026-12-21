using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetRulesReadyGameIds;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Queries.GetRulesReadyGameIds;

/// <summary>
/// #5464: the library home puts a green dot on the games whose rules are ready, and the dot must say what the game page's
/// band says («Regole pronte»). The band is <c>GetKnowledgeBaseStatusQueryHandler</c>: the game page calls a game ready
/// when it answers non-null with no <c>ReadinessErrorCode</c> and at least one indexed PDF the caller can read. The new
/// query answers that for many games at once, so the test that matters is the agreement: every case builds its data, asks
/// both handlers about the same game with the same user, and compares them.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5464")]
public sealed class GetRulesReadyGameIdsQueryHandlerTests : IDisposable
{
    private const string PublicIndexed = "1 catalog game, public PDF indexed";
    private const string PublicIndexedPlusOthersPendingPrivate = "2 case 1 + another user's private PDF still pending";
    private const string PublicIndexedPlusMyPending = "3 case 1 + my own PDF still pending";
    private const string NotPublicNoOwnership = "4 catalog game not public, ownership not declared";
    private const string NotPublicOwnershipDeclared = "5 case 4 with ownership declared";
    private const string AllFailed = "6 every PDF failed, no index";
    private const string NoPdf = "7 no PDF";
    private const string MyPrivateGame = "8 my private game, PDF indexed";
    private const string AnotherUsersPrivateGame = "9 another user's private game, asked as mine";
    private const string AdminOwnPrivateGame = "10 admin caller, own private game indexed";
    private const string OnlyIndexIsInactive = "11 the only indexed PDF is inactive for RAG";
    private const string CatalogPdfTiedToPrivateGame = "12 catalog game whose only indexed PDF also names a private game";
    private const string AdminAsksAnotherUsersPrivateGame = "13 admin caller, another user's private game with a public indexed PDF";
    private const string OnlyIndexIsAnotherUsersPrivate = "14 catalog game whose only indexed PDF is another user's private upload";
    private const string ReadyButNeverIndexed = "15 public PDF in the Ready state with no index (the demo seed)";
    private const string MyPrivateGamePending = "16 my private game, my own PDF still pending";
    private const string SuperAdminAsksAnotherUsersPrivateGame = "17 super admin caller, another user's private game with a public indexed PDF";

    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();
    private readonly GetRulesReadyGameIdsQueryHandler _handler;
    private readonly GetKnowledgeBaseStatusQueryHandler _statusHandler;
    private readonly Guid _me = Guid.NewGuid();
    private readonly Guid _someoneElse = Guid.NewGuid();

    public GetRulesReadyGameIdsQueryHandlerTests()
    {
        var ragAccess = new RagAccessService(_db);
        _handler = new GetRulesReadyGameIdsQueryHandler(_db, ragAccess);
        _statusHandler = new GetKnowledgeBaseStatusQueryHandler(
            _db, ragAccess, NullLogger<GetKnowledgeBaseStatusQueryHandler>.Instance);
    }

    public void Dispose() => _db.Dispose();

    [Theory]
    [InlineData(PublicIndexed)]
    [InlineData(PublicIndexedPlusOthersPendingPrivate)]
    [InlineData(PublicIndexedPlusMyPending)]
    [InlineData(NotPublicNoOwnership)]
    [InlineData(NotPublicOwnershipDeclared)]
    [InlineData(AllFailed)]
    [InlineData(NoPdf)]
    [InlineData(MyPrivateGame)]
    [InlineData(AnotherUsersPrivateGame)]
    [InlineData(AdminOwnPrivateGame)]
    [InlineData(OnlyIndexIsInactive)]
    [InlineData(CatalogPdfTiedToPrivateGame)]
    [InlineData(AdminAsksAnotherUsersPrivateGame)]
    [InlineData(OnlyIndexIsAnotherUsersPrivate)]
    [InlineData(ReadyButNeverIndexed)]
    [InlineData(MyPrivateGamePending)]
    [InlineData(SuperAdminAsksAnotherUsersPrivateGame)]
    public async Task Agrees_with_the_kb_status(string caseName)
    {
        var scenario = await BuildAsync(caseName);

        var result = await _handler.Handle(AskFor(scenario), CancellationToken.None);

        var status = await _statusHandler.Handle(
            new GetKnowledgeBaseStatusQuery(scenario.GameId, _me, scenario.Role, scenario.IsPrivate), CancellationToken.None);
        var bandSaysReady = status is { ReadinessErrorCode: null, IndexedDocumentCount: > 0 };

        Assert.Equal(scenario.Expected, result.Contains(scenario.GameId));
        Assert.Equal(bandSaysReady, result.Contains(scenario.GameId));
    }

    [Fact]
    public async Task Answers_every_requested_id_in_one_call()
    {
        var ready = await BuildAsync(PublicIndexed);
        var noAccess = await BuildAsync(NotPublicNoOwnership);
        var privateReady = await BuildAsync(MyPrivateGame);

        var result = await _handler.Handle(
            new GetRulesReadyGameIdsQuery(
                _me, "User",
                SharedGameIds: [ready.GameId, noAccess.GameId],
                PrivateGameIds: [privateReady.GameId]),
            CancellationToken.None);

        result.Should().BeEquivalentTo(new[] { ready.GameId, privateReady.GameId });
    }

    [Fact]
    public async Task A_game_that_blocks_does_not_switch_off_the_others()
    {
        // Two catalog games the caller may ask about, asked together: what blocks one (the caller's own PDF still
        // pending) is the PDF of that game only, and says nothing about the other.
        var ready = await BuildAsync(PublicIndexed);
        var blocked = await BuildAsync(PublicIndexedPlusMyPending);

        var result = await _handler.Handle(
            new GetRulesReadyGameIdsQuery(
                _me, "User",
                SharedGameIds: [blocked.GameId, ready.GameId],
                PrivateGameIds: []),
            CancellationToken.None);

        result.Should().BeEquivalentTo(new[] { ready.GameId });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_catalog_game_and_a_private_game_are_judged_apart(bool theCatalogGameIsTheReadyOne)
    {
        // Both pass access, and one of them has a PDF of the caller still pending: only the other is ready, whichever
        // kind it is.
        var catalog = await BuildAsync(theCatalogGameIsTheReadyOne ? PublicIndexed : PublicIndexedPlusMyPending);
        var privateGame = await BuildAsync(theCatalogGameIsTheReadyOne ? MyPrivateGamePending : MyPrivateGame);

        var result = await _handler.Handle(
            new GetRulesReadyGameIdsQuery(
                _me, "User",
                SharedGameIds: [catalog.GameId],
                PrivateGameIds: [privateGame.GameId]),
            CancellationToken.None);

        result.Should().BeEquivalentTo(new[] { theCatalogGameIsTheReadyOne ? catalog.GameId : privateGame.GameId });
    }

    private GetRulesReadyGameIdsQuery AskFor(Scenario scenario) =>
        new(
            _me, scenario.Role,
            SharedGameIds: scenario.IsPrivate ? [] : [scenario.GameId],
            PrivateGameIds: scenario.IsPrivate ? [scenario.GameId] : []);

    private sealed record Scenario(Guid GameId, bool IsPrivate, string Role, bool Expected);

    private async Task<Scenario> BuildAsync(string caseName)
    {
        switch (caseName)
        {
            case PublicIndexed:
            {
                var game = await AddCatalogGameAsync(ragPublic: true);
                await AddPdfAsync(game, _someoneElse, isPublic: true, "Ready", indexed: true);
                return Catalog(game, expected: true);
            }
            case PublicIndexedPlusOthersPendingPrivate:
            {
                var game = await AddCatalogGameAsync(ragPublic: true);
                await AddPdfAsync(game, _someoneElse, isPublic: true, "Ready", indexed: true);
                await AddPdfAsync(game, _someoneElse, isPublic: false, "Pending", indexed: false);
                return Catalog(game, expected: true);
            }
            case PublicIndexedPlusMyPending:
            {
                var game = await AddCatalogGameAsync(ragPublic: true);
                await AddPdfAsync(game, _someoneElse, isPublic: true, "Ready", indexed: true);
                await AddPdfAsync(game, _me, isPublic: false, "Pending", indexed: false);
                return Catalog(game, expected: false);
            }
            case NotPublicNoOwnership:
            {
                var game = await AddCatalogGameAsync(ragPublic: false);
                await AddPdfAsync(game, _someoneElse, isPublic: true, "Ready", indexed: true);
                return Catalog(game, expected: false);
            }
            case NotPublicOwnershipDeclared:
            {
                var game = await AddCatalogGameAsync(ragPublic: false);
                await AddPdfAsync(game, _someoneElse, isPublic: true, "Ready", indexed: true);
                _db.UserLibraryEntries.Add(new UserLibraryEntryEntity
                {
                    Id = Guid.NewGuid(),
                    UserId = _me,
                    SharedGameId = game,
                    OwnershipDeclaredAt = DateTime.UtcNow,
                });
                await _db.SaveChangesAsync();
                return Catalog(game, expected: true);
            }
            case AllFailed:
            {
                var game = await AddCatalogGameAsync(ragPublic: true);
                await AddPdfAsync(game, _someoneElse, isPublic: true, "Failed", indexed: false);
                await AddPdfAsync(game, _someoneElse, isPublic: true, "Failed", indexed: false);
                return Catalog(game, expected: false);
            }
            case NoPdf:
            {
                var game = await AddCatalogGameAsync(ragPublic: true);
                return Catalog(game, expected: false);
            }
            case MyPrivateGame:
            {
                var game = await AddPrivateGameAsync(owner: _me);
                await AddPdfAsync(game, _me, isPublic: false, "Ready", indexed: true, isPrivateGame: true);
                return Private(game, expected: true);
            }
            case AnotherUsersPrivateGame:
            {
                // The PDF is one anybody may read, so only the access rule keeps this game out.
                var game = await AddPrivateGameAsync(owner: _someoneElse);
                await AddPdfAsync(game, _someoneElse, isPublic: true, "Ready", indexed: true, isPrivateGame: true);
                return Private(game, expected: false);
            }
            case AdminOwnPrivateGame:
            {
                var game = await AddPrivateGameAsync(owner: _me);
                await AddPdfAsync(game, _me, isPublic: false, "Ready", indexed: true, isPrivateGame: true);
                return Private(game, expected: true, role: "Admin");
            }
            case OnlyIndexIsInactive:
            {
                var game = await AddCatalogGameAsync(ragPublic: true);
                await AddPdfAsync(game, _someoneElse, isPublic: true, "Ready", indexed: true, isActiveForRag: false);
                return Catalog(game, expected: false);
            }
            case CatalogPdfTiedToPrivateGame:
            {
                // A legacy PDF that names both games: the catalog count (PrivateGameId == null) does not read it.
                var game = await AddCatalogGameAsync(ragPublic: true);
                var privateGame = await AddPrivateGameAsync(owner: _someoneElse);
                await AddPdfAsync(game, _someoneElse, isPublic: true, "Ready", indexed: true, alsoPrivateGameId: privateGame);
                return Catalog(game, expected: false);
            }
            case AdminAsksAnotherUsersPrivateGame:
            {
                // The admin override is the only way in: the game is not theirs, and its PDF is one anybody may read.
                var game = await AddPrivateGameAsync(owner: _someoneElse);
                await AddPdfAsync(game, _someoneElse, isPublic: true, "Ready", indexed: true, isPrivateGame: true);
                return Private(game, expected: true, role: "Admin");
            }
            case OnlyIndexIsAnotherUsersPrivate:
            {
                // Nothing blocks me, and the game has an index, but not one my answers read: the band counts none.
                var game = await AddCatalogGameAsync(ragPublic: true);
                await AddPdfAsync(game, _someoneElse, isPublic: false, "Ready", indexed: true);
                return Catalog(game, expected: false);
            }
            case ReadyButNeverIndexed:
            {
                // Nothing is in progress or failed, so nothing blocks a question; but there is nothing to answer from.
                var game = await AddCatalogGameAsync(ragPublic: true);
                await AddPdfAsync(game, _someoneElse, isPublic: true, "Ready", indexed: false);
                return Catalog(game, expected: false);
            }
            case MyPrivateGamePending:
            {
                var game = await AddPrivateGameAsync(owner: _me);
                await AddPdfAsync(game, _me, isPublic: false, "Pending", indexed: false, isPrivateGame: true);
                return Private(game, expected: false);
            }
            case SuperAdminAsksAnotherUsersPrivateGame:
            {
                var game = await AddPrivateGameAsync(owner: _someoneElse);
                await AddPdfAsync(game, _someoneElse, isPublic: true, "Ready", indexed: true, isPrivateGame: true);
                return Private(game, expected: true, role: "SuperAdmin");
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "unknown case");
        }
    }

    private static Scenario Catalog(Guid game, bool expected) => new(game, IsPrivate: false, "User", expected);

    private static Scenario Private(Guid game, bool expected, string role = "User") => new(game, IsPrivate: true, role, expected);

    private async Task<Guid> AddCatalogGameAsync(bool ragPublic)
    {
        var id = Guid.NewGuid();
        _db.SharedGames.Add(new SharedGameEntity
        {
            Id = id,
            Title = $"Catalog {id:N}",
            IsRagPublic = ragPublic,
            CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> AddPrivateGameAsync(Guid owner)
    {
        var id = Guid.NewGuid();
        _db.PrivateGames.Add(new PrivateGameEntity
        {
            Id = id,
            Title = $"Private {id:N}",
            OwnerId = owner,
            Source = PrivateGameSource.Manual,
        });
        await _db.SaveChangesAsync();
        return id;
    }

    private async Task AddPdfAsync(
        Guid game, Guid uploader, bool isPublic, string state, bool indexed,
        bool isPrivateGame = false, bool isActiveForRag = true, Guid? alsoPrivateGameId = null)
    {
        var pdfId = Guid.NewGuid();
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = isPrivateGame ? null : game,
            PrivateGameId = isPrivateGame ? game : alsoPrivateGameId,
            FileName = $"rules-{pdfId:N}.pdf",
            FilePath = $"/uploads/{pdfId:N}.pdf",
            FileSizeBytes = 1024,
            ContentType = "application/pdf",
            UploadedByUserId = uploader,
            UploadedAt = DateTime.UtcNow,
            ProcessingState = state,
            IsPublic = isPublic,
            IsActiveForRag = isActiveForRag,
            Language = "en",
        });
        if (indexed)
        {
            _db.VectorDocuments.Add(new VectorDocumentEntity
            {
                Id = Guid.NewGuid(),
                PdfDocumentId = pdfId,
                SharedGameId = isPrivateGame ? null : game,
                ChunkCount = 4,
                IndexingStatus = "completed",
                IndexedAt = DateTime.UtcNow,
                EmbeddingModel = "test-model",
                EmbeddingDimensions = 768,
            });
        }

        await _db.SaveChangesAsync();
    }
}
