using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Middleware.Exceptions;

namespace Api.BoundedContexts.GameManagement.Application.Services;

/// <summary>
/// Issue #5236 — chi può leggere e modificare lo stato di gioco di una <c>GameSession</c>
/// (<c>GameSessionState</c>, i suoi snapshot, il ledger). È la regola di #5230 e #2655: il creatore
/// della sessione, <c>GameSession.CreatedByUserId</c>, l'unico legame che questo aggregato ha con un
/// utente. Una sessione con <c>CreatedByUserId</c> NULL non è di nessuno, quindi nessuno passa.
///
/// <para>🔴 <b>Letture e scritture rispondono in modo diverso, di proposito.</b> Una lettura di una
/// sessione altrui risponde come una sessione inesistente (<see cref="IsCreatorAsync"/> dà
/// <c>false</c> in entrambi i casi): la risposta non conferma che l'id esiste. Una scrittura risponde
/// 403 (<see cref="EnsureCreatorAsync"/>), come <c>pause</c>, <c>resume</c>, <c>end</c> e
/// <c>players</c>.</para>
///
/// <para>L'id del chiamante viene dalla sessione autenticata dell'endpoint, mai dalla richiesta.
/// <see cref="Guid.Empty"/> non è «chiunque»: si rifiuta prima di leggere la sessione.</para>
/// </summary>
internal static class GameSessionOwnership
{
    internal const string ForbiddenMessage = "Only the session creator can change its game state.";

    /// <summary>
    /// Per le letture: <c>true</c> solo se la sessione esiste ed è del chiamante. Una sessione altrui,
    /// una senza proprietario e una inesistente danno lo stesso <c>false</c>.
    /// </summary>
    public static async Task<bool> IsCreatorAsync(
        this IGameSessionRepository sessions,
        Guid gameSessionId,
        Guid requesterId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        RequireRequester(requesterId);

        var session = await sessions.GetByIdAsync(gameSessionId, cancellationToken).ConfigureAwait(false);
        return session is not null && session.CreatedByUserId == requesterId;
    }

    /// <summary>
    /// Per le scritture: <see cref="NotFoundException"/> se la sessione non esiste,
    /// <see cref="ForbiddenException"/> se non è del chiamante (NULL compreso).
    /// </summary>
    public static async Task EnsureCreatorAsync(
        this IGameSessionRepository sessions,
        Guid gameSessionId,
        Guid requesterId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        RequireRequester(requesterId);

        var session = await sessions.GetByIdAsync(gameSessionId, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException("GameSession", gameSessionId.ToString());

        if (session.CreatedByUserId != requesterId)
        {
            throw new ForbiddenException(ForbiddenMessage);
        }
    }

    private static void RequireRequester(Guid requesterId)
    {
        if (requesterId == Guid.Empty)
        {
            throw new ArgumentException("RequesterId is required", nameof(requesterId));
        }
    }
}
