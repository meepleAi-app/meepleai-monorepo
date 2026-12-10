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
/// <i>firma</i>: le chiavi candidate di <see cref="CoverUrlResolver.CardCoverCandidateKeys"/>, in ordine.
/// Un gioco è da calcolare quando la firma non coincide con <c>tint_source_key</c>: mai calcolato
/// (<c>NULL</c>), oppure con copertine cambiate da qualunque strada (comandi, seed, SQL, procedura di
/// uscita di ADR-059 §7.4). Un solo meccanismo copre anche i giochi già presenti.
/// </para>
/// <para>
/// Per ogni gioco legge dal nostro storage la prima candidata che esiste, ne prende il colore dominante e
/// sceglie la tinta. Nessuna copertina leggibile, o un'immagine che non è un'immagine, dà Terracotta, e la
/// firma si registra lo stesso: non si ritenta a ogni giro. Un errore dello storage invece non scrive
/// niente, e il gioco si ritenta al giro dopo.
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
                return (r.Id, Candidates: candidates, Signature: SignatureOf(candidates), r.TintSourceKey);
            })
            .Where(x => !string.Equals(x.Signature, x.TintSourceKey, StringComparison.Ordinal))
            .Take(batchSize)
            .ToList();

        var updated = new List<Guid>(due.Count);
        foreach (var (gameId, candidates, signature, _) in due)
        {
            ct.ThrowIfCancellationRequested();

            GameTint tint;
            try
            {
                tint = await TintFromFirstReadableCoverAsync(candidates, ct).ConfigureAwait(false);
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
            var stream = await _blobs.RetrieveRawKeyAsync(key, ct).ConfigureAwait(false);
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
    /// La firma delle copertine di un gioco: le chiavi candidate in ordine. Vuota se non ce n'è nessuna
    /// (calcolata, senza copertine: diversa da <c>NULL</c>, mai calcolata). Oltre la lunghezza della
    /// colonna diventa un hash.
    /// </summary>
    internal static string SignatureOf(IReadOnlyList<string> candidates)
    {
        var joined = string.Join('\n', candidates);
        if (joined.Length <= MaxSignatureLength)
        {
            return joined;
        }

        return "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(joined)));
    }
}
