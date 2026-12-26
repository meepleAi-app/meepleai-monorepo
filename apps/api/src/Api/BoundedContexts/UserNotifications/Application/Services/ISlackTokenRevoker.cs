namespace Api.BoundedContexts.UserNotifications.Application.Services;

/// <summary>
/// Revoca un token bot di Slack (<c>auth.revoke</c>). La usano la disconnessione di un workspace
/// (<c>DisconnectSlackCommandHandler</c>) e, dopo il commit, la cancellazione di un account (#5515,
/// <c>RevokeDepartingUserSlackTokensCommandHandler</c>).
/// </summary>
/// <remarks>
/// Best-effort: un errore di Slack o della rete si scrive nel log e non si rilancia. Chi chiama ha già deciso di
/// smettere di usare il token, e un token che Slack non ha revocato resta un difetto da vedere nei log, non un motivo per
/// annullare la disconnessione o la cancellazione.
/// </remarks>
internal interface ISlackTokenRevoker
{
    Task RevokeAsync(string botAccessToken, CancellationToken cancellationToken);
}
