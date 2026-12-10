using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Api.BoundedContexts.SharedGameCatalog.Domain.Services;
using Api.BoundedContexts.SharedGameCatalog.Infrastructure.Services;
using Api.Infrastructure;
using Api.Services.Pdf;
using Api.SharedKernel.Domain.Covers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Services;

/// <summary>#5305: un giro del calcolo delle tinte. Restituisce quanti giochi ha aggiornato.</summary>
internal interface IGameTintSweep
{
    Task<int> RunBatchAsync(int batchSize, CancellationToken ct);
}

/// <summary>
/// #5305 (tappa 1 di #5297): calcola la tinta dei giochi del catalogo dalla copertina della card.
/// </summary>
/// <remarks>
/// <para>
/// A ogni giro legge le chiavi delle copertine di tutti i giochi (una proiezione leggera) e ne ricava la
/// <i>firma</i>: le chiavi candidate di <see cref="CoverUrlResolver.CardCoverCandidateKeys"/>, in ordine,
/// più la versione delle sorgenti candidate che si riscrivono sotto la stessa chiave (la data
/// dell'attestazione della copertina manuale, l'URL d'origine di quella di Wikidata). Un gioco è da
/// calcolare quando la firma non coincide con <c>tint_source_key</c>: mai calcolato (<c>NULL</c>), oppure con
/// copertine cambiate da qualunque strada (comandi, seed, SQL, procedura di uscita di ADR-059 §7.4).
/// Limite noto: la ri-ospitatura di una copertina BGG riscrive la stessa chiave senza nessuna colonna che
/// lo registri, e non si vede; l'immagine di BGG di un gioco cambia di rado.
/// </para>
/// <para>
/// Per ogni gioco legge dal nostro storage la prima candidata che esiste, ne prende il colore dominante e
/// sceglie la tinta. Nessuna candidata esistente, o un'immagine che non è un'immagine, dà Terracotta, e la
/// firma si registra lo stesso: non si ritenta a ogni giro. Un errore dello storage invece non scrive
/// niente, e il gioco si ritenta al giro dopo: per questo la lettura è quella stretta
/// (<see cref="IBlobStorageService.RetrieveRawKeyStrictAsync"/>), che non scambia un errore per un oggetto
/// assente. Chi fallisce non blocca gli altri: un giro prova fino al doppio del lotto. Uno storage che non
/// legge per chiave (quello locale) non scrive nessuna copertina.
/// </para>
/// <para>
/// Scrive con <c>ExecuteUpdate</c> solo <c>tint_auto</c> e <c>tint_source_key</c>, che non sono
/// dell'aggregato (<c>SharedGameRepository.ColumnsNotOwnedByTheAggregate</c>): la tinta scelta da un admin
/// (<c>tint_override</c>) non si tocca. Poi svuota la cache dei giochi aggiornati.
/// </para>
/// </remarks>
internal sealed class GameTintSweep : IGameTintSweep
{
    /// <summary>Lunghezza massima di <c>tint_source_key</c>; una firma più lunga si salva come hash.</summary>
    internal const int MaxSignatureLength = 1024;

    /// <summary>Una copertina più grande di così non si legge: niente colore, Terracotta.</summary>
    internal const int MaxCoverBytes = 32 * 1024 * 1024;

    private readonly MeepleAiDbContext _db;
    private readonly IBlobStorageService _blobs;
    private readonly ICoverDominantColorExtractor _extractor;
    private readonly ISharedGameCacheInvalidator _caches;
    private readonly ILogger<GameTintSweep> _logger;

    public GameTintSweep(
        MeepleAiDbContext db,
        IBlobStorageService blobs,
        ICoverDominantColorExtractor extractor,
        ISharedGameCacheInvalidator caches,
        ILogger<GameTintSweep> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _blobs = blobs ?? throw new ArgumentNullException(nameof(blobs));
        _extractor = extractor ?? throw new ArgumentNullException(nameof(extractor));
        _caches = caches ?? throw new ArgumentNullException(nameof(caches));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<int> RunBatchAsync(int batchSize, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        var rows = await _db.SharedGames
            .AsNoTracking()
            .OrderBy(g => g.Id)
            .Select(g => new
            {
                g.Id,
                g.TintSourceKey,
                g.PdfCoverR2Key,
                g.BggCoverR2Key,
                g.WikidataCoverR2Key,
                g.ManualCoverR2Key,
                g.ManualCoverAttestedAt,
                g.WikidataCoverSourceUrl,
                Card = g.CoverAssignments
                    .Where(a => a.Context == CoverContext.Card)
                    .Select(a => new { a.Source, a.GeneratedR2Key })
                    .FirstOrDefault(),
            })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var due = rows
            .Select(r =>
            {
                var candidates = CoverUrlResolver.CardCoverCandidateKeys(new CardCoverKeys(
                    r.PdfCoverR2Key,
                    r.BggCoverR2Key,
                    r.WikidataCoverR2Key,
                    r.ManualCoverR2Key,
                    r.Card?.Source,
                    r.Card?.GeneratedR2Key));
                var versions = VersionsOf(
                    candidates,
                    manual: (r.ManualCoverR2Key, r.ManualCoverAttestedAt),
                    wikidata: (r.WikidataCoverR2Key, r.WikidataCoverSourceUrl));
                return (r.Id, Candidates: candidates, Signature: SignatureOf(candidates, versions), r.TintSourceKey);
            })
            .Where(x => !string.Equals(x.Signature, x.TintSourceKey, StringComparison.Ordinal));

        var maxReads = batchSize * 2;
        var reads = 0;
        var rawKeysUnsupported = false;
        var updated = new List<Guid>(batchSize);
        foreach (var (gameId, candidates, signature, _) in due)
        {
            if (updated.Count >= batchSize)
            {
                break;
            }

            ct.ThrowIfCancellationRequested();

            if (candidates.Count > 0)
            {
                // Chi legge dallo storage conta: un giro con lo storage giù non lo martella oltre il
                // doppio del lotto, e chi fallisce non blocca chi viene dopo.
                if (rawKeysUnsupported || reads >= maxReads)
                {
                    continue;
                }

                reads++;
            }

            GameTint tint;
            try
            {
                tint = await TintFromFirstReadableCoverAsync(candidates, ct).ConfigureAwait(false);
            }
            catch (NotSupportedException ex)
            {
                // Lo storage locale non legge per chiave: nessuna copertina si può leggere, e nessuna si
                // registra come assente. I giochi senza copertine si scrivono lo stesso.
                rawKeysUnsupported = true;
                _logger.LogDebug(ex, "Game tint: the storage provider does not read covers by key; covers skipped.");
                continue;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Lo storage non risponde: niente da scrivere, il gioco si ritenta al giro dopo.
                _logger.LogWarning(ex, "Game tint: storage read failed for game {GameId}; retrying next run.", gameId);
                continue;
            }

            await _db.SharedGames
                .Where(g => g.Id == gameId)
                .ExecuteUpdateAsync(
                    s => s
                        .SetProperty(g => g.TintAuto, tint)
                        .SetProperty(g => g.TintSourceKey, signature),
                    ct)
                .ConfigureAwait(false);

            updated.Add(gameId);
        }

        if (updated.Count > 0)
        {
            await _caches.EvictDetailsAndListAsync(updated, ct).ConfigureAwait(false);
            _logger.LogInformation("Game tint: {Count} game(s) updated.", updated.Count);
        }

        return updated.Count;
    }

    private async Task<GameTint> TintFromFirstReadableCoverAsync(IReadOnlyList<string> candidates, CancellationToken ct)
    {
        foreach (var key in candidates)
        {
            var stream = await _blobs.RetrieveRawKeyStrictAsync(key, ct).ConfigureAwait(false);
            if (stream is null)
            {
                continue;
            }

            await using (stream.ConfigureAwait(false))
            {
                var bytes = await ReadAtMostAsync(stream, MaxCoverBytes, ct).ConfigureAwait(false);
                var rgb = bytes is null ? null : await _extractor.ExtractAsync(bytes, ct).ConfigureAwait(false);
                return GameTintPicker.Pick(rgb);
            }
        }

        return GameTintPicker.Pick(null);
    }

    /// <summary>I byte dello stream, o <c>null</c> se superano <paramref name="limit"/>.</summary>
    private static async Task<byte[]?> ReadAtMostAsync(Stream stream, int limit, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return null;
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        return buffer.ToArray();
    }

    /// <summary>
    /// Le versioni delle sorgenti candidate che si riscrivono sotto la stessa chiave: la copertina manuale
    /// (chiave fissa per gioco, nuova data di attestazione a ogni immagine) e quella di Wikidata (chiave fissa
    /// per gioco, URL d'origine dell'immagine). Una sorgente che non è fra le candidate non conta.
    /// </summary>
    internal static IReadOnlyList<string> VersionsOf(
        IReadOnlyList<string> candidates,
        (string? Key, DateTime? AttestedAt) manual,
        (string? Key, string? SourceUrl) wikidata)
    {
        var versions = new List<string>(2);
        if (IsCandidate(CoverKind.Manual, manual.Key))
        {
            versions.Add("#manual=" + manual.AttestedAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        }

        if (IsCandidate(CoverKind.Wikidata, wikidata.Key))
        {
            versions.Add("#wikidata=" + wikidata.SourceUrl);
        }

        return versions;

        bool IsCandidate(CoverKind kind, string? dbKey) =>
            !string.IsNullOrWhiteSpace(dbKey)
            && candidates.Contains(CoverKeyBuilder.PhysicalKeyFor(kind, dbKey), StringComparer.Ordinal);
    }

    /// <summary>
    /// La firma delle copertine di un gioco: le chiavi candidate in ordine, poi le versioni. Vuota se non ci
    /// sono candidate (calcolata, senza copertine: diversa da <c>NULL</c>, mai calcolata). Oltre la lunghezza
    /// della colonna diventa un hash.
    /// </summary>
    internal static string SignatureOf(IReadOnlyList<string> candidates, IReadOnlyList<string> versions)
    {
        var joined = string.Join('\n', candidates.Concat(versions));
        if (joined.Length <= MaxSignatureLength)
        {
            return joined;
        }

        return "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(joined)));
    }
}
