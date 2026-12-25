using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.SessionAssistant;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.SharedKernel.Domain.ValueObjects;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.SessionAssistant;

/// <summary>
/// <see cref="IAssistantRulesReadiness"/> sopra la definizione di «regolamento pronto» che il resto del prodotto
/// già usa: <see cref="GetKbReadinessQuery"/>, la
/// stessa del controllo alla creazione di una sessione (#5288: almeno un PDF con un indice cercabile, qualunque sia il
/// suo stato). Un avviso del pannello e un 422 dell'avvio non devono contraddirsi.
/// </summary>
/// <remarks>
/// Quella definizione è calcolata per i giochi del catalogo. Un gioco privato dell'host (#5350) ha la sua: il
/// regolamento è pronto quando le risposte hanno qualcosa da leggere per l'host su quel gioco, cioè le schede KB di
/// <see cref="IRagAccessService.GetAccessibleKbCardsAsync"/>: i PDF del gioco che l'host può leggere (ADR-101), attivi
/// per le risposte, con un indice cercabile (<c>KbIndex</c>). Per ogni altro id (il gioco privato di un altro, uno
/// cancellato, nessun gioco) non si dice niente (<c>null</c>): un avviso sbagliato è peggio di nessun avviso.
/// </remarks>
internal sealed class LiveSessionRulesReadiness(IMediator mediator, MeepleAiDbContext db, IRagAccessService ragAccess)
    : IAssistantRulesReadiness
{
    public async Task<bool?> HasIndexedRulesAsync(Guid? gameId, Guid hostUserId, CancellationToken cancellationToken)
    {
        if (gameId is not { } id)
        {
            return null;
        }

        var isCatalogGame = await db.SharedGames
            .AsNoTracking()
            .AnyAsync(g => g.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (!isCatalogGame)
        {
            return await PrivateGameHasIndexedRulesAsync(id, hostUserId, cancellationToken).ConfigureAwait(false);
        }

        // #5281: the rulebook the assistant can consult is the host's — the public PDFs and theirs (ADR-101 §9).
        var readiness = await mediator
            .Send(new GetKbReadinessQuery(id, PdfViewer.Of(hostUserId)), cancellationToken)
            .ConfigureAwait(false);
        return readiness.IsReady;
    }

    private async Task<bool?> PrivateGameHasIndexedRulesAsync(Guid id, Guid hostUserId, CancellationToken cancellationToken)
    {
        // The game cerca_regole may read for the host (RagAccessService rule 4): theirs, not deleted (the query filter).
        var isHostsPrivateGame = await db.PrivateGames
            .AsNoTracking()
            .AnyAsync(g => g.Id == id && g.OwnerId == hostUserId, cancellationToken)
            .ConfigureAwait(false);
        if (!isHostsPrivateGame)
        {
            return null;
        }

        // The role only opens the access, which the ownership above already opens: it does not widen the PDFs.
        var cards = await ragAccess
            .GetAccessibleKbCardsAsync(hostUserId, id, UserRole.User, cancellationToken)
            .ConfigureAwait(false);
        return cards.Count > 0;
    }
}
