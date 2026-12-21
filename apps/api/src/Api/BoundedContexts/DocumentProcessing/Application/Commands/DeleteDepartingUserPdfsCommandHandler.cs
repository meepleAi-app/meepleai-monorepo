using Api.BoundedContexts.DocumentProcessing.Infrastructure.External;
using Api.BoundedContexts.EntityRelationships.Domain.Enums;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.Middleware.Exceptions;
using Api.Services;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Application.Services;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.DocumentProcessing.Application.Commands;

/// <summary>
/// Handles <see cref="DeleteDepartingUserPdfsCommand"/> (#5369).
/// </summary>
/// <remarks>
/// <para>
/// Si guardano i PDF che l'utente ha caricato. <b>Uno resta</b>, scollegato da lui, se è un documento del catalogo che
/// un altro utente usa ancora; ogni altro si cancella. In dettaglio:
/// </para>
/// <list type="bullet">
/// <item><description>
/// <b>Documento del catalogo</b>: sta su un gioco del catalogo e non su un gioco privato, ed è pubblico oppure arriva
/// da un contributo (<c>ContributorId</c>). Un PDF non pubblico caricato da un utente su un gioco del catalogo è suo:
/// dalla #5281 lo legge solo lui, e se ne va con lui.
/// </description></item>
/// <item><description>
/// <b>Lo usa un altro utente</b> se: un altro utente ha un collegamento vivo Game → KbCard verso il PDF, da un gioco
/// del catalogo che esiste (è il collegamento che la deduplicazione dà al secondo utente che carica lo stesso file,
/// #4326); oppure il PDF è pubblico e il gioco ha le risposte aperte a tutti (<c>IsRagPublic</c>, ADR-096); oppure il
/// PDF è pubblico e un altro utente ha dichiarato di possedere il gioco, che è ciò che gli apre le risposte. L'accesso
/// che un admin ha a tutto non conta come uso.
/// </description></item>
/// <item><description>
/// <b>Un PDF associato a un gioco del catalogo</b> (<c>shared_game_documents</c>) resta sempre: è la scelta di un admin, e
/// la chiave esterna verso il PDF è <c>RESTRICT</c>.
/// </description></item>
/// </list>
/// <para>
/// Il collegamento di un altro utente è una dichiarazione, non un fatto: <c>POST /library/entity-links</c> ne lascia
/// scrivere uno fra due id qualunque (<see cref="KbCardLinkRule"/>). Qui basta, perché tiene in vita solo un documento
/// già condiviso con tutti o arrivato da un contributo: un PDF privato si cancella comunque.
/// </para>
/// <para>
/// <b>Transazione.</b> Ogni PDF passa da <see cref="KbDocumentDeletion"/>, che salva da sé. Dentro
/// <c>DeleteUserCommand</c> ([AtomicAudit]) tutto sta nella transazione del comando, e copertine e file si cancellano
/// dopo il suo commit. Dalla cancellazione del proprio account, che non apre una transazione, ogni PDF si cancella e
/// fa commit da solo, prima della riga dell'utente: se dopo qualcosa fallisce, i PDF già cancellati restano
/// cancellati, e ripetere la richiesta riparte da quelli rimasti.
/// </para>
/// </remarks>
internal sealed class DeleteDepartingUserPdfsCommandHandler
    : ICommandHandler<DeleteDepartingUserPdfsCommand, DepartingUserPdfs>
{
    private readonly MeepleAiDbContext _db;
    private readonly KbDocumentDeletion _deletion;
    private readonly ILogger<DeleteDepartingUserPdfsCommandHandler> _logger;

    public DeleteDepartingUserPdfsCommandHandler(
        MeepleAiDbContext db,
        IAgentDefinitionRepository agents,
        IVectorStoreAdapter vectorStore,
        IAiResponseCacheService cacheService,
        Api.BoundedContexts.KnowledgeBase.Application.Services.ISemanticResponseCache semanticCache,
        IHybridCacheService hybridCache,
        IAfterCommitWork afterCommit,
        ILogger<DeleteDepartingUserPdfsCommandHandler> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _deletion = new KbDocumentDeletion(
            db, agents, vectorStore, cacheService, semanticCache, hybridCache, afterCommit, logger,
            nameof(DeleteDepartingUserPdfsCommandHandler));
    }

    public async Task<DepartingUserPdfs> Handle(DeleteDepartingUserPdfsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = command.UserId;

        // IgnoreQueryFilters vale per tutta la query, sotto-query comprese: i filtri di cancellazione sono scritti a
        // mano. Un'associazione al catalogo cancellata logicamente tiene comunque il PDF, perché la chiave esterna c'è.
        var pdfs = await _db.PdfDocuments
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.UploadedByUserId == userId)
            .Select(p => new
            {
                p.Id,
                IsCatalogDocument = p.SharedGameId != null && p.PrivateGameId == null
                                    && (p.IsPublic || p.ContributorId != null),
                p.IsPublic,
                AssociatedToCatalog = _db.SharedGameDocuments.Any(d => d.PdfDocumentId == p.Id),
                LinkedByAnotherUser = _db.EntityLinks.Any(l =>
                    !l.IsDeleted
                    && l.SourceEntityType == MeepleEntityType.Game
                    && l.TargetEntityType == MeepleEntityType.KbCard
                    && l.TargetEntityId == p.Id
                    && l.OwnerUserId != userId
                    && _db.SharedGames.Any(g => g.Id == l.SourceEntityId && !g.IsDeleted)),
                AnswersOpenToAll = _db.SharedGames.Any(g => g.Id == p.SharedGameId && !g.IsDeleted && g.IsRagPublic),
                OwnedByAnotherUser = _db.UserLibraryEntries.Any(e =>
                    e.SharedGameId == p.SharedGameId && e.UserId != userId && e.OwnershipDeclaredAt != null),
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var kept = pdfs
            .Where(p => p.AssociatedToCatalog
                        || (p.IsCatalogDocument
                            && (p.LinkedByAnotherUser || (p.IsPublic && (p.AnswersOpenToAll || p.OwnedByAnotherUser)))))
            .Select(p => p.Id)
            .ToList();

        var deleted = new List<Guid>();
        foreach (var pdf in pdfs.Where(p => !kept.Contains(p.Id)))
        {
            try
            {
                await _deletion.DeleteAsync(pdf.Id, cancellationToken).ConfigureAwait(false);
                deleted.Add(pdf.Id);
            }
            catch (NotFoundException)
            {
                // Qualcun altro l'ha cancellato fra la lettura e qui: è lo stato che volevamo.
            }
        }

        _logger.LogInformation(
            "Departing user {UserId}: {Deleted} PDFs deleted, {Kept} catalog PDFs kept without an uploader",
            userId, deleted.Count, kept.Count);

        return new DepartingUserPdfs(deleted, kept);
    }
}
