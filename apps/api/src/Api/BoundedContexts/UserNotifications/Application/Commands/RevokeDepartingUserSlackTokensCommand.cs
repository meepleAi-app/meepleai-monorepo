using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.UserNotifications.Application.Commands;

/// <summary>
/// #5515: i token bot di Slack di un utente il cui account sta per essere cancellato. Lo inviano
/// <c>DeleteOwnAccountCommandHandler</c> e <c>DeleteUserCommandHandler</c>, dentro la transazione che cancella la riga
/// dell'utente.
/// </summary>
/// <remarks>
/// <para>
/// <c>slack_connections.user_id</c> è <c>CASCADE</c>: la riga dell'utente porta via i suoi collegamenti, ma i token
/// restano validi presso Slack. Il comando li legge prima della cancellazione e chiede la revoca (<c>auth.revoke</c>, come
/// <see cref="DisconnectSlackCommand"/>) per dopo il commit: se la cancellazione non va a buon fine, i collegamenti
/// restano e i token anche.
/// </para>
/// <para>
/// Va inviato dentro una transazione aperta: senza, <c>IAfterCommitWork</c> esegue la revoca subito, prima della
/// cancellazione. Senza attributi di audit, come <c>DeleteDepartingUserPhotoBatchesCommand</c>: la traccia è quella del
/// comando che lo invia.
/// </para>
/// </remarks>
/// <param name="UserId">L'utente che se ne va.</param>
/// <returns>Quanti token aspettano la revoca.</returns>
internal sealed record RevokeDepartingUserSlackTokensCommand(Guid UserId) : ICommand<int>;
