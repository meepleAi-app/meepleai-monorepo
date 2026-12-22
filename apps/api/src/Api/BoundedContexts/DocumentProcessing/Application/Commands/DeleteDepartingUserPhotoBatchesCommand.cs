using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.DocumentProcessing.Application.Commands;

/// <summary>
/// #5515: i lotti di foto di un utente il cui account sta per essere cancellato, righe e file. Lo inviano
/// <c>DeleteOwnAccountCommandHandler</c> e <c>DeleteUserCommandHandler</c>, dopo i loro controlli e prima di cancellare la
/// riga dell'utente.
/// </summary>
/// <remarks>
/// <para>
/// La chiave esterna <c>photo_batch_uploads.user_id</c> è <c>CASCADE</c>: senza questo comando le righe se ne andavano con
/// l'account e i file restavano nello storage, irraggiungibili.
/// </para>
/// <para>
/// Senza attributi di audit, come <see cref="DeleteDepartingUserPdfsCommand"/>: dentro <c>DeleteUserCommand</c>, che è
/// [AtomicAudit], gira nella sua transazione, e la traccia è quella del comando che lo invia.
/// </para>
/// </remarks>
/// <param name="UserId">L'utente che se ne va.</param>
internal sealed record DeleteDepartingUserPhotoBatchesCommand(Guid UserId) : ICommand<int>;
