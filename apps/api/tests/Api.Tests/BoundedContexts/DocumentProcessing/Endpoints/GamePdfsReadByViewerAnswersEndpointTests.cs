using System.Net;
using System.Text.Json;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Endpoints;

/// <summary>
/// La fixture di <see cref="GamePdfsReadByViewerAnswersEndpointTests"/>: host per classe, database per test (#4050).
/// </summary>
public sealed class GamePdfsReadByViewerAnswersHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "pdfs_read_by_answers");

/// <summary>
/// #5315, decisione dell'utente del 2026-12-13: <c>GET /api/v1/games/{id}/pdfs</c> dice per ogni PDF se le risposte di
/// chi chiede lo leggono (<c>readByViewerAnswers</c>), con la regola delle risposte: un PDF che chi chiede può leggere
/// (pubblico, o caricato da lui; nessuna eccezione per l'admin, ADR-101) con un indice cercabile (<c>KbIndex</c>:
/// completato, almeno un chunk, attivo per le risposte). Lo stato di elaborazione del PDF non decide: un PDF <c>Ready</c>
/// senza indice non lo leggono, uno rimesso in coda o con una rielaborazione fallita, e l'indice vecchio, sì.
/// </summary>
/// <remarks>
/// <para>
/// Prima la pagina del gioco dava a ogni PDF l'etichetta dallo stato di elaborazione: chi ha dichiarato il possesso vedeva
/// «pronto» sul PDF privato di un altro utente (lo può scaricare, #5281), mentre la fascia diceva «Regole da caricare»
/// perché le sue risposte non lo leggono.
/// </para>
/// <para>
/// La fascia della stessa pagina (<c>indexedDocumentCount</c> di <c>knowledge-base/{id}/status</c>) conta gli stessi PDF,
/// e i test lo verificano accanto al dato, così l'elenco e la fascia non si separano in silenzio (revisione di F2). Con
/// un'eccezione, che un test fissa: un PDF legacy che nomina sia il gioco del catalogo sia un gioco privato lo leggono le
/// risposte, quindi il dato è vero, e la fascia del gioco del catalogo non lo conta (#5280).
/// </para>
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "5315")]
public sealed class GamePdfsReadByViewerAnswersEndpointTests
    : IClassFixture<GamePdfsReadByViewerAnswersHostFixture>, IAsyncLifetime
{
    private const string Flag = "readByViewerAnswers";

    /// <summary>Chi ha caricato un PDF, per le righe della teoria.</summary>
    public enum Uploader
    {
        Me,
        Other,
    }

    private readonly GamePdfsReadByViewerAnswersHostFixture _hostFixture;
    private HttpClient _client = null!;

    private Guid _me;
    private string _myToken = null!;
    private Guid _other;
    private string _adminToken = null!;
    private Guid _gameId;

    public GamePdfsReadByViewerAnswersEndpointTests(GamePdfsReadByViewerAnswersHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // 🔴 BeginTestAsync prima di ogni uso dell'host: altrimenti i dati finiscono nel database di avvio.
        await _hostFixture.BeginTestAsync();
        _client = _hostFixture.Factory.CreateClient();

        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (_me, _myToken) = await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: Ct);
        (_other, _) = await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: Ct);
        (_, _adminToken) = await TestSessionHelper.CreateAdminSessionAsync(db, cancellationToken: Ct);
        _gameId = await TestSessionHelper.SeedSharedGameAsync(db, "Root");
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// La regola su un PDF del gioco del catalogo, per chi ha dichiarato di possedere il gioco: vede nell'elenco anche i
    /// PDF privati degli altri, perché li può scaricare (#5281), ma le sue risposte non li leggono. La fascia conta i PDF
    /// che l'elenco dice letti.
    /// </summary>
    [Theory]
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 3, true, true)]     // pubblico, indicizzato
    [InlineData(Uploader.Other, false, "Ready", KbIndex.CompletedStatus, 3, true, false)]   // privato di un altro
    [InlineData(Uploader.Me, false, "Ready", KbIndex.CompletedStatus, 3, true, true)]       // mio, indicizzato
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 3, false, false)]   // tolto dalle risposte
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 0, true, false)]    // Ready, indice vuoto
    [InlineData(Uploader.Other, true, "Ready", null, 0, true, false)]                       // Ready, nessun indice
    [InlineData(Uploader.Other, true, "Extracting", null, 0, true, false)]                  // in lavorazione
    [InlineData(Uploader.Other, true, "Ready", "processing", 3, true, false)]               // indice in scrittura
    [InlineData(Uploader.Other, true, "Pending", KbIndex.CompletedStatus, 3, true, true)]   // rimesso in coda, indice vecchio
    [InlineData(Uploader.Other, true, "Failed", KbIndex.CompletedStatus, 3, true, true)]    // rielaborazione fallita, indice vecchio
    public async Task ForADeclaredOwner_EachPdfSaysWhetherTheirAnswersReadIt(
        Uploader uploader,
        bool isPublic,
        string state,
        string? indexStatus,
        int chunks,
        bool isActiveForRag,
        bool expected)
    {
        await DeclareOwnershipAsync(_me);
        var pdfId = await SeedCatalogPdfAsync(
            uploader == Uploader.Me ? _me : _other, isPublic, state, indexStatus, chunks, isActiveForRag);

        var pdfs = await ListAsync($"/api/v1/games/{_gameId}/pdfs", _myToken);

        FlagOf(pdfs, pdfId).Should().Be(expected);
        (await BandIndexedCountAsync(_gameId, _myToken)).Should().Be(ReadCount(pdfs));
    }

    /// <summary>
    /// Il limite che il piano dice (decisione 12): un PDF legacy che nomina sia il gioco del catalogo sia un gioco privato
    /// (nessun caricamento di oggi ne crea uno). Le risposte lo leggono sul gioco del catalogo (il braccio per parole
    /// chiave filtra per le due colonne dei chunk), e il dato le segue; la fascia del gioco del catalogo non lo conta
    /// (#5280, come la libreria). Se la fascia cambia regola, questo test cambia con il piano.
    /// </summary>
    [Fact]
    public async Task ALegacyPdfOfBothGames_IsReadByTheAnswers_AndTheBandOfTheCatalogGameDoesNotCountIt()
    {
        await DeclareOwnershipAsync(_me);
        var privateGameId = await SeedPrivateGameAsync(_other);
        var legacy = await SeedPdfAsync(_other, _gameId, privateGameId, isPublic: true);

        var pdfs = await ListAsync($"/api/v1/games/{_gameId}/pdfs", _myToken);

        FlagOf(pdfs, legacy).Should().BeTrue();
        (await BandIndexedCountAsync(_gameId, _myToken)).Should().Be(0);
    }

    /// <summary>
    /// Il possesso non dichiarato è lo stato «bloccate» della fascia, che la pagina dice da sé: il dato resta del singolo
    /// PDF, e un PDF pubblico indicizzato le risposte lo leggono appena possono fare domande.
    /// </summary>
    [Fact]
    public async Task WithoutADeclaration_APublicIndexedPdfIsStillReadByTheAnswers()
    {
        var publicPdf = await SeedCatalogPdfAsync(_other, isPublic: true);

        var pdfs = await ListAsync($"/api/v1/games/{_gameId}/pdfs", _myToken);

        FlagOf(pdfs, publicPdf).Should().BeTrue();
    }

    /// <summary>
    /// L'admin vede nell'elenco tutti i PDF del gioco, ma le sue risposte leggono solo i pubblici e i suoi (ADR-101): il
    /// dato è quello delle sue risposte, non dell'elenco.
    /// </summary>
    [Fact]
    public async Task ForAnAdmin_TheListHasEveryPdf_AndTheFlagIsWhatTheirOwnAnswersRead()
    {
        var publicPdf = await SeedCatalogPdfAsync(_other, isPublic: true);
        var othersPrivate = await SeedCatalogPdfAsync(_other, isPublic: false);

        var pdfs = await ListAsync($"/api/v1/games/{_gameId}/pdfs", _adminToken);

        pdfs.Select(IdOf).Should().BeEquivalentTo([publicPdf, othersPrivate]);
        FlagOf(pdfs, publicPdf).Should().BeTrue();
        FlagOf(pdfs, othersPrivate).Should().BeFalse();
        (await BandIndexedCountAsync(_gameId, _adminToken)).Should().Be(ReadCount(pdfs));
    }

    /// <summary>Il gioco privato del proprietario: il suo PDF indicizzato lo leggono le sue risposte, quello in lavorazione no.</summary>
    [Fact]
    public async Task ForTheOwnerOfAPrivateGame_TheIndexedPdfIsRead_TheOneInProgressIsNot()
    {
        var privateGameId = await SeedPrivateGameAsync(_me);

        var indexed = await SeedPdfAsync(_me, sharedGameId: null, privateGameId, isPublic: false);
        var inProgress = await SeedPdfAsync(
            _me, sharedGameId: null, privateGameId, isPublic: false, state: "Embedding", indexStatus: null, chunks: 0);

        var pdfs = await ListAsync($"/api/v1/games/{privateGameId}/pdfs", _myToken);

        FlagOf(pdfs, indexed).Should().BeTrue();
        FlagOf(pdfs, inProgress).Should().BeFalse();
        (await BandIndexedCountAsync(privateGameId, _myToken)).Should().Be(ReadCount(pdfs));
    }

    /// <summary>
    /// La sandbox dell'admin legge la stessa query senza chi chiede: nessuna risposta di qualcuno da descrivere, e il
    /// campo resta assente, come negli altri endpoint che restituiscono un PDF.
    /// </summary>
    [Fact]
    public async Task TheAdminSandbox_ListsThePdfsWithoutTheFlag()
    {
        var publicPdf = await SeedCatalogPdfAsync(_other, isPublic: true);

        using var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get, $"/api/v1/admin/sandbox/shared-games/{_gameId}/documents", _adminToken);
        using var response = await _client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        using var json = JsonDocument.Parse(body);
        var pdf = json.RootElement.EnumerateArray().ToArray().Should().ContainSingle().Subject;
        IdOf(pdf).Should().Be(publicPdf);
        pdf.TryGetProperty(Flag, out _).Should().BeFalse();
    }

    // ─── Supporto ───────────────────────────────────────────────────────────────

    private async Task<JsonElement[]> ListAsync(string path, string token)
    {
        using var request = TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, path, token);
        using var response = await _client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("pdfs").EnumerateArray().Select(p => p.Clone()).ToArray();
    }

    private static Guid IdOf(JsonElement pdf) => pdf.GetProperty("id").GetGuid();

    /// <summary>Il dato del PDF <paramref name="pdfId"/>, che deve essere nell'elenco e portare il campo.</summary>
    private static bool FlagOf(IEnumerable<JsonElement> pdfs, Guid pdfId)
    {
        var pdf = pdfs.Should().ContainSingle(p => IdOf(p) == pdfId, "il PDF {0} è nell'elenco", pdfId).Subject;
        pdf.TryGetProperty(Flag, out var flag).Should().BeTrue("l'elenco dice per ogni PDF se le risposte di chi chiede lo leggono");
        return flag.GetBoolean();
    }

    /// <summary>I PDF che l'elenco dice letti dalle risposte di chi chiede.</summary>
    private static int ReadCount(IEnumerable<JsonElement> pdfs) =>
        pdfs.Count(p => p.TryGetProperty(Flag, out var flag) && flag.GetBoolean());

    /// <summary>
    /// Ciò che conta la fascia della pagina del gioco per chi chiede: <c>indexedDocumentCount</c> di
    /// <c>GET /api/v1/knowledge-base/{id}/status</c>, i PDF del gioco che le sue risposte leggono.
    /// </summary>
    private async Task<int> BandIndexedCountAsync(Guid gameId, string token)
    {
        using var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get, $"/api/v1/knowledge-base/{gameId}/status", token);
        using var response = await _client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("indexedDocumentCount").GetInt32();
    }

    private async Task<Guid> SeedPrivateGameAsync(Guid ownerId)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var privateGameId = Guid.NewGuid();
        db.PrivateGames.Add(new PrivateGameEntity
        {
            Id = privateGameId,
            OwnerId = ownerId,
            Title = "Il mio prototipo",
            MinPlayers = 1,
            MaxPlayers = 4,
            Source = PrivateGameSource.Manual,
        });
        await db.SaveChangesAsync(Ct);
        return privateGameId;
    }

    private async Task DeclareOwnershipAsync(Guid userId)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        await TestSessionHelper.SeedOwnedLibraryGameAsync(db, userId, _gameId);
    }

    private Task<Guid> SeedCatalogPdfAsync(
        Guid uploader,
        bool isPublic,
        string state = "Ready",
        string? indexStatus = KbIndex.CompletedStatus,
        int chunks = 3,
        bool isActiveForRag = true) =>
        SeedPdfAsync(uploader, _gameId, privateGameId: null, isPublic, state, indexStatus, chunks, isActiveForRag);

    /// <summary>
    /// Un PDF e, se <paramref name="indexStatus"/> c'è, il suo vector_document, come li scrive
    /// <c>IndexPdfCommandHandler</c>: il gioco del catalogo in <c>GameId</c> e <c>SharedGameId</c>, il gioco privato in
    /// <c>PrivateGameId</c>.
    /// </summary>
    private async Task<Guid> SeedPdfAsync(
        Guid uploader,
        Guid? sharedGameId,
        Guid? privateGameId,
        bool isPublic,
        string state = "Ready",
        string? indexStatus = KbIndex.CompletedStatus,
        int chunks = 3,
        bool isActiveForRag = true)
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var pdfId = Guid.NewGuid();
        db.PdfDocuments.Add(new PdfDocumentEntity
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
            PageCount = 12,
        });

        if (indexStatus is not null)
        {
            db.VectorDocuments.Add(new VectorDocumentEntity
            {
                Id = Guid.NewGuid(),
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

        await db.SaveChangesAsync(Ct);
        return pdfId;
    }
}
