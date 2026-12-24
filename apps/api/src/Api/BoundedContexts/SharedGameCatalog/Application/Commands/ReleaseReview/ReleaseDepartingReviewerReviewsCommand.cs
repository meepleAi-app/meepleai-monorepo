using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Commands;

/// <summary>
/// #5515, decisione D2: le richieste di condivisione che un admin sta revisionando, quando il suo account sta per essere
/// cancellato. Tornano allo stato di prima, come con <see cref="ReleaseReviewCommand"/>. Lo inviano
/// <c>DeleteOwnAccountCommandHandler</c> e <c>DeleteUserCommandHandler</c>, subito prima di cancellare la riga dell'utente.
/// </summary>
/// <remarks>
/// <para>
/// <b>Non salva.</b> Le modifiche restano tracciate e le scrive il <c>SaveChangesAsync</c> di chi lo invia, quello che
/// cancella la riga di <c>users</c>: rilascio e cancellazione stanno nella stessa transazione, anche sulla strada del
/// proprio account, che una transazione sua non l'apre. EF scrive l'<c>UPDATE</c> delle richieste prima del
/// <c>DELETE</c> dell'utente, perché la loro chiave verso <c>users</c> puntava a lui. Per questo va inviato per ultimo:
/// un altro comando che salva, inviato dopo, scriverebbe il rilascio da solo.
/// </para>
/// <para>
/// Le richieste già chiuse (approvate, rifiutate) non si toccano: tengono il revisore fino al <c>DELETE</c>, e la chiave
/// <c>SET NULL</c> di <c>share_requests.reviewing_admin_id</c> lo porta a NULL.
/// </para>
/// <para>
/// Senza attributi di audit, come <c>DeleteDepartingUserPhotoBatchesCommand</c>: la traccia è quella del comando che lo
/// invia.
/// </para>
/// </remarks>
/// <param name="AdminId">L'admin che se ne va.</param>
internal sealed record ReleaseDepartingReviewerReviewsCommand(Guid AdminId) : ICommand<int>;
