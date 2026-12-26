using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.SessionTracking.Application.Commands;

/// <summary>
/// #5515, gruppo I: i file su storage delle foto dei gamebook che se ne vanno con un account cancellato. Lo inviano
/// <c>DeleteOwnAccountCommandHandler</c> e <c>DeleteUserCommandHandler</c>, dentro la transazione che cancella la riga
/// dell'utente.
/// </summary>
/// <remarks>
/// <para>
/// <c>gamebook_photo_artifacts</c> ha chiavi <c>CASCADE</c> verso la campagna e verso il libro: le righe se ne vanno con le
/// campagne dell'utente (anche quelle cancellate logicamente) e con i suoi libri personali, anche dalle campagne degli
/// altri. Il file di ciascuna (<c>s3_key</c>) la cascata non lo vede, e resterebbe su storage senza più una riga che lo
/// ritrovi. Il comando legge le chiavi adesso, perché dopo il commit le righe non ci sono più, e chiede la cancellazione
/// dei file per dopo il commit: se la cancellazione dell'account non va a buon fine, le righe restano e i file anche.
/// </para>
/// <para>
/// Va inviato dentro una transazione aperta: senza, <c>IAfterCommitWork</c> cancella i file subito, prima della riga
/// dell'utente. Le righe non le cancella: lo fa la cascata, nella stessa transazione. Senza attributi di audit, come
/// <c>RevokeDepartingUserSlackTokensCommand</c>: la traccia è quella del comando che lo invia.
/// </para>
/// </remarks>
/// <param name="UserId">L'utente che se ne va.</param>
/// <returns>Quanti file aspettano la cancellazione.</returns>
internal sealed record DeleteDepartingUserGamebookPhotoFilesCommand(Guid UserId) : ICommand<int>;
