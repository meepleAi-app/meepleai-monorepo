using Api.BoundedContexts.GameManagement.Infrastructure.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.KnowledgeBase;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// #5281 (ADR-101), review of #5295: the phase suggestions become phase templates of the game, which everyone sees.
/// The excerpts they are built on come from the public PDFs only, never from a user's private upload on the game.
/// On Postgres: the keyword match (<c>keywords.Any(k => Content.Contains(k))</c>) has no in-memory translation.
/// </summary>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5281")]
public sealed class PhaseRulesSearchVisibilityIntegrationTests : IAsyncLifetime
{
    private const string PublicText = "Each round has a setup phase and a scoring phase.";
    private const string PrivateText = "House rules: the setup phase is skipped in round one.";

    private readonly SharedTestcontainersFixture _fixture;
    private string _databaseName = string.Empty;
    private MeepleAiDbContext? _db;
    private ServiceProvider? _serviceProvider;
    private Guid _userId;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public PhaseRulesSearchVisibilityIntegrationTests(SharedTestcontainersFixture fixture)
    {
        _fixture = fixture;
    }

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_phase_rules_{Guid.NewGuid():N}";
        var connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);
        _serviceProvider = IntegrationServiceCollectionBuilder.CreateBase(connectionString).BuildServiceProvider();
        _db = _serviceProvider.GetRequiredService<MeepleAiDbContext>();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await _db.Database.MigrateAsync(Ct);
                break;
            }
            catch (NpgsqlException) when (attempt < 2)
            {
                await Task.Delay(500, Ct);
            }
        }

        _userId = Guid.NewGuid();
        _db.Users.Add(new UserEntity { Id = _userId, Email = $"phase-{_userId:N}@test.local", CreatedAt = DateTime.UtcNow });
        await _db.SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_db is not null)
            await _db.DisposeAsync();
        if (_serviceProvider is not null)
            await _serviceProvider.DisposeAsync();
        if (!string.IsNullOrEmpty(_databaseName))
        {
            try { await _fixture.DropIsolatedDatabaseAsync(_databaseName); }
            catch { /* best-effort cleanup */ }
        }
    }

    [Fact]
    public async Task SearchRulesChunksAsync_ReadsThePublicPdfs_NotAUsersPrivateUpload()
    {
        var gameId = await AddGameAsync();
        await AddPdfWithChunkAsync(gameId, isPublic: true, PublicText);
        await AddPdfWithChunkAsync(gameId, isPublic: false, PrivateText);

        var found = await new PhaseRulesSearchService(_db!).SearchRulesChunksAsync(gameId, "phase round", topK: 10, Ct);

        found.Should().Equal(PublicText);
    }

    [Fact]
    public async Task SearchRulesChunksAsync_AGameWithOnlyAPrivatePdf_SuggestsFromNothing()
    {
        var gameId = await AddGameAsync();
        await AddPdfWithChunkAsync(gameId, isPublic: false, PrivateText);

        var found = await new PhaseRulesSearchService(_db!).SearchRulesChunksAsync(gameId, "phase", topK: 10, Ct);

        found.Should().BeEmpty("a user's private upload does not become a template everyone sees");
    }

    [Fact]
    public async Task SearchRulesChunksAsync_LeavesOutAPublicPdfTakenOutOfTheSearch()
    {
        // #5289: an admin took the public PDF out of the search; its chunks stay, nobody's answers read them.
        var gameId = await AddGameAsync();
        await AddPdfWithChunkAsync(gameId, isPublic: true, PublicText, isActiveForRag: false);

        var found = await new PhaseRulesSearchService(_db!).SearchRulesChunksAsync(gameId, "phase round", topK: 10, Ct);

        found.Should().BeEmpty();
    }

    private async Task<Guid> AddGameAsync()
    {
        var game = new SharedGameEntity
        {
            Id = Guid.NewGuid(),
            Title = "Phase Rules Game",
            YearPublished = 2024,
            Description = string.Empty,
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            MinPlayers = 1,
            MaxPlayers = 4,
            PlayingTimeMinutes = 60,
            MinAge = 10,
            Status = 1,
            CreatedBy = _userId,
            CreatedAt = DateTime.UtcNow,
        };
        _db!.SharedGames.Add(game);
        await _db.SaveChangesAsync(Ct);
        return game.Id;
    }

    private async Task AddPdfWithChunkAsync(Guid gameId, bool isPublic, string text, bool isActiveForRag = true)
    {
        var pdfId = Guid.NewGuid();
        _db!.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            FileName = $"rules-{pdfId:N}.pdf",
            FilePath = $"/tmp/rules-{pdfId:N}.pdf",
            FileSizeBytes = 2048,
            ContentType = "application/pdf",
            UploadedByUserId = _userId,
            UploadedAt = DateTime.UtcNow,
            ProcessingState = "Ready",
            ProcessedAt = DateTime.UtcNow,
            SharedGameId = gameId,
            IsPublic = isPublic,
            IsActiveForRag = isActiveForRag,
            Language = "en",
        });
        _db.TextChunks.Add(new TextChunkEntity
        {
            PdfDocumentId = pdfId,
            GameId = gameId,
            SharedGameId = gameId,
            ChunkIndex = 0,
            PageNumber = 1,
            Content = text,
            CharacterCount = text.Length,
            Level = 0,
            CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(Ct);
    }
}
