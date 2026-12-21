using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.GameManagement.Domain.Events;
using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.BoundedContexts.UserNotifications.Domain.ValueObjects;
using Api.Infrastructure;
using Api.SharedKernel.Application.EventHandlers;
using Api.SharedKernel.Domain.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.UserNotifications.Application.EventHandlers;

/// <summary>
/// #5368: dice all'account a cui è stato proposto un posto di una partita live che può accettarlo o rifiutarlo. Solo
/// in-app (<c>NotificationDispatcher.IsInAppOnly</c>): il nome della partita è testo libero di chi propone.
/// </summary>
/// <remarks>
/// <para>
/// La notifica porta nei metadati la partita e il posto (<c>liveSessionId</c>, <c>playerId</c>): i pulsanti Accetta e
/// Rifiuta li usano per le due rotte, che autorizzano il chiamante e non si fidano di quegli id. Nessun link: la pagina
/// della partita resta chiusa fino all'accettazione.
/// </para>
/// <para>
/// Il nome di chi propone è quello del suo profilo come lo vede chiunque (mai l'indirizzo). Se la proposta non c'è più
/// quando l'evento arriva (rifiutata, posto tolto, partita chiusa: con l'outbox la consegna può venire dopo), non parte
/// nulla: una proposta tolta subito dopo non diventa un messaggio a uno sconosciuto. Il dispatcher deduplica per
/// (destinatario, <see cref="SharedKernel.Domain.Events.DomainEventBase.EventId"/>), quindi una seconda consegna dello
/// stesso evento non notifica due volte.
/// </para>
/// </remarks>
internal sealed class LiveSessionSeatProposedNotificationHandler
    : DomainEventHandlerBase<LiveSessionSeatProposedEvent>
{
    /// <summary>Chi propone, quando il suo account non c'è più o non ha un nome mostrabile.</summary>
    internal const string UnknownProposer = "Qualcuno";

    private readonly INotificationDispatcher _dispatcher;
    private readonly IUserRepository _userRepository;

    public LiveSessionSeatProposedNotificationHandler(
        MeepleAiDbContext dbContext,
        INotificationDispatcher dispatcher,
        IUserRepository userRepository,
        ILogger<LiveSessionSeatProposedNotificationHandler> logger)
        : base(dbContext, logger)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
    }

    protected override async Task HandleEventAsync(
        LiveSessionSeatProposedEvent domainEvent, CancellationToken cancellationToken)
    {
        var stillProposed = await DbContext.SessionPlayers
            .AsNoTracking()
            .AnyAsync(p => p.Id == domainEvent.PlayerId
                && p.LiveGameSessionId == domainEvent.SessionId
                && p.IsActive
                && p.ProposedUserId == domainEvent.ProposedUserId, cancellationToken)
            .ConfigureAwait(false);
        if (!stillProposed)
        {
            Logger.LogInformation(
                "Seat {PlayerId} of live session {SessionId} is no longer proposed: no notification",
                domainEvent.PlayerId, domainEvent.SessionId);
            return;
        }

        var proposerName = UnknownProposer;
        if (domainEvent.ProposedByUserId is { } proposerId)
        {
            var proposer = await _userRepository.GetByIdAsync(proposerId, cancellationToken).ConfigureAwait(false);
            if (proposer is not null)
                proposerName = PlayerDisplayNames.ForPublicClamped(proposer.DisplayName, proposer.Email.Value, UnknownProposer);
        }

        var payload = new GenericPayload(
            "Ti hanno proposto un posto",
            $"{proposerName} ti ha proposto un posto nella partita «{domainEvent.GameName}». " +
            "Se accetti, la partita compare fra le tue e il posto prende il nome del tuo profilo.");

        await _dispatcher.DispatchAsync(new NotificationMessage
        {
            Type = NotificationType.LiveSessionSeatProposed,
            RecipientUserId = domainEvent.ProposedUserId,
            Payload = payload,
            Metadata = new { liveSessionId = domainEvent.SessionId, playerId = domainEvent.PlayerId },
            SourceEventId = domainEvent.EventId,
        }, cancellationToken).ConfigureAwait(false);
    }
}
