using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetUserGameKbStatus;
using Api.BoundedContexts.SystemConfiguration.Domain.Repositories;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// #5288: the KB of a game as <c>GET /api/v1/games/{gameId}/knowledge-base</c> shows it to a user — the "KB available"
/// badge of the Game Night wizard, the knowledge zone of the game table, the KB hub. It is the KB the session gate reads
/// (<see cref="GetKbReadinessQueryHandler"/>): the PDFs of the catalog game the user may read (public, or their own
/// upload, #5281) and active for RAG, with a searchable index (<c>KbIndex</c>: completed, at least one chunk), whatever
/// the PDF's processing state.
/// </summary>
/// <remarks>
/// <para>
/// Before #5288 the badge counted every vector_document whose <c>GameId</c> was the game, in any status: a failed or
/// still-processing index, an empty one, another user's private upload, a PDF taken out of the search. The wizard said
/// "KB available", and creating the session then answered 422 <c>kb_not_ready</c>.
/// </para>
/// <para>On Postgres because the rule is a chain of subqueries EF inlines: EF InMemory does not prove their translation.</para>
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5288")]
public sealed class GetUserGameKbStatusSearchableIndexIntegrationTests : IAsyncLifetime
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

    /// <summary>The catalog game whose KB is asked for.</summary>
    private readonly Guid _gameId = Guid.NewGuid();

    /// <summary>Another catalog game.</summary>
    private readonly Guid _otherGameId = Guid.NewGuid();

    /// <summary>A private game of <see cref="_me"/>.</summary>
    private readonly Guid _myPrivateGameId = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public GetUserGameKbStatusSearchableIndexIntegrationTests(SharedTestcontainersFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_ukbstatus_{Guid.NewGuid():N}";
        var conn = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);

        var services = IntegrationServiceCollectionBuilder.CreateBase(conn);
        // No coverage or suggested questions configured: those reads are not what this class is about.
        services.AddScoped(_ => Substitute.For<IConfigurationRepository>());
        _serviceProvider = services.BuildServiceProvider();
        _db = _serviceProvider.GetRequiredService<MeepleAiDbContext>();
        await _db.Database.MigrateAsync(Ct);

        foreach (var (id, mail) in new[] { (_me, "me-ukbstatus@meepleai.dev"), (_other, "other-ukbstatus@meepleai.dev") })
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
    /// The rule on one PDF of the game, and the badge agreeing with the session gate on it. Rows 1-5 said "indexed"
    /// before #5288. The state of the PDF does not decide: a queued reindex leaves it <c>Pending</c>, a failed one
    /// <c>Failed</c>, and the old index still answers.
    /// </summary>
    [Theory]
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 0, true, false)] // an empty index
    [InlineData(Uploader.Other, true, "Ready", "failed", 3, true, false)]                 // a failed index
    [InlineData(Uploader.Other, true, "Ready", "processing", 3, true, false)]             // an index being written
    [InlineData(Uploader.Other, false, "Ready", KbIndex.CompletedStatus, 3, true, false)] // someone else's private upload
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 3, false, false)] // taken out of the search (#5289)
    [InlineData(Uploader.Other, true, "Ready", null, 0, true, false)]                     // a Ready PDF with no index
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 3, true, true)]   // a public indexed PDF
    [InlineData(Uploader.Me, false, "Ready", KbIndex.CompletedStatus, 3, true, true)]     // my own private upload
    [InlineData(Uploader.Other, true, "Pending", KbIndex.CompletedStatus, 3, true, true)] // a queued reindex
    [InlineData(Uploader.Other, true, "Failed", KbIndex.CompletedStatus, 3, true, true)]  // a failed reindex
    public async Task APdfOfTheGame_IsTheKb_WhenItsIndexIsSearchableForMe_AndTheGateAgrees(
        Uploader uploader,
        bool isPublic,
        string state,
        string? indexStatus,
        int chunks,
        bool isActiveForRag,
        bool expectedIndexed)
    {
        var indexedAt = new DateTime(2026, 5, 4, 3, 2, 1, DateTimeKind.Utc);
        await SeedPdfAsync(
            uploader == Uploader.Me ? _me : _other, _gameId, isPublic, state, indexStatus, chunks, isActiveForRag,
            indexedAt);

        var status = await StatusAsync(_me, _gameId);
        var readiness = await ReadinessAsync(_me, _gameId);

        status.IsIndexed.Should().Be(expectedIndexed);
        status.DocumentCount.Should().Be(expectedIndexed ? 1 : 0);
        status.ChunksCount.Should().Be(expectedIndexed ? chunks : 0);
        status.EmbeddingsCount.Should().Be(expectedIndexed ? chunks : 0);
        status.LastReindexAt.Should().Be(expectedIndexed ? (DateTime?)indexedAt : null);
        status.IsIndexed.Should().Be(
            readiness.IsReady, "the badge must say what the session gate (422 kb_not_ready) will say");
    }

    /// <summary>
    /// Another user's private upload, indexed, is their KB and not mine: the answers read it for them only (#5281). The
    /// viewer is the one asking, not a public-only reader.
    /// </summary>
    [Fact]
    public async Task AnotherUsersPrivateIndexedPdf_IsTheKbOfItsUploader_NotMine()
    {
        await SeedPdfAsync(_other, _gameId, isPublic: false);

        var mine = await StatusAsync(_me, _gameId);
        var theirs = await StatusAsync(_other, _gameId);

        mine.IsIndexed.Should().BeFalse();
        mine.DocumentCount.Should().Be(0);
        theirs.IsIndexed.Should().BeTrue();
        theirs.DocumentCount.Should().Be(1);
        theirs.IsIndexed.Should().Be((await ReadinessAsync(_other, _gameId)).IsReady);
        mine.IsIndexed.Should().Be((await ReadinessAsync(_me, _gameId)).IsReady);
    }

    /// <summary>
    /// The counts and the last reindex describe the PDFs that are the KB, and only those: next to PDFs with more chunks
    /// and a later index that do not count, and to an indexed PDF of another game.
    /// </summary>
    [Fact]
    public async Task TheCountsAndTheLastReindex_AreThoseOfThePdfsThatAreTheKb()
    {
        await SeedPdfAsync(_other, _gameId, isPublic: true, chunks: 30, indexedAt: Utc(2026, 1, 1));
        await SeedPdfAsync(_me, _gameId, isPublic: false, state: "Pending", chunks: 45, indexedAt: Utc(2026, 3, 1));
        await SeedPdfAsync(_other, _gameId, isPublic: false, chunks: 1000, indexedAt: Utc(2026, 12, 1));
        await SeedPdfAsync(_other, _gameId, isPublic: true, chunks: 0, indexedAt: Utc(2026, 11, 1));
        await SeedPdfAsync(_other, _gameId, isPublic: true, chunks: 500, isActiveForRag: false, indexedAt: Utc(2026, 10, 1));
        await SeedPdfAsync(_other, _gameId, isPublic: true, indexStatus: "failed", chunks: 9, indexedAt: Utc(2026, 8, 1));
        await SeedPdfAsync(_other, _otherGameId, isPublic: true, chunks: 7, indexedAt: Utc(2026, 9, 1));

        var status = await StatusAsync(_me, _gameId);

        status.IsIndexed.Should().BeTrue();
        status.DocumentCount.Should().Be(2);
        status.ChunksCount.Should().Be(75, "30 + 45: the chunks of the two PDFs that are the KB");
        status.EmbeddingsCount.Should().Be(75);
        status.LastReindexAt.Should().Be(Utc(2026, 3, 1), "the latest index among the PDFs that are the KB");
    }

    /// <summary>
    /// A catalog game removed from the catalog (soft-deleted) has no KB, as for the session gate, even if its PDFs and
    /// their index are still there.
    /// </summary>
    [Fact]
    public async Task ASoftDeletedCatalogGame_HasNoKb_AsForTheGate()
    {
        await SeedPdfAsync(_other, _gameId, isPublic: true);
        var game = await _db.SharedGames.AsTracking().SingleAsync(g => g.Id == _gameId, Ct);
        game.IsDeleted = true;
        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();

        var status = await StatusAsync(_me, _gameId);
        var readiness = await ReadinessAsync(_me, _gameId);

        readiness.IsReady.Should().BeFalse();
        status.IsIndexed.Should().BeFalse();
        status.DocumentCount.Should().Be(0);
    }

    /// <summary>
    /// The route checks no ownership, so it stays on the catalog, like the session gate: of a private game it says
    /// nothing, not even to its owner (#4244) — whoever knows the id would otherwise learn whether it is indexed.
    /// </summary>
    [Fact]
    public async Task APrivateGame_RevealsNothing_AsForTheGate()
    {
        await SeedPdfAsync(_me, sharedGameId: null, isPublic: false, privateGameId: _myPrivateGameId);

        foreach (var who in new[] { _me, _other })
        {
            var status = await StatusAsync(who, _myPrivateGameId);

            status.IsIndexed.Should().BeFalse();
            status.DocumentCount.Should().Be(0);
            status.ChunksCount.Should().Be(0);
            status.LastReindexAt.Should().BeNull();
            status.IsIndexed.Should().Be((await ReadinessAsync(who, _myPrivateGameId)).IsReady);
        }
    }

    private async Task<UserGameKbStatusDto> StatusAsync(Guid userId, Guid gameId)
    {
        var handler = ActivatorUtilities.CreateInstance<GetUserGameKbStatusQueryHandler>(_serviceProvider);
        return await handler.Handle(new GetUserGameKbStatusQuery(gameId, userId), Ct);
    }

    private Task<KbReadinessDto> ReadinessAsync(Guid userId, Guid gameId) =>
        new GetKbReadinessQueryHandler(_db).Handle(new GetKbReadinessQuery(gameId, PdfViewer.User(userId)), Ct);

    private static DateTime Utc(int year, int month, int day) => new(year, month, day, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// A PDF and, when <paramref name="indexStatus"/> is set, its vector_document, written the way
    /// <c>IndexPdfCommandHandler</c> writes it: the catalog game in <c>GameId</c> and <c>SharedGameId</c>, a private game
    /// in its own column (#4244).
    /// </summary>
    private async Task SeedPdfAsync(
        Guid uploader,
        Guid? sharedGameId,
        bool isPublic,
        string state = "Ready",
        string? indexStatus = KbIndex.CompletedStatus,
        int chunks = 3,
        bool isActiveForRag = true,
        DateTime? indexedAt = null,
        Guid? privateGameId = null)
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

        if (indexStatus is not null)
        {
            _db.VectorDocuments.Add(new VectorDocumentEntity
            {
                Id = Guid.NewGuid(),
                GameId = sharedGameId,
                SharedGameId = sharedGameId,
                PrivateGameId = privateGameId,
                PdfDocumentId = pdfId,
                ChunkCount = chunks,
                TotalCharacters = chunks * 100,
                IndexingStatus = indexStatus,
                IndexedAt = indexedAt ?? DateTime.UtcNow,
                EmbeddingModel = "test-model",
                EmbeddingDimensions = 1024,
            });
        }

        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();
    }
}
