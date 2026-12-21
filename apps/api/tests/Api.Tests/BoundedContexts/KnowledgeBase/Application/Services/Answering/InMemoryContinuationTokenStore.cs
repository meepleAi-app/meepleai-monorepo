using System.Collections.Concurrent;
using System.Security.Cryptography;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #4389: il gettone di «Continua» in memoria, per i test della pipeline. Stesse regole dello store
/// su Redis — monouso, legato a utente e gioco — e in più registra ciò che è stato emesso, e può
/// fingere che Redis non risponda.
/// </summary>
internal sealed class InMemoryContinuationTokenStore : IContinuationTokenStore
{
    private readonly ConcurrentDictionary<string, RedeemedContinuation> _live = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<(string Token, ContinuationGrant Grant)> _issued = new();

    /// <summary>Se vero, l'emissione fallisce come con Redis giù: nessun gettone.</summary>
    public bool Unavailable { get; set; }

    /// <summary>Le continuazioni emesse, con il loro gettone, nell'ordine.</summary>
    public IReadOnlyList<(string Token, ContinuationGrant Grant)> Issued => _issued.ToList();

    public Task<string?> IssueAsync(ContinuationGrant grant, CancellationToken cancellationToken)
    {
        if (Unavailable)
        {
            return Task.FromResult<string?>(null);
        }

        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        _live[token] = new RedeemedContinuation(token, grant, DateTimeOffset.UtcNow.AddDays(1));
        _issued.Enqueue((token, grant));
        return Task.FromResult<string?>(token);
    }

    public Task<RedeemedContinuation?> RedeemAsync(string token, Guid userId, Guid gameId, CancellationToken cancellationToken)
    {
        if (!_live.TryRemove(token, out var redeemed)
            || redeemed.Grant.UserId != userId
            || redeemed.Grant.GameId != gameId)
        {
            return Task.FromResult<RedeemedContinuation?>(null);
        }

        return Task.FromResult<RedeemedContinuation?>(redeemed);
    }

    public Task ReturnAsync(RedeemedContinuation continuation, CancellationToken cancellationToken)
    {
        _live.TryAdd(continuation.Token, continuation);
        return Task.CompletedTask;
    }
}
