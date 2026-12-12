using System.Net;
using System.Text.Json;
using Api.BoundedContexts.EntityRelationships.Domain.Aggregates;
using Api.BoundedContexts.EntityRelationships.Domain.Enums;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Services;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.Integration.KnowledgeBase;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Xunit;

namespace Api.Tests.Integration.DocumentProcessing;

/// <summary>
/// La fixture di <see cref="DeletePdfKbCacheIntegrationTests"/>: una cache ibrida che ricorda davvero. Gli
/// host di integrazione ne montano una che richiama sempre la fabbrica, e con quella «leggi, cancella,
/// rileggi» passa qualunque cosa faccia il codice (vedi <see cref="RememberingHybridCache"/>).
/// </summary>
public sealed class DeletePdfKbCacheHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "pdf_delete_cache")
{
    internal RememberingHybridCache HybridCache { get; } = new();

    /// <summary>
    /// Acceso, l'invalidazione della cache delle risposte AI risponde come una richiesta interrotta: è il
    /// punto del gestore che, dopo il commit, lascia passare un annullamento invece di inghiottirlo.
    /// Vive quanto la classe: ogni test lo riporta a spento.
    /// </summary>
    internal bool AiCacheCancelsInvalidation { get; set; }

    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHybridCacheService>();
            services.AddSingleton<IHybridCacheService>(HybridCache);

            var aiCache = new Mock<IAiResponseCacheService>();
            aiCache
                .Setup(c => c.InvalidateGameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(() => AiCacheCancelsInvalidation
                    ? Task.FromCanceled(new CancellationToken(canceled: true))
                    : Task.CompletedTask);
            services.RemoveAll<IAiResponseCacheService>();
            services.AddSingleton<IAiResponseCacheService>(aiCache.Object);
        }));
}

/// <summary>
/// #4308: cancellato un PDF (<c>DELETE /api/v1/pdf/{pdfId}</c>), la riga sparisce dal database ma
/// <c>GET /api/v1/kb-docs</c> («I miei documenti») continua a elencarlo, e il documento e i suoi passaggi
/// restano leggibili, finché non scade la cache. <c>DeletePdfCommandHandler</c> svuotava la cache delle
/// risposte AI e quella semantica, non quella ibrida.
/// </summary>
/// <remarks>
/// Su Postgres, via HTTP. Il proprietario ha un secondo PDF che fa da controllo: la cancellazione di uno non
/// deve portarsi via l'altro, e un elenco vuoto non proverebbe che l'elenco è stato riletto.
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "4308")]
[Trait("Issue", "4626")]
public sealed class DeletePdfKbCacheIntegrationTests
    : IClassFixture<DeletePdfKbCacheHostFixture>, IAsyncLifetime
{
    private readonly DeletePdfKbCacheHostFixture _hostFixture;
    private HttpClient _client = null!;
    private string _token = null!;
    private Guid _userId;
    private Guid _gameId;
    private Guid _otherGameId;
    private Guid _pdfId;
    private Guid _controlPdfId;

    public DeletePdfKbCacheIntegrationTests(DeletePdfKbCacheHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _hostFixture.BeginTestAsync();
        // La cache e l'interruttore vivono quanto la classe: ogni test parte da vuota e da spento.
        _hostFixture.HybridCache.Clear();
        _hostFixture.AiCacheCancelsInvalidation = false;
        _client = _hostFixture.Factory.CreateClient();

        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (_userId, _token) = await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: Ct);

        _gameId = await SeedPrivateGameAsync(db, "Il mio prototipo");
        _otherGameId = await SeedPrivateGameAsync(db, "Un altro prototipo");
        _pdfId = await PrivateGameKbSeed.IndexPdfAsync(db, _userId, _gameId, "Ready", Ct,
            ("At setup each player draws five cards.", QueryVectorEmbeddings.Axis(1f, 0f)));
        _controlPdfId = await PrivateGameKbSeed.IndexPdfAsync(db, _userId, _otherGameId, "Ready", Ct,
            ("In the other prototype each player draws seven tiles.", QueryVectorEmbeddings.Axis(0f, 1f)));
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// «I miei documenti» tiene l'elenco in cache per cinque minuti. Chi l'ha guardato prima di cancellare il
    /// PDF non deve ritrovarci un documento che non esiste più.
    /// </summary>
    [Fact]
    public async Task DeletingAPdf_TakesItOutOfTheOwnersCachedList()
    {
        // La prima lettura mette l'elenco in cache: è il caso che conta.
        (await ListedDocumentsAsync()).Should().BeEquivalentTo(new[] { _pdfId, _controlPdfId });

        var response = await DeletePdfAsync(_pdfId);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        (await PdfExistsAsync(_pdfId)).Should().BeFalse("the row is gone: the list must not keep showing it");
        (await ListedDocumentsAsync()).Should().BeEquivalentTo(new[] { _controlPdfId });
    }

    /// <summary>
    /// Il documento e i suoi passaggi stanno in cache anche loro (<c>kbDoc:</c>, <c>kbChunks:</c>), i passaggi
    /// per mezz'ora e col testo dentro. Chi li aveva aperti non deve poterli rileggere.
    /// </summary>
    [Fact]
    public async Task ADocumentReadBefore_CannotBeReadAfterItsPdfIsDeleted()
    {
        (await GetAsync($"/api/v1/kb-docs/{_pdfId}")).Should().Be(HttpStatusCode.OK);
        (await GetAsync($"/api/v1/kb-docs/{_pdfId}/chunks")).Should().Be(HttpStatusCode.OK);

        (await DeletePdfAsync(_pdfId)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await GetAsync($"/api/v1/kb-docs/{_pdfId}")).Should().Be(HttpStatusCode.NotFound);
        (await GetAsync($"/api/v1/kb-docs/{_pdfId}/chunks")).Should().Be(HttpStatusCode.NotFound);
        // Il PDF di controllo non c'entra.
        (await GetAsync($"/api/v1/kb-docs/{_controlPdfId}")).Should().Be(HttpStatusCode.OK);
    }

    /// <summary>
    /// Un PDF che un altro gioco usa ancora non si cancella: la riga resta (#2949), l'elenco non cambia, e quindi non
    /// c'è niente da invalidare. Qui il PDF è di un gioco privato e la richiesta non nomina nessun gioco: dal
    /// 2026-10-28 (#4627) il gioco a cui il PDF appartiene lo molla, cioè il suo collegamento sparisce e quello
    /// dell'altro gioco resta, e la risposta lo dice (200 «unlinked», non un 204). Per #4308 conta che la riga resti e
    /// che le etichette del documento non vengano toccate.
    /// </summary>
    [Fact]
    public async Task APdfLinkedFromOtherGames_SurvivesTheDelete_AndItsCachesAreLeftAlone()
    {
        await LinkGameToPdfAsync(_gameId, _pdfId);
        await LinkGameToPdfAsync(_otherGameId, _pdfId);
        (await ListedDocumentsAsync()).Should().BeEquivalentTo(new[] { _pdfId, _controlPdfId });

        var response = await DeletePdfAsync(_pdfId);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await LinkedGamesAsync(_pdfId)).Should().BeEquivalentTo(new[] { _otherGameId },
            "the game the PDF belongs to let go of it, the other game keeps using it");
        (await PdfExistsAsync(_pdfId)).Should().BeTrue("another game still uses it: the row survives");
        (await ListedDocumentsAsync()).Should().BeEquivalentTo(new[] { _pdfId, _controlPdfId });
        // Le due etichette del documento sono solo sue: nessuno le ha toccate. Né quella dell'elenco del proprietario:
        // se la cancellazione la togliesse qui, ricalcolerebbe l'elenco per niente.
        _hostFixture.HybridCache.RemovalsOf($"kbDoc:{_pdfId:N}").Should().Be(0);
        _hostFixture.HybridCache.RemovalsOf($"kbChunks:{_pdfId:N}").Should().Be(0);
        _hostFixture.HybridCache.RemovalsOf($"user:{_userId}").Should().Be(0);
    }

    /// <summary>
    /// Una cache che non si svuota vuol dire dati vecchi per qualche minuto, non una cancellazione fallita.
    /// </summary>
    [Fact]
    public async Task AnInvalidationThatFails_DoesNotFailTheDeletion()
    {
        _hostFixture.HybridCache.WhenRemoving(
            $"user:{_userId}",
            () => Task.FromException(new InvalidOperationException("La cache è giù: lo fa il test.")));

        var response = await DeletePdfAsync(_pdfId);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        (await PdfExistsAsync(_pdfId)).Should().BeFalse();
        // Senza queste righe il test passerebbe anche se l'invalidazione non venisse mai chiesta.
        _hostFixture.HybridCache.RemovalsOf($"user:{_userId}").Should().BeGreaterThan(0,
            "the deletion must have tried to clear the owner's list, and survived its failure");
        // Ciascuna etichetta è tentata per conto suo: il fallimento della prima non lascia leggibili il
        // documento e i suoi passaggi (30 minuti e più di cache) solo perché non è toccato a loro.
        _hostFixture.HybridCache.RemovalsOf($"kbDoc:{_pdfId:N}").Should().BeGreaterThan(0,
            "one tag failing must not stop the others from being tried");
        _hostFixture.HybridCache.RemovalsOf($"kbChunks:{_pdfId:N}").Should().BeGreaterThan(0,
            "one tag failing must not stop the others from being tried");
    }

    /// <summary>
    /// Il gestore lascia passare un annullamento (<see cref="OperationCanceledException"/>) dai passi che
    /// seguono il commit: se il client interrompe la richiesta lì, la riga è già cancellata. L'elenco non deve
    /// restare stantio per cinque minuti solo perché l'invalidazione stava in coda dopo quei passi.
    /// </summary>
    [Fact]
    public async Task ARequestAbortedAfterTheDeletion_StillTakesThePdfOutOfTheList()
    {
        (await ListedDocumentsAsync()).Should().BeEquivalentTo(new[] { _pdfId, _controlPdfId });
        _hostFixture.AiCacheCancelsInvalidation = true;

        try
        {
            await DeletePdfAsync(_pdfId);
        }
        catch (OperationCanceledException)
        {
            // La richiesta è interrotta: l'esito HTTP non interessa, interessa che cosa è rimasto.
        }
        finally
        {
            _hostFixture.AiCacheCancelsInvalidation = false;
        }

        (await PdfExistsAsync(_pdfId)).Should().BeFalse("the row was committed before the request was aborted");
        (await ListedDocumentsAsync()).Should().BeEquivalentTo(new[] { _controlPdfId });
    }

    /// <summary>
    /// #4626: Discover («Documenti recenti», <c>GET /api/v1/kb-docs/recent</c>) tiene per cinque minuti la lista
    /// condivisa dei PDF indicizzati (#5288: un indice cercabile) e pubblici (#5281) che non sono di un gioco privato, con le etichette
    /// <c>kb</c>/<c>discover</c>/<c>recentDocs</c>. Nessuno le toglieva: un PDF di catalogo cancellato restava nel feed
    /// e, aperto, dava 404. I PDF privati del test non compaiono mai nel feed.
    /// </summary>
    [Fact]
    public async Task DeletingACatalogPdf_TakesItOutOfTheDiscoverFeed()
    {
        var catalogPdf = await SeedCatalogPdfAsync("Catalog rulebook");
        var controlCatalogPdf = await SeedCatalogPdfAsync("Another catalog rulebook");
        // La prima lettura mette il feed in cache: è il caso che conta. I PDF privati del proprietario non ci sono.
        (await RecentDocumentsAsync()).Should().BeEquivalentTo(new[] { catalogPdf, controlCatalogPdf });

        var response = await DeletePdfAsync(catalogPdf);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        (await PdfExistsAsync(catalogPdf)).Should().BeFalse("the row is gone: the feed must not keep showing it");
        (await RecentDocumentsAsync()).Should().BeEquivalentTo(new[] { controlCatalogPdf });
        // L'etichetta giusta e solo quella: la cache finta toglie la voce per qualunque etichetta che porta, quindi
        // senza queste righe uno scambio (kb, discover) manderebbe lo stesso il test in verde. Le due larghe
        // svuoterebbero anche altre cache (come `user-docs` per l'elenco di tutti).
        _hostFixture.HybridCache.RemovalsOf("recentDocs").Should().BeGreaterThan(0);
        _hostFixture.HybridCache.RemovalsOf("kb").Should().Be(0);
        _hostFixture.HybridCache.RemovalsOf("discover").Should().Be(0);
    }

    /// <summary>
    /// La stessa prova per <c>DeleteKbDocumentCommandHandler</c> (la cancellazione admin, <c>DELETE /admin/pdfs/{id}</c>):
    /// usa lo stesso helper (<c>DeletedKbDocumentCaches</c>), quindi è la stessa regola, ma da un altro gestore.
    /// </summary>
    [Fact]
    public async Task AnAdminDeletingAKbDocument_TakesItOutOfTheDiscoverFeed()
    {
        var catalogPdf = await SeedCatalogPdfAsync("Catalog rulebook");
        var controlCatalogPdf = await SeedCatalogPdfAsync("Another catalog rulebook");
        (await RecentDocumentsAsync()).Should().BeEquivalentTo(new[] { catalogPdf, controlCatalogPdf });
        var adminToken = await CreateAdminTokenAsync();

        using var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Delete, $"/api/v1/admin/pdfs/{catalogPdf}", adminToken);
        var response = await _client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        (await PdfExistsAsync(catalogPdf)).Should().BeFalse();
        (await RecentDocumentsAsync()).Should().BeEquivalentTo(new[] { controlCatalogPdf });
        _hostFixture.HybridCache.RemovalsOf("recentDocs").Should().BeGreaterThan(0);
        _hostFixture.HybridCache.RemovalsOf("kb").Should().Be(0);
        _hostFixture.HybridCache.RemovalsOf("discover").Should().Be(0);
    }

    // ─── Supporto ────────────────────────────────────────────────

    /// <summary>
    /// Un PDF di catalogo come lo vede il feed: con un indice cercabile (#5288), pubblico (#5281: il feed è uno per
    /// tutti), di un gioco condiviso e di nessun gioco privato. Caricato dal proprietario del test, che quindi può
    /// cancellarlo da <c>DELETE /pdf/{id}</c>.
    /// </summary>
    private async Task<Guid> SeedCatalogPdfAsync(string title)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var gameId = Guid.NewGuid();
        db.SharedGames.Add(new SharedGameEntity
        {
            Id = gameId, Title = title, YearPublished = 2024, MinPlayers = 2,
            MaxPlayers = 4, PlayingTimeMinutes = 60, CreatedAt = DateTime.UtcNow,
        });

        var pdfId = Guid.NewGuid();
        db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            FileName = $"{title}.pdf",
            FilePath = $"/tmp/catalog-{pdfId:N}.pdf",
            FileSizeBytes = 1024,
            UploadedByUserId = _userId,
            ProcessingState = "Ready",
            ProcessedAt = DateTime.UtcNow,
            SharedGameId = gameId,
            IsPublic = true,
        });
        db.VectorDocuments.Add(new VectorDocumentEntity
        {
            Id = Guid.NewGuid(),
            PdfDocumentId = pdfId,
            SharedGameId = gameId,
            ChunkCount = 3,
            IndexingStatus = "completed",
            IndexedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(Ct);
        return pdfId;
    }

    private async Task<string> CreateAdminTokenAsync()
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, token) = await TestSessionHelper.CreateAdminSessionAsync(db, null, Ct);
        return token;
    }

    /// <summary>Gli id dei documenti nel feed di Discover.</summary>
    private async Task<List<Guid>> RecentDocumentsAsync()
    {
        var response = await _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get, "/api/v1/kb-docs/recent?limit=50", _token), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid())
            .ToList();
    }

    private async Task<Guid> SeedPrivateGameAsync(MeepleAiDbContext db, string title)
    {
        var gameId = Guid.NewGuid();
        db.PrivateGames.Add(new PrivateGameEntity
        {
            Id = gameId,
            OwnerId = _userId,
            Title = title,
            MinPlayers = 1,
            MaxPlayers = 4,
            Source = PrivateGameSource.Manual,
        });
        await db.SaveChangesAsync(Ct);
        return gameId;
    }

    private Task<HttpResponseMessage> DeletePdfAsync(Guid pdfId) =>
        _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Delete, $"/api/v1/pdf/{pdfId}", _token), Ct);

    /// <summary>Gli id dei documenti che il proprietario vede in «I miei documenti».</summary>
    private async Task<List<Guid>> ListedDocumentsAsync()
    {
        var response = await _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get, "/api/v1/kb-docs?state=all", _token), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid())
            .ToList();
    }

    private async Task<HttpStatusCode> GetAsync(string path)
    {
        var response = await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, path, _token), Ct);
        return response.StatusCode;
    }

    /// <summary>Un collegamento dal gioco al PDF, di chi ha caricato il PDF.</summary>
    private async Task LinkGameToPdfAsync(Guid gameId, Guid pdfId)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        db.EntityLinks.Add(EntityLink.Create(
            MeepleEntityType.Game, gameId,
            MeepleEntityType.KbCard, pdfId,
            EntityLinkType.RelatedTo, EntityLinkScope.User, _userId));
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>I giochi che hanno un collegamento al PDF.</summary>
    private async Task<List<Guid>> LinkedGamesAsync(Guid pdfId)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.EntityLinks
            .Where(l => l.TargetEntityId == pdfId
                && l.TargetEntityType == MeepleEntityType.KbCard
                && l.SourceEntityType == MeepleEntityType.Game)
            .Select(l => l.SourceEntityId)
            .ToListAsync(Ct);
    }

    private async Task<bool> PdfExistsAsync(Guid pdfId)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.PdfDocuments.IgnoreQueryFilters().AnyAsync(p => p.Id == pdfId, Ct);
    }
}
