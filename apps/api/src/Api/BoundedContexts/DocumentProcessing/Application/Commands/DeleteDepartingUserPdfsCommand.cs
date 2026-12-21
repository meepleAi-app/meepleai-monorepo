using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.DocumentProcessing.Application.Commands;

/// <summary>
/// #5369: i PDF caricati da un utente il cui account sta per essere cancellato. Lo inviano
/// <c>DeleteOwnAccountCommandHandler</c> e <c>DeleteUserCommandHandler</c>, dopo i loro controlli e prima di cancellare
/// la riga dell'utente.
/// </summary>
/// <remarks>
/// <para>
/// <b>Si cancellano</b>, con la cancellazione canonica (<see cref="KbDocumentDeletion"/>: embedding, riga, passaggi,
/// documento vettoriale, copertina, file, cache), i PDF privati dell'utente e quelli del catalogo che nessun altro usa.
/// </para>
/// <para>
/// <b>Restano</b>, scollegati dall'utente, i PDF del catalogo che un altro utente usa ancora (decisione (a) di #4638): la
/// chiave esterna <c>pdf_documents.UploadedByUserId</c> è <c>ON DELETE SET NULL</c>, quindi è la cancellazione della riga
/// dell'utente a scollegarli. La regola sta in <see cref="DeleteDepartingUserPdfsCommandHandler"/>.
/// </para>
/// <para>
/// Senza attributi di audit, di proposito: dentro <c>DeleteUserCommand</c>, che è [AtomicAudit], questo comando gira nella
/// sua transazione, e un secondo [AtomicAudit] ne aprirebbe un'altra sulla stessa connessione. La traccia della
/// cancellazione è quella del comando che lo invia.
/// </para>
/// </remarks>
/// <param name="UserId">L'utente che se ne va.</param>
internal sealed record DeleteDepartingUserPdfsCommand(Guid UserId) : ICommand<DepartingUserPdfs>;

/// <summary>Cosa è successo ai PDF dell'utente che se ne va.</summary>
/// <param name="Deleted">I PDF cancellati.</param>
/// <param name="Kept">I PDF del catalogo tenuti perché un altro utente li usa; restano senza uploader.</param>
internal sealed record DepartingUserPdfs(IReadOnlyList<Guid> Deleted, IReadOnlyList<Guid> Kept);
