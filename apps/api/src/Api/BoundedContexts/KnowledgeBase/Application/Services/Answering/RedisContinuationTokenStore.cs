using System.Security.Cryptography;
using System.Text.Json;
using Api.Observability;
using StackExchange.Redis;

namespace Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #4389: il gettone di «Continua» su Redis. Il gettone è un id casuale di 32 byte, in esadecimale;
/// la chiave <c>meepleai:continuation:{id}</c> tiene la continuazione in JSON, con la scadenza.
/// </summary>
/// <remarks>
/// <para>
/// <b>Durata: un giorno.</b> Il gettone vive nella pagina che ha ricevuto la risposta, e «Continua»
/// resta visibile finché quella pagina è aperta: una durata più corta di una giornata di lavoro
/// mostrerebbe un errore su un pulsante che sembra valido. Una durata lunga non allarga l'abuso,
/// perché il gettone vale una volta sola, per chi l'ha ricevuto e per quel gioco; costa solo memoria,
/// una voce per risposta tagliata, che ha già consumato una domanda della quota. È anche la durata
/// della cache delle risposte e la finestra della quota giornaliera.
/// </para>
/// <para>
/// Il riscatto usa <c>GETDEL</c>, come il rilascio di <c>PdfUploadQuotaService</c>: lettura e
/// cancellazione sono un comando solo, quindi due richieste con lo stesso gettone non passano
/// entrambe. Utente e gioco si confrontano dopo: un gettone presentato da chi non ne è il titolare è
/// trapelato, e resta consumato.
/// </para>
/// </remarks>
internal sealed class RedisContinuationTokenStore : IContinuationTokenStore
{
    /// <summary>Quanto vive un gettone che nessuno riscatta. Vedi le note della classe.</summary>
    internal static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(24);

    private const string KeyPrefix = "meepleai:continuation:";
    private const int TokenBytes = 32;

    // Scritto e letto con le stesse opzioni: un JSON scritto in un modo e letto in un altro non lega
    // nessun campo, e non dà errore.
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IConnectionMultiplexer _redis;
    private readonly ILogger<RedisContinuationTokenStore> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _lifetime;

    public RedisContinuationTokenStore(
        IConnectionMultiplexer redis,
        ILogger<RedisContinuationTokenStore> logger,
        TimeProvider? timeProvider = null,
        TimeSpan? lifetime = null)
    {
        _redis = redis ?? throw new ArgumentNullException(nameof(redis));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _lifetime = lifetime ?? DefaultLifetime;
    }

    /// <summary>La chiave Redis di un gettone.</summary>
    internal static string KeyOf(string token) => KeyPrefix + token;

    public async Task<string?> IssueAsync(ContinuationGrant grant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grant);
        cancellationToken.ThrowIfCancellationRequested();

        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(TokenBytes));
        var stored = new StoredContinuation(grant, _timeProvider.GetUtcNow() + _lifetime);
        try
        {
            var saved = await _redis.GetDatabase()
                .StringSetAsync(KeyOf(token), JsonSerializer.Serialize(stored, JsonOptions), _lifetime, When.NotExists)
                .ConfigureAwait(false);
            if (saved)
            {
                return token;
            }

            _logger.LogWarning(
                "The continuation of an answer of user {UserId} on game {GameId} was not saved: the answer goes out without «Continue»",
                grant.UserId, grant.GameId);
        }
#pragma warning disable CA1031 // Do not catch general exception types
        // La risposta è già stata consegnata: un guasto di Redis qui toglie solo «Continua», non la
        // risposta. Rilanciarlo farebbe arrivare un errore dopo il completamento (decisione 2 di #4389).
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Redis did not save the continuation of an answer of user {UserId} on game {GameId}: the answer goes out without «Continue»",
                grant.UserId, grant.GameId);
        }
#pragma warning restore CA1031

        MeepleAiMetrics.RecordContinuationNotIssued();
        return null;
    }

    public async Task<RedeemedContinuation?> RedeemAsync(
        string token, Guid userId, Guid gameId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Un id che non abbiamo potuto emettere non arriva a Redis: il gettone base64 di prima,
        // qualunque cosa contenga, si ferma qui.
        if (!IsWellFormed(token))
        {
            _logger.LogInformation("A continuation token that this server never issued was refused");
            return null;
        }

        StoredContinuation? stored;
        try
        {
            var value = await _redis.GetDatabase().StringGetDeleteAsync(KeyOf(token)).ConfigureAwait(false);
            if (value.IsNull)
            {
                _logger.LogInformation(
                    "Continuation token {TokenPrefix}… refused: expired, already used, or never issued", Prefix(token));
                return null;
            }

            stored = JsonSerializer.Deserialize<StoredContinuation>(value.ToString(), JsonOptions);
        }
#pragma warning disable CA1031 // Do not catch general exception types
        // Senza Redis il gettone non è verificabile: la continuazione si rifiuta, non si regala.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex, "Continuation token {TokenPrefix}… could not be checked: the continuation is refused", Prefix(token));
            return null;
        }
#pragma warning restore CA1031

        if (stored?.Grant is not { } grant)
        {
            _logger.LogWarning("Continuation token {TokenPrefix}… pointed at an unreadable record", Prefix(token));
            return null;
        }

        if (grant.UserId != userId)
        {
            _logger.LogWarning(
                "Continuation token {TokenPrefix}… of user {OwnerId} was presented by user {UserId}: refused and spent",
                Prefix(token), grant.UserId, userId);
            return null;
        }

        if (grant.GameId != gameId)
        {
            _logger.LogWarning(
                "Continuation token {TokenPrefix}… of game {TokenGameId} was presented for game {GameId}: refused and spent",
                Prefix(token), grant.GameId, gameId);
            return null;
        }

        return new RedeemedContinuation(token, grant, stored.ExpiresAt);
    }

    public async Task ReturnAsync(RedeemedContinuation continuation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        var remaining = continuation.ExpiresAt - _timeProvider.GetUtcNow();
        if (remaining <= TimeSpan.Zero)
        {
            return;
        }

        try
        {
            var stored = new StoredContinuation(continuation.Grant, continuation.ExpiresAt);
            await _redis.GetDatabase()
                .StringSetAsync(KeyOf(continuation.Token), JsonSerializer.Serialize(stored, JsonOptions), remaining, When.NotExists)
                .ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Do not catch general exception types
        // Restituire è una cortesia: se Redis non risponde il gettone resta consumato, e l'utente
        // rifà la domanda. Non è un motivo per far fallire la risposta che segnala il rifiuto.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex, "Continuation token {TokenPrefix}… could not be handed back: it stays spent", Prefix(continuation.Token));
        }
#pragma warning restore CA1031
    }

    private static bool IsWellFormed(string? token) =>
        token is { Length: TokenBytes * 2 } && token.All(char.IsAsciiHexDigitLower);

    /// <summary>Il gettone è una credenziale monouso: nel log se ne scrive solo l'inizio.</summary>
    private static string Prefix(string token) => token[..Math.Min(8, token.Length)];

    /// <summary>Ciò che sta in Redis: la continuazione e la scadenza, per restituirla con la stessa.</summary>
    private sealed record StoredContinuation(ContinuationGrant Grant, DateTimeOffset ExpiresAt);
}
