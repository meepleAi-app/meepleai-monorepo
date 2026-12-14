using System.Net;
using System.Text.Json;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.DevTools.MockImpls;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Services.Pdf;
using Api.SharedKernel.Domain.Covers;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Api.Tests.Integration.KnowledgeBase;

/// <summary>
/// La fixture di <see cref="MyConversationsEndpointTests"/>: host per classe, database per test.
/// </summary>
/// <remarks>
/// Lo storage locale dei test non firma nessun indirizzo, quindi ogni copertina del catalogo sarebbe null e il
/// confronto con quella attesa passerebbe per niente. Il doppio firma ogni chiave, e questi test non gli fanno
/// salvare niente, quindi non porta stato da un test all'altro: la copertina attesa è un indirizzo vero, e dice
/// quale livello ha vinto.
/// </remarks>
public sealed class MyConversationsHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "chat_conversations")
{
    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IBlobStorageService>();
            services.AddSingleton<IBlobStorageService, MockBlobStorageService>();
        }));
}

/// <summary>
/// #5367 (D9): <c>GET /api/v1/chat-threads/conversations</c>, «Le tue conversazioni». Una riga per thread del
/// chiamante che ha qualcosa da mostrare, col suo gioco, dalla più recente.
/// </summary>
/// <remarks>
/// Restano fuori i thread vuoti o coi soli messaggi cancellati, quelli dell'assistente in partita e quelli su un
/// gioco cancellato, del catalogo o privato: nessuno di loro si può riaprire nella chat del gioco. I messaggi li
/// scrive il repository, quindi il filtro sui cancellati legge il testo nel formato vero.
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5367")]
public sealed class MyConversationsEndpointTests
    : IClassFixture<MyConversationsHostFixture>, IAsyncLifetime
{
    private const string Url = "/api/v1/chat-threads/conversations";

    private readonly MyConversationsHostFixture _hostFixture;
    private HttpClient _client = null!;
    private string _token = null!;
    private Guid _userId;

    public MyConversationsEndpointTests(MyConversationsHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // 🔴 BeginTestAsync prima di ogni uso della factory.
        await _hostFixture.BeginTestAsync();
        _client = _hostFixture.Factory.CreateClient();

        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (_userId, _token) = await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: Ct);
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Conversations_AreTheCallersThreadsWithMessages_NewestFirst()
    {
        var catalogGame = await SeedCatalogGameAsync("Carcassonne");
        var privateGame = await SeedPrivateGameAsync("Il prototipo");
        var now = DateTime.UtcNow;

        var a = await SaveThreadAsync(_userId, catalogGame, isPrivate: false, t => Exchange(t, "Come si conta il prato?", now.AddHours(-2)));
        var b = await SaveThreadAsync(_userId, privateGame, isPrivate: true, t => Exchange(t, "Chi comincia?", now.AddHours(-1)));
        // Più recenti di A e B: se uno entrasse, verrebbe per primo.
        await SaveThreadAsync(_userId, catalogGame, isPrivate: false, _ => { }); // C: vuoto
        await SaveThreadAsync(
            _userId, catalogGame, isPrivate: false, t => Exchange(t, "Tocca a me?", now.AddMinutes(-10)),
            liveSessionId: Guid.NewGuid()); // D: l'assistente in partita
        var otherUser = await CreateOtherUserAsync();
        await SaveThreadAsync(otherUser, catalogGame, isPrivate: false, t => Exchange(t, "E il mio?", now.AddMinutes(-5))); // E

        var list = await GetConversationsAsync();

        IdsOf(list).Should().Equal(b, a);
        list.GetProperty("totalCount").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task ACatalogConversation_CarriesTheGame_AndNoTitleUntilRenamed()
    {
        var gameId = await SeedCatalogGameAsync("Carcassonne", game =>
        {
            game.TintAuto = GameTint.Bosco;
            game.TintOverride = GameTint.Petrolio;
            game.PdfCoverR2Key = $"pdf-covers/{game.Id:N}";
        });
        await SeedLibraryEntryAsync(gameId, customCoverR2Key: $"user-covers/{_userId:N}/{gameId:N}");
        var now = DateTime.UtcNow;
        var threadId = await SaveThreadAsync(_userId, gameId, isPrivate: false, thread =>
        {
            Exchange(thread, "Si può mettere una tessera ovunque?", now.AddMinutes(-3));
            Exchange(thread, "Quanti seguaci ho?", now.AddMinutes(-2));
            thread.DeleteMessage(thread.Messages[0].Id, _userId);
        });

        var row = SingleRow(await GetConversationsAsync());

        row.GetProperty("id").GetGuid().Should().Be(threadId);
        row.GetProperty("title").ValueKind.Should().Be(JsonValueKind.Null);
        row.GetProperty("firstQuestion").GetString().Should().Be("Quanti seguaci ho?");
        var game = row.GetProperty("game");
        game.GetProperty("id").GetGuid().Should().Be(gameId);
        game.GetProperty("isPrivate").GetBoolean().Should().BeFalse();
        game.GetProperty("title").GetString().Should().Be("Carcassonne");
        game.GetProperty("tint").GetString().Should().Be("Petrolio");
        // La copertina della card per questo utente: la sua vince su quella del PDF, quindi il gestore ha letto la
        // voce di libreria del chiamante.
        var expectedCover = await ExpectedCatalogCoverAsync(gameId);
        expectedCover.Should().Contain("user-covers");
        game.GetProperty("coverUrl").GetString().Should().Be(expectedCover);

        var renamed = await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(
                HttpMethod.Patch, $"/api/v1/chat-threads/{threadId}", _token, new { title = "Seguaci" }),
            Ct);
        renamed.StatusCode.Should().Be(HttpStatusCode.OK, await renamed.Content.ReadAsStringAsync(Ct));

        SingleRow(await GetConversationsAsync()).GetProperty("title").GetString().Should().Be("Seguaci");
    }

    [Fact]
    public async Task APrivateConversation_CarriesThePrivateGame_WithTheHouseTint()
    {
        const string Thumbnail = "https://images.example.test/prototipo-thumb.png";
        var gameId = await SeedPrivateGameAsync("Il prototipo", imageUrl: null, thumbnailUrl: Thumbnail);
        var threadId = await SaveThreadAsync(_userId, gameId, isPrivate: true, t => Exchange(t, "Come si vince?", DateTime.UtcNow));

        var row = SingleRow(await GetConversationsAsync());

        row.GetProperty("id").GetGuid().Should().Be(threadId);
        row.GetProperty("firstQuestion").GetString().Should().Be("Come si vince?");
        var game = row.GetProperty("game");
        game.GetProperty("id").GetGuid().Should().Be(gameId);
        game.GetProperty("isPrivate").GetBoolean().Should().BeTrue();
        game.GetProperty("title").GetString().Should().Be("Il prototipo");
        game.GetProperty("tint").GetString().Should().Be("Terracotta");
        game.GetProperty("coverUrl").GetString().Should().Be(Thumbnail);
    }

    [Fact]
    public async Task AConversationOnADeletedGame_IsLeftOut()
    {
        var liveGame = await SeedCatalogGameAsync("Carcassonne");
        var deletedCatalogGame = await SeedCatalogGameAsync("Ritirato", game => game.IsDeleted = true);
        var deletedPrivateGame = await SeedPrivateGameAsync("Buttato", isDeleted: true);
        var now = DateTime.UtcNow;
        var kept = await SaveThreadAsync(_userId, liveGame, isPrivate: false, t => Exchange(t, "Resta?", now.AddHours(-2)));
        await SaveThreadAsync(_userId, deletedCatalogGame, isPrivate: false, t => Exchange(t, "E questo?", now.AddHours(-1)));
        await SaveThreadAsync(_userId, deletedPrivateGame, isPrivate: true, t => Exchange(t, "E quello?", now.AddMinutes(-30)));

        var list = await GetConversationsAsync();

        IdsOf(list).Should().Equal(kept);
        list.GetProperty("totalCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task AConversationWithOnlyDeletedMessages_IsLeftOut()
    {
        var gameId = await SeedCatalogGameAsync("Carcassonne");
        var now = DateTime.UtcNow;
        var kept = await SaveThreadAsync(_userId, gameId, isPrivate: false, t => Exchange(t, "Resta?", now.AddHours(-2)));
        var emptied = await SaveThreadAsync(_userId, gameId, isPrivate: false, t => Exchange(t, "Sparisce?", now.AddHours(-1)));
        await DeleteEveryMessageAsync(emptied);

        var list = await GetConversationsAsync();

        IdsOf(list).Should().Equal(kept);
        list.GetProperty("totalCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task PagesFollowTheOrder()
    {
        var gameId = await SeedCatalogGameAsync("Carcassonne");
        var now = DateTime.UtcNow;
        var a = await SaveThreadAsync(_userId, gameId, isPrivate: false, t => Exchange(t, "Prima?", now.AddHours(-2)));
        var b = await SaveThreadAsync(_userId, gameId, isPrivate: false, t => Exchange(t, "Dopo?", now.AddHours(-1)));

        var second = await GetConversationsAsync("?page=2&pageSize=1");

        IdsOf(second).Should().Equal(a);
        second.GetProperty("page").GetInt32().Should().Be(2);
        second.GetProperty("pageSize").GetInt32().Should().Be(1);
        second.GetProperty("totalCount").GetInt32().Should().Be(2);

        var capped = await GetConversationsAsync("?pageSize=500");

        capped.GetProperty("pageSize").GetInt32().Should().Be(100);
        IdsOf(capped).Should().Equal(b, a);
    }

    // ─── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>A question and its answer, the way the chat saves them; the answer is the last message.</summary>
    private static void Exchange(ChatThread thread, string question, DateTime answeredAt) =>
        thread.RecordExchange(question, answeredAt.AddSeconds(-5), "Una risposta.", answeredAt, [], null, null);

    private async Task<Guid> SaveThreadAsync(
        Guid userId, Guid gameId, bool isPrivate, Action<ChatThread> fill, Guid? liveSessionId = null)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IChatThreadRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var thread = new ChatThread(Guid.NewGuid(), userId, gameId, liveSessionId: liveSessionId, gameIsPrivate: isPrivate);
        fill(thread);
        await repository.AddAsync(thread, Ct);
        await unitOfWork.SaveChangesAsync(Ct);
        return thread.Id;
    }

    /// <summary>Every message deleted, as the delete route does it: read, delete, saved by the repository.</summary>
    private async Task DeleteEveryMessageAsync(Guid threadId)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IChatThreadRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var thread = await repository.GetByIdAsync(threadId, Ct);
        foreach (var message in thread!.Messages.ToList())
        {
            thread.DeleteMessage(message.Id, _userId);
        }

        await repository.UpdateAsync(thread, Ct);
        await unitOfWork.SaveChangesAsync(Ct);
    }

    private async Task<Guid> SeedCatalogGameAsync(string title, Action<SharedGameEntity>? configure = null)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var game = new SharedGameEntity
        {
            Id = Guid.NewGuid(),
            Title = title,
            Description = "Integration test game",
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            YearPublished = 2024,
            MinPlayers = 2,
            MaxPlayers = 4,
            PlayingTimeMinutes = 45,
            MinAge = 8,
            Status = 1,
            CreatedBy = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow,
        };
        configure?.Invoke(game);
        db.SharedGames.Add(game);
        await db.SaveChangesAsync(Ct);
        return game.Id;
    }

    private async Task<Guid> SeedPrivateGameAsync(
        string title, string? imageUrl = null, string? thumbnailUrl = null, bool isDeleted = false)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var game = new PrivateGameEntity
        {
            Id = Guid.NewGuid(),
            OwnerId = _userId,
            Title = title,
            MinPlayers = 1,
            MaxPlayers = 4,
            Source = PrivateGameSource.Manual,
            ImageUrl = imageUrl,
            ThumbnailUrl = thumbnailUrl,
            IsDeleted = isDeleted,
            DeletedAt = isDeleted ? DateTime.UtcNow : null,
        };
        db.PrivateGames.Add(game);
        await db.SaveChangesAsync(Ct);
        return game.Id;
    }

    private async Task SeedLibraryEntryAsync(Guid sharedGameId, string customCoverR2Key)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        db.UserLibraryEntries.Add(new UserLibraryEntryEntity
        {
            Id = Guid.NewGuid(),
            UserId = _userId,
            SharedGameId = sharedGameId,
            AddedAt = DateTime.UtcNow,
            CustomCoverR2Key = customCoverR2Key,
        });
        await db.SaveChangesAsync(Ct);
    }

    private async Task<Guid> CreateOtherUserAsync()
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, _) = await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: Ct);
        return userId;
    }

    /// <summary>The cover of the card for the caller, resolved as the library does it, from what the scope reads.</summary>
    private async Task<string?> ExpectedCatalogCoverAsync(Guid sharedGameId)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var blob = scope.ServiceProvider.GetRequiredService<IBlobStorageService>();

        var game = await db.SharedGames.AsNoTracking()
            .Include(g => g.CoverAssignments)
            .SingleAsync(g => g.Id == sharedGameId, Ct);
        var entry = await db.UserLibraryEntries.AsNoTracking()
            .SingleOrDefaultAsync(e => e.UserId == _userId && e.SharedGameId == sharedGameId, Ct);

        return await CoverUrlResolver.ResolveForUserAsync(game, entry, CoverContext.Card, blob);
    }

    private async Task<JsonElement> GetConversationsAsync(string queryString = "")
    {
        var response = await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, Url + queryString, _token), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }

    private static List<Guid> IdsOf(JsonElement list) =>
        list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();

    private static JsonElement SingleRow(JsonElement list) =>
        list.GetProperty("items").EnumerateArray().Should().ContainSingle().Which;
}
