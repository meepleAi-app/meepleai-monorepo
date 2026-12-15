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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Endpoints;

/// <summary>
/// La fixture di <see cref="GamePdfsViewerAnswersEndpointTests"/>: host per classe, database per test (#4050).
/// </summary>
public sealed class GamePdfsViewerAnswersHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "pdfs_viewer_answers");

/// <summary>
/// #5315, decisioni dell'utente del 2026-12-13: <c>GET /api/v1/games/{id}/pdfs</c> dice per ogni PDF se le risposte di chi
/// chiede lo leggono (<c>viewerAnswers</c>). #5363 (decisione del 2026-12-14) aggiunge il quarto valore, <c>NoText</c>.
/// <list type="bullet">
/// <item><c>Read</c>: lo leggono adesso. Chi chiede può fare domande sul gioco (<c>RagAccessService</c>), il PDF è suo o
/// pubblico (nessuna eccezione per l'admin, ADR-101), attivo per le risposte, e ha un indice cercabile (<c>KbIndex</c>:
/// completato, almeno un chunk), qualunque sia lo stato di elaborazione.</item>
/// <item><c>NotYet</c>: lo leggeranno quando avrà un indice cercabile. Tutto il resto c'è, manca l'indice: in lavorazione,
/// fallito, <c>Ready</c> con l'indice in scrittura. In lavorazione e con l'indice in scrittura ci arriva da solo; un PDF
/// fallito aspetta un nuovo tentativo.</item>
/// <item><c>NoText</c>: il PDF è <c>Ready</c>, senza indice cercabile, e il suo indice non è in scrittura: mai costruito,
/// vuoto, <c>pending</c> orfano (#4725) o <c>failed</c>. Nessun lavoro lo rielabora da solo: serve una reindicizzazione o
/// un nuovo caricamento.</item>
/// <item><c>Never</c>: nessuna elaborazione lo farà leggere, così come stanno le cose: il PDF privato di un altro, uno
/// tolto dalle risposte, un gioco su cui chi chiede non può fare domande senza dichiarare il possesso. In ogni stato di
/// elaborazione.</item>
/// </list>
/// </summary>
/// <remarks>
/// <para>
/// Prima il dato era un booleano, <c>readByViewerAnswers</c>, e il falso non distingueva «non ancora» da «mai»: il PDF
/// privato di un altro, che chi ha dichiarato il possesso vede perché lo può scaricare (#5281), diceva «in lavorazione»
/// mentre si elaborava, come uno che le sue risposte avrebbero letto.
/// </para>
/// <para>
/// La fascia della stessa pagina (<c>indexedDocumentCount</c> di <c>knowledge-base/{id}/status</c>) conta i PDF
/// <c>Read</c>, e i test lo verificano accanto al dato, così l'elenco e la fascia non si separano in silenzio. Con
/// un'eccezione, che un test fissa: un PDF legacy che nomina sia il gioco del catalogo sia un gioco privato lo leggono le
/// risposte, quindi è <c>Read</c>, e la fascia del gioco del catalogo non lo conta (#5280).
/// </para>
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "5315")]
public sealed class GamePdfsViewerAnswersEndpointTests
    : IClassFixture<GamePdfsViewerAnswersHostFixture>, IAsyncLifetime
{
    private const string Field = "viewerAnswers";
    private const string Read = "Read";
    private const string NotYet = "NotYet";
    private const string NoText = "NoText";
    private const string Never = "Never";

    /// <summary>Chi ha caricato un PDF, per le righe della teoria.</summary>
    public enum Uploader
    {
        Me,
        Other,
    }

    private readonly GamePdfsViewerAnswersHostFixture _hostFixture;
    private HttpClient _client = null!;

    private Guid _me;
    private string _myToken = null!;
    private Guid _other;
    private string _adminToken = null!;
    private Guid _gameId;

    public GamePdfsViewerAnswersEndpointTests(GamePdfsViewerAnswersHostFixture hostFixture)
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
    /// PDF privati degli altri, perché li può scaricare (#5281), ma le sue risposte non li leggeranno mai, in nessuno stato
    /// di elaborazione. Un PDF <c>Ready</c> senza indice cercabile è <c>NoText</c>, salvo che il suo indice sia in scrittura
    /// (<c>NotYet</c>) o che le risposte non lo leggano comunque (<c>Never</c>, che viene prima). La fascia conta i PDF che
    /// l'elenco dice letti.
    /// </summary>
    [Theory]
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 3, true, Read)]        // pubblico, indicizzato
    [InlineData(Uploader.Me, false, "Ready", KbIndex.CompletedStatus, 3, true, Read)]          // mio, indicizzato
    [InlineData(Uploader.Other, true, "Pending", KbIndex.CompletedStatus, 3, true, Read)]      // rimesso in coda, indice vecchio
    [InlineData(Uploader.Other, true, "Failed", KbIndex.CompletedStatus, 3, true, Read)]       // rielaborazione fallita, indice vecchio
    [InlineData(Uploader.Other, true, "Extracting", null, 0, true, NotYet)]                    // in lavorazione
    [InlineData(Uploader.Me, false, "Embedding", null, 0, true, NotYet)]                       // mio, in lavorazione
    [InlineData(Uploader.Other, true, "Failed", null, 0, true, NotYet)]                        // fallito
    [InlineData(Uploader.Other, true, "Ready", "processing", 3, true, NotYet)]                 // indice in scrittura
    [InlineData(Uploader.Other, true, "Ready", null, 0, true, NoText)]                         // Ready, nessun indice (era NotYet)
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 0, true, NoText)]      // indice vuoto (era NotYet)
    [InlineData(Uploader.Other, true, "Ready", "pending", 0, true, NoText)]                    // pending orfano (#4725) — «Da verificare» 4
    [InlineData(Uploader.Other, true, "Ready", "failed", 3, true, NoText)]                     // rielaborazione fallita — «Da verificare» 4
    [InlineData(Uploader.Me, false, "Ready", null, 0, true, NoText)]                           // mio, nessun indice
    [InlineData(Uploader.Other, false, "Ready", null, 0, true, Never)]                         // privato di un altro
    [InlineData(Uploader.Other, true, "Ready", null, 0, false, Never)]                         // tolto dalle risposte
    [InlineData(Uploader.Other, false, "Ready", KbIndex.CompletedStatus, 3, true, Never)]      // privato di un altro, pronto
    [InlineData(Uploader.Other, false, "Extracting", null, 0, true, Never)]                    // privato di un altro, in lavorazione
    [InlineData(Uploader.Other, false, "Failed", null, 0, true, Never)]                        // privato di un altro, fallito
    [InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 3, false, Never)]      // tolto dalle risposte
    [InlineData(Uploader.Other, true, "Extracting", null, 0, false, Never)]                    // tolto, in lavorazione
    [InlineData(Uploader.Me, false, "Failed", null, 0, false, Never)]                          // mio, tolto, fallito
    public async Task ForADeclaredOwner_EachPdfSaysWhetherTheirAnswersReadIt_WillReadIt_OrNever(
        Uploader uploader,
        bool isPublic,
        string state,
        string? indexStatus,
        int chunks,
        bool isActiveForRag,
        string expected)
    {
        await DeclareOwnershipAsync(_me);
        var pdfId = await SeedCatalogPdfAsync(
            uploader == Uploader.Me ? _me : _other, isPublic, state, indexStatus, chunks, isActiveForRag);

        var pdfs = await ListAsync($"/api/v1/games/{_gameId}/pdfs", _myToken);

        AnswersOf(pdfs, pdfId).Should().Be(expected);
        (await BandIndexedCountAsync(_gameId, _myToken)).Should().Be(ReadCount(pdfs));
    }

    /// <summary>
    /// Il caso che il piano dice (decisione 12): un PDF legacy che nomina sia il gioco del catalogo sia un gioco privato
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

        AnswersOf(pdfs, legacy).Should().Be(Read);
        (await BandIndexedCountAsync(_gameId, _myToken)).Should().Be(0);
    }

    /// <summary>
    /// Un gioco del catalogo le cui regole si leggono solo dopo aver dichiarato il possesso (<c>IsRagPublic</c> falso,
    /// regola 3 di <c>RagAccessService</c>): senza la dichiarazione le risposte non leggono nessun PDF, e nessuna
    /// elaborazione lo cambia. La fascia va nello stato <c>locked</c> (il 404 dello stato), l'elenco dice <c>Never</c>.
    /// </summary>
    [Fact]
    public async Task WithoutADeclarationTheGameRequires_NoPdfIsRead_InAnyProcessingState()
    {
        var indexed = await SeedCatalogPdfAsync(_other, isPublic: true);
        var inProgress = await SeedCatalogPdfAsync(_other, isPublic: true, state: "Extracting", indexStatus: null, chunks: 0);
        var mine = await SeedCatalogPdfAsync(_me, isPublic: false);

        var pdfs = await ListAsync($"/api/v1/games/{_gameId}/pdfs", _myToken);

        AnswersOf(pdfs, indexed).Should().Be(Never);
        AnswersOf(pdfs, inProgress).Should().Be(Never);
        AnswersOf(pdfs, mine).Should().Be(Never);
        (await BandStatusAsync(_gameId, _myToken)).Should().Be(HttpStatusCode.NotFound, "la fascia va nello stato locked: il 404 dello stato");
    }

    /// <summary>
    /// Un gioco del catalogo con le regole aperte a tutti (<c>IsRagPublic</c>, regola 2): la dichiarazione non serve, e il
    /// dato è quello del PDF.
    /// </summary>
    [Fact]
    public async Task OnAGameWhoseRulesAreOpenToEveryone_NoDeclarationIsNeeded()
    {
        await OpenTheRulesToEveryoneAsync();
        var indexed = await SeedCatalogPdfAsync(_other, isPublic: true);
        var inProgress = await SeedCatalogPdfAsync(_other, isPublic: true, state: "Extracting", indexStatus: null, chunks: 0);

        var pdfs = await ListAsync($"/api/v1/games/{_gameId}/pdfs", _myToken);

        AnswersOf(pdfs, indexed).Should().Be(Read);
        AnswersOf(pdfs, inProgress).Should().Be(NotYet);
        (await BandIndexedCountAsync(_gameId, _myToken)).Should().Be(ReadCount(pdfs));
    }

    /// <summary>
    /// L'admin vede nell'elenco tutti i PDF del gioco, e può fare domande senza dichiarare il possesso, ma le sue risposte
    /// leggono solo i pubblici e i suoi (ADR-101): il dato è quello delle sue risposte, non dell'elenco.
    /// </summary>
    [Fact]
    public async Task ForAnAdmin_TheListHasEveryPdf_AndTheFieldIsWhatTheirOwnAnswersRead()
    {
        var publicPdf = await SeedCatalogPdfAsync(_other, isPublic: true);
        var publicInProgress = await SeedCatalogPdfAsync(_other, isPublic: true, state: "Chunking", indexStatus: null, chunks: 0);
        var othersPrivate = await SeedCatalogPdfAsync(_other, isPublic: false);

        var pdfs = await ListAsync($"/api/v1/games/{_gameId}/pdfs", _adminToken);

        pdfs.Select(IdOf).Should().BeEquivalentTo([publicPdf, publicInProgress, othersPrivate]);
        AnswersOf(pdfs, publicPdf).Should().Be(Read);
        AnswersOf(pdfs, publicInProgress).Should().Be(NotYet);
        AnswersOf(pdfs, othersPrivate).Should().Be(Never);
        (await BandIndexedCountAsync(_gameId, _adminToken)).Should().Be(ReadCount(pdfs));
    }

    /// <summary>
    /// Il gioco privato del proprietario: il PDF indicizzato lo leggono le sue risposte, quelli in lavorazione o falliti
    /// li leggeranno quando avranno un indice cercabile (quello fallito dopo un nuovo tentativo), quello pronto da cui non
    /// si è ricavato un indice è <c>NoText</c>, quello tolto dalle risposte mai.
    /// </summary>
    [Fact]
    public async Task ForTheOwnerOfAPrivateGame_EachPdfSaysWhetherTheirAnswersReadIt()
    {
        var privateGameId = await SeedPrivateGameAsync(_me);

        var indexed = await SeedPdfAsync(_me, sharedGameId: null, privateGameId, isPublic: false);
        var inProgress = await SeedPdfAsync(
            _me, sharedGameId: null, privateGameId, isPublic: false, state: "Embedding", indexStatus: null, chunks: 0);
        var failed = await SeedPdfAsync(
            _me, sharedGameId: null, privateGameId, isPublic: false, state: "Failed", indexStatus: null, chunks: 0);
        var readyWithoutIndex = await SeedPdfAsync(
            _me, sharedGameId: null, privateGameId, isPublic: false, state: "Ready", indexStatus: null, chunks: 0);
        var takenOut = await SeedPdfAsync(
            _me, sharedGameId: null, privateGameId, isPublic: false, isActiveForRag: false);

        var pdfs = await ListAsync($"/api/v1/games/{privateGameId}/pdfs", _myToken);

        AnswersOf(pdfs, indexed).Should().Be(Read);
        AnswersOf(pdfs, inProgress).Should().Be(NotYet);
        AnswersOf(pdfs, failed).Should().Be(NotYet);
        AnswersOf(pdfs, readyWithoutIndex).Should().Be(NoText);
        AnswersOf(pdfs, takenOut).Should().Be(Never);
        (await BandIndexedCountAsync(privateGameId, _myToken)).Should().Be(ReadCount(pdfs));
    }

    /// <summary>
    /// La sandbox dell'admin legge la stessa query senza chi chiede: nessuna risposta di qualcuno da descrivere, e il
    /// campo resta assente, come negli altri endpoint che restituiscono un PDF.
    /// </summary>
    [Fact]
    public async Task TheAdminSandbox_ListsThePdfsWithoutTheField()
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
        pdf.TryGetProperty(Field, out _).Should().BeFalse();
        pdf.TryGetProperty("readByViewerAnswers", out _).Should().BeFalse("il campo a due valori non c'è più");
    }

    // ─── Supporto ───────────────────────────────────────────────────────────────

    private async Task<JsonElement[]> ListAsync(string path, string token)
    {
        using var request = TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, path, token);
        using var response = await _client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        using var json = JsonDocument.Parse(body);
        var pdfs = json.RootElement.GetProperty("pdfs").EnumerateArray().Select(p => p.Clone()).ToArray();
        pdfs.Should().AllSatisfy(
            p => p.TryGetProperty("readByViewerAnswers", out _).Should().BeFalse("il campo a due valori non c'è più"));
        return pdfs;
    }

    private static Guid IdOf(JsonElement pdf) => pdf.GetProperty("id").GetGuid();

    /// <summary>Il dato del PDF <paramref name="pdfId"/>, che deve essere nell'elenco e portare il campo.</summary>
    private static string? AnswersOf(IEnumerable<JsonElement> pdfs, Guid pdfId)
    {
        var pdf = pdfs.Should().ContainSingle(p => IdOf(p) == pdfId, "il PDF {0} è nell'elenco", pdfId).Subject;
        pdf.TryGetProperty(Field, out var answers).Should().BeTrue("l'elenco dice per ogni PDF se le risposte di chi chiede lo leggono");
        return answers.GetString();
    }

    /// <summary>I PDF che l'elenco dice letti dalle risposte di chi chiede.</summary>
    private static int ReadCount(IEnumerable<JsonElement> pdfs) =>
        pdfs.Count(p => p.TryGetProperty(Field, out var answers) && answers.GetString() == Read);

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

    private async Task<HttpStatusCode> BandStatusAsync(Guid gameId, string token)
    {
        using var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get, $"/api/v1/knowledge-base/{gameId}/status", token);
        using var response = await _client.SendAsync(request, Ct);
        return response.StatusCode;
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

    private async Task OpenTheRulesToEveryoneAsync()
    {
        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var updated = await db.SharedGames
            .Where(g => g.Id == _gameId)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.IsRagPublic, true), Ct);
        updated.Should().Be(1);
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
