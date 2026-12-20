using System.Net;
using System.Text.Json;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.BoundedContexts.UserLibrary.Domain.ValueObjects;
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
/// confronto con quella attesa passerebbe per niente. Il doppio firma ogni chiave, e non ha stato da portare da un
/// test all'altro: la copertina attesa è un indirizzo vero, e dice quale livello ha vinto.
/// </remarks>
public sealed class MyConversationsHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "chat_conversations")
{
    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IBlobStorageService>();
            services.AddSingleton<IBlobStorageService, SigningOnlyBlobStorage>();
        }));

    /// <summary>
    /// Firma ogni chiave con un indirizzo che la contiene, sempre lo stesso per la stessa chiave, e non sa fare altro.
    /// </summary>
    /// <remarks>
    /// Sta qui e non in <c>Api.DevTools</c>: quella cartella non si compila in Release, e la CI compila i test in
    /// Release. Il gestore e <see cref="CoverUrlResolver"/> chiedono allo storage solo di firmare; ogni altra chiamata
    /// lancia, così un uso nuovo sul percorso di questi test si vede invece di avere una risposta inventata.
    /// </remarks>
    private sealed class SigningOnlyBlobStorage : IBlobStorageService
    {
        public Task<string?> GetPresignedUrlForRawKeyAsync(string rawKey, int? expirySeconds = null) =>
            Task.FromResult<string?>($"https://storage.example.test/{rawKey}?expiry={expirySeconds}");

        public Task<BlobStorageResult> StoreAsync(
            Stream stream, string fileName, BlobCategory category, string resourceKey, CancellationToken ct = default) =>
            throw Unused();

        public Task<Stream?> RetrieveAsync(
            string fileId, BlobCategory category, string resourceKey, CancellationToken ct = default) =>
            throw Unused();

        public Task<bool> DeleteAsync(
            string fileId, BlobCategory category, string resourceKey, CancellationToken ct = default) =>
            throw Unused();

        public Task<bool> ExistsAsync(
            string fileId, BlobCategory category, string resourceKey, CancellationToken cancellationToken = default) =>
            throw Unused();

        public string GetStoragePath(string fileId, BlobCategory category, string resourceKey, string fileName) =>
            throw Unused();

        public Task<string?> GetPresignedDownloadUrlAsync(
            string fileId, BlobCategory category, string resourceKey, int? expirySeconds = null) =>
            throw Unused();

        public Task<bool> DeleteRawKeyAsync(string rawKey, CancellationToken ct = default) => throw Unused();

        public Task<bool> StoreRawKeyAsync(
            string rawKey, Stream stream, string contentType, CancellationToken ct = default) =>
            throw Unused();

        public Task<Stream?> RetrieveRawKeyAsync(string rawKey, CancellationToken ct = default) => throw Unused();

        private static NotSupportedException Unused() =>
            new("Questi test chiedono allo storage solo di firmare una chiave.");
    }
}

/// <summary>
/// #5367 (D9): <c>GET /api/v1/chat-threads/conversations</c>, «Le tue conversazioni». Una riga per thread del
/// chiamante che ha qualcosa da mostrare, col suo gioco, dalla più recente.
/// </summary>
/// <remarks>
/// Restano fuori i thread vuoti o coi soli messaggi cancellati, quelli dell'assistente in partita, quelli su un
/// gioco cancellato, del catalogo o privato, e quelli su un gioco del catalogo per cui il chiamante non ha una voce di
/// libreria (#5400): nessuno di loro si può riaprire nella chat del gioco, perché la rotta della chat manda un gioco
/// del catalogo fuori dalla libreria a <c>/games/{id}</c>. Una voce in qualunque stato basta, la lista dei desideri
/// compresa; un gioco privato non chiede una voce. Per questo i test che seminano un thread del catalogo seminano anche
/// la voce del chiamante. I messaggi li scrive il repository, quindi il filtro sui cancellati legge il testo nel
/// formato vero.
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
        await SeedLibraryEntryAsync(catalogGame);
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
        // La voce anche sul gioco cancellato: a tenerlo fuori dev'essere la cancellazione, non la voce che manca.
        await SeedLibraryEntryAsync(liveGame);
        await SeedLibraryEntryAsync(deletedCatalogGame);
        var deletedPrivateGame = await SeedPrivateGameAsync("Buttato", isDeleted: true);
        var now = DateTime.UtcNow;
        var kept = await SaveThreadAsync(_userId, liveGame, isPrivate: false, t => Exchange(t, "Resta?", now.AddHours(-2)));
        await SaveThreadAsync(_userId, deletedCatalogGame, isPrivate: false, t => Exchange(t, "E questo?", now.AddHours(-1)));
        await SaveThreadAsync(_userId, deletedPrivateGame, isPrivate: true, t => Exchange(t, "E quello?", now.AddMinutes(-30)));

        var list = await GetConversationsAsync();

        IdsOf(list).Should().Equal(kept);
        list.GetProperty("totalCount").GetInt32().Should().Be(1);
    }

    /// <summary>
    /// A thread on no game, neither of the catalog nor private, cannot be reopened in the chat of a game. It is left
    /// out by the query, before the count: were it let through, the handler would skip the row and the total would
    /// count a row the list does not show.
    /// </summary>
    [Fact]
    public async Task AConversationWithoutAGame_IsLeftOut()
    {
        var gameId = await SeedCatalogGameAsync("Carcassonne");
        await SeedLibraryEntryAsync(gameId);
        var now = DateTime.UtcNow;
        var kept = await SaveThreadAsync(_userId, gameId, isPrivate: false, t => Exchange(t, "Resta?", now.AddHours(-2)));
        await SaveThreadAsync(
            _userId, gameId: null, isPrivate: false, t => Exchange(t, "E senza gioco?", now.AddHours(-1)));

        var list = await GetConversationsAsync();

        IdsOf(list).Should().Equal(kept);
        list.GetProperty("totalCount").GetInt32().Should().Be(1, "the thread without a game is not counted either");
    }

    /// <summary>
    /// The library entry that gives a catalog game its personal cover is the caller's. Another user's entry on the
    /// same game, with a cover of their own, does not reach the caller's row: the caller's entry has no cover of its
    /// own, so the caller gets the cover every card of the game has.
    /// </summary>
    /// <remarks>
    /// A regression guard, green before #5400 too. Since #5400 a catalog row needs the caller's entry, so the caller has
    /// one here, without a cover: the other user's cover must not take its place.
    /// </remarks>
    [Fact]
    public async Task ACatalogConversation_NeverCarriesTheLibraryCoverOfAnotherUser()
    {
        var gameId = await SeedCatalogGameAsync("Carcassonne", game => game.PdfCoverR2Key = $"pdf-covers/{game.Id:N}");
        await SeedLibraryEntryAsync(gameId);
        var otherUser = await CreateOtherUserAsync();
        await SeedLibraryEntryAsync(
            gameId, customCoverR2Key: $"user-covers/{otherUser:N}/{gameId:N}", userId: otherUser);
        await SaveThreadAsync(
            _userId, gameId, isPrivate: false, t => Exchange(t, "Di chi è la copertina?", DateTime.UtcNow));

        var row = SingleRow(await GetConversationsAsync());

        var coverUrl = row.GetProperty("game").GetProperty("coverUrl").GetString();
        coverUrl.Should().NotContain(otherUser.ToString("N"), "another user's personal cover is theirs");
        var expectedCover = await ExpectedCatalogCoverAsync(gameId);
        expectedCover.Should().Contain(
            "pdf-covers", "the caller's entry has no cover of its own, so the cover of the game wins");
        coverUrl.Should().Be(expectedCover);
    }

    /// <summary>
    /// #5400: removing a catalog game from the library deletes the entry and leaves its threads. The chat route sends a
    /// catalog game out of the library to <c>/games/{id}</c>, where the conversation is not, so the list leaves the
    /// thread out, before the count. The thread stays in the database: with the game back in the library, the row is
    /// back too.
    /// </summary>
    [Fact]
    [Trait("Issue", "5400")]
    public async Task ACatalogConversation_OnAGameTakenOutOfTheLibrary_IsLeftOut_AndNotCounted_UntilTheGameIsBack()
    {
        var kept = await SeedCatalogGameAsync("Carcassonne");
        var removed = await SeedCatalogGameAsync("Azul");
        await SeedLibraryEntryAsync(kept);
        await SeedLibraryEntryAsync(removed);
        var now = DateTime.UtcNow;
        var a = await SaveThreadAsync(_userId, kept, isPrivate: false, t => Exchange(t, "Resta?", now.AddHours(-2)));
        // Più recente di A: se entrasse, verrebbe per primo.
        var b = await SaveThreadAsync(_userId, removed, isPrivate: false, t => Exchange(t, "E questo?", now.AddHours(-1)));

        await SendAsync(HttpMethod.Delete, $"/api/v1/library/games/{removed}", HttpStatusCode.NoContent);

        var without = await GetConversationsAsync();

        IdsOf(without).Should().Equal(a);
        without.GetProperty("totalCount").GetInt32().Should().Be(1, "the thread of the removed game is not counted either");

        await SendAsync(HttpMethod.Post, $"/api/v1/library/games/{removed}", HttpStatusCode.Created);

        var with = await GetConversationsAsync();

        IdsOf(with).Should().Equal(b, a);
        with.GetProperty("totalCount").GetInt32().Should().Be(2);
    }

    /// <summary>Every state of a library entry, so that a state added later is covered too.</summary>
    public static TheoryData<GameStateType> EveryEntryState => new(Enum.GetValues<GameStateType>());

    /// <summary>
    /// #5400: an entry in any state is in the library, for the chat route as for this list. The wishlist is a state of
    /// the entry (<c>GameStateType.Wishlist</c>), and the chat opens on it; so is a game on loan.
    /// </summary>
    [Theory]
    [Trait("Issue", "5400")]
    [MemberData(nameof(EveryEntryState))]
    public async Task ACatalogConversation_OnAnEntryInAnyState_IsListed(GameStateType state)
    {
        var gameId = await SeedCatalogGameAsync("Carcassonne");
        await SeedLibraryEntryAsync(gameId, state: state);
        var threadId = await SaveThreadAsync(
            _userId, gameId, isPrivate: false, t => Exchange(t, "Lo compro?", DateTime.UtcNow));

        var list = await GetConversationsAsync();

        IdsOf(list).Should().Equal(threadId);
        list.GetProperty("totalCount").GetInt32().Should().Be(1);
    }

    /// <summary>
    /// #5400: the entry that keeps a catalog conversation in the list is the caller's. Another user's entry on the same
    /// game does not put the game in the caller's library.
    /// </summary>
    [Fact]
    [Trait("Issue", "5400")]
    public async Task AnotherUsersLibraryEntry_DoesNotListMyConversation()
    {
        var gameId = await SeedCatalogGameAsync("Carcassonne");
        var otherUser = await CreateOtherUserAsync();
        await SeedLibraryEntryAsync(gameId, userId: otherUser);
        await SaveThreadAsync(_userId, gameId, isPrivate: false, t => Exchange(t, "È mio?", DateTime.UtcNow));

        var list = await GetConversationsAsync();

        IdsOf(list).Should().BeEmpty();
        list.GetProperty("totalCount").GetInt32().Should().Be(0);
    }

    /// <summary>
    /// #5400: the private game is not asked for an entry. Its chat answers while the private game is there, and the
    /// list already leaves out a deleted one.
    /// </summary>
    [Fact]
    [Trait("Issue", "5400")]
    public async Task APrivateConversation_NeedsNoLibraryEntry()
    {
        var gameId = await SeedPrivateGameAsync("Il prototipo");
        var threadId = await SaveThreadAsync(_userId, gameId, isPrivate: true, t => Exchange(t, "Chi comincia?", DateTime.UtcNow));
        (await LibraryEntryCountAsync(_userId)).Should().Be(0, "the caller has no library entry at all");

        var list = await GetConversationsAsync();

        IdsOf(list).Should().Equal(threadId);
        list.GetProperty("totalCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task AConversationWithOnlyDeletedMessages_IsLeftOut()
    {
        var gameId = await SeedCatalogGameAsync("Carcassonne");
        await SeedLibraryEntryAsync(gameId);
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
        await SeedLibraryEntryAsync(gameId);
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
        Guid userId, Guid? gameId, bool isPrivate, Action<ChatThread> fill, Guid? liveSessionId = null)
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

    /// <summary>A library entry on a catalog game, the caller's unless another user is named.</summary>
    private async Task SeedLibraryEntryAsync(
        Guid sharedGameId,
        string? customCoverR2Key = null,
        Guid? userId = null,
        GameStateType state = GameStateType.Owned)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        db.UserLibraryEntries.Add(new UserLibraryEntryEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId ?? _userId,
            SharedGameId = sharedGameId,
            AddedAt = DateTime.UtcNow,
            CustomCoverR2Key = customCoverR2Key,
            CurrentState = (int)state,
        });
        await db.SaveChangesAsync(Ct);
    }

    private async Task<int> LibraryEntryCountAsync(Guid userId)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.UserLibraryEntries.CountAsync(e => e.UserId == userId, Ct);
    }

    /// <summary>A request of the caller to another route, with the status it must answer.</summary>
    private async Task SendAsync(HttpMethod method, string url, HttpStatusCode expected)
    {
        using var response = await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(method, url, _token), Ct);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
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
