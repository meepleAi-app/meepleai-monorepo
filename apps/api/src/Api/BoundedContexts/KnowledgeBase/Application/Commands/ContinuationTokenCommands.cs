using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.SharedKernel.Application.Interfaces;

#pragma warning disable MA0048 // File name must match type name - the two commands of the continuation token
namespace Api.BoundedContexts.KnowledgeBase.Application.Commands;

/// <summary>
/// #4389: consuma il gettone di «Continua» presentato da <paramref name="UserId"/> per il gioco
/// <paramref name="GameId"/>. Restituisce la continuazione, o <c>null</c> se il gettone non vale:
/// falso, scaduto, già usato, di un altro utente o di un altro gioco, o non verificabile perché
/// Redis non risponde. La rotta lo manda prima della domanda: un gettone che non vale non arriva né
/// alla pipeline né al modello.
/// </summary>
/// <param name="Token">Il gettone come lo rimanda il client.</param>
/// <param name="UserId">Chi lo presenta: l'utente autenticato.</param>
/// <param name="GameId">Il gioco della richiesta, come arriva dal client.</param>
internal sealed record RedeemContinuationTokenCommand(string Token, Guid UserId, string GameId)
    : ICommand<RedeemedContinuation?>
{
    /// <summary>Il codice dell'evento <c>Error</c> per un gettone che non vale. Maiuscolo come gli altri codici dello stream.</summary>
    public const string InvalidErrorCode = "CONTINUATION_INVALID";

    /// <summary>Il messaggio dello stesso evento: il client lo mostra per i codici che non conosce.</summary>
    public const string InvalidErrorMessage = "This answer can no longer be continued. Please ask the question again.";
}

/// <summary>
/// #4389: rimette al suo posto un gettone riscattato. Solo quando il gateway rifiuta la continuazione
/// prima del primo token: un guasto nostro non costa la continuazione all'utente. Mai su un
/// annullamento del client, né su un altro fallimento.
/// </summary>
internal sealed record ReturnContinuationTokenCommand(RedeemedContinuation Continuation) : ICommand;

internal sealed class RedeemContinuationTokenCommandHandler
    : ICommandHandler<RedeemContinuationTokenCommand, RedeemedContinuation?>
{
    private readonly IContinuationTokenStore _store;

    public RedeemContinuationTokenCommandHandler(IContinuationTokenStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public async Task<RedeemedContinuation?> Handle(
        RedeemContinuationTokenCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Un gioco che non è un id non è il gioco di nessun gettone.
        if (!Guid.TryParse(command.GameId, out var gameId))
        {
            return null;
        }

        return await _store.RedeemAsync(command.Token, command.UserId, gameId, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class ReturnContinuationTokenCommandHandler : ICommandHandler<ReturnContinuationTokenCommand>
{
    private readonly IContinuationTokenStore _store;

    public ReturnContinuationTokenCommandHandler(IContinuationTokenStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public Task Handle(ReturnContinuationTokenCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return _store.ReturnAsync(command.Continuation, cancellationToken);
    }
}
