using Api.BoundedContexts.Authentication.Application.Queries;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Validation;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;

namespace Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;

/// <summary>
/// Handles <see cref="AcceptLiveSeatProposalCommand"/> (#5368).
/// </summary>
/// <remarks>
/// <para>
/// Il nome del posto lo scrive il server: quello del profilo, come lo vede chiunque (mai l'indirizzo né la sua parte
/// prima della «@», <see cref="PlayerDisplayNames.ForPublicClamped"/>), lo stesso che le pagine pubbliche mostrano per un
/// posto collegato (#5338); un profilo senza un nome mostrabile è «Giocatore», mai l'etichetta scelta da chi ha proposto.
/// Un nome già preso al tavolo diventa «Luca (2)» (<see cref="RosterDisplayNames.Unique"/>), non un 400.
/// </para>
/// <para>
/// Su una partita con la sessione di tracciamento, il posto proposto vi era entrato come ospite
/// (<c>AddPlayerToLiveSessionCommandHandler</c>): quel partecipante si collega all'account e prende lo stesso nome nella
/// stessa transazione, così la chiusura di una serata li abbina ancora (#5190). Un posto fatto sedere alla creazione non
/// vi era entrato, e resta fuori.
/// </para>
/// </remarks>
internal sealed class AcceptLiveSeatProposalCommandHandler : ICommandHandler<AcceptLiveSeatProposalCommand, Guid>
{
    private readonly ILiveSessionRepository _sessionRepository;
    private readonly TimeProvider _timeProvider;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IMediator _mediator;

    public AcceptLiveSeatProposalCommandHandler(
        ILiveSessionRepository sessionRepository,
        TimeProvider timeProvider,
        IUnitOfWork unitOfWork,
        IMediator mediator)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
    }

    public async Task<Guid> Handle(AcceptLiveSeatProposalCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var session = await LoadAsync(command.SessionId, cancellationToken).ConfigureAwait(false);
        if (session.TrackingSessionId is null)
        {
            var seat = await AcceptAsync(session, command, cancellationToken).ConfigureAwait(false);
            return seat.Player.Id;
        }

        // Two writes, the seat and the tracking participant: one transaction. Read again inside the delegate, which the
        // strategy may run again after a transient failure.
        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var live = await LoadAsync(command.SessionId, ct).ConfigureAwait(false);
            var (player, guestName) = await AcceptAsync(live, command, ct).ConfigureAwait(false);

            // #5369: senza creatore non c'è un proprietario a nome del quale toccare la sessione di tracciamento.
            if (live.TrackingSessionId is { } trackingSessionId && live.CreatedByUserId is { } owner)
            {
                await _mediator.Send(
                    new LinkGuestParticipantCommand(trackingSessionId, guestName, command.UserId, player.DisplayName, owner),
                    ct).ConfigureAwait(false);
            }

            return player.Id;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<LiveGameSession> LoadAsync(Guid sessionId, CancellationToken cancellationToken) =>
        await _sessionRepository.GetByIdAsync(sessionId, cancellationToken).ConfigureAwait(false)
        ?? throw new NotFoundException("LiveGameSession", sessionId.ToString());

    /// <summary>Links the seat, saves, and returns it with the guest name it had.</summary>
    private async Task<(LiveSessionPlayer Player, string GuestName)> AcceptAsync(
        LiveGameSession session, AcceptLiveSeatProposalCommand command, CancellationToken cancellationToken)
    {
        // The domain answers a closed game (409) before a missing proposal (404): a game closed before the answer has
        // dropped its proposals, and the caller is told the game is over rather than that nothing was proposed.
        var seat = session.SeatProposedTo(command.UserId);
        var guestName = seat?.DisplayName ?? string.Empty;
        var name = seat is null
            ? string.Empty
            : await ProfileNameAsync(session, seat, command.UserId, cancellationToken).ConfigureAwait(false);

        var player = session.AcceptSeatProposal(command.UserId, name, _timeProvider);
        await _sessionRepository.UpdateAsync(session, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return (player, guestName);
    }

    /// <summary>The name of the profile, as anyone sees it, unique among the other seats of the table.</summary>
    private async Task<string> ProfileNameAsync(
        LiveGameSession session, LiveSessionPlayer seat, Guid userId, CancellationToken cancellationToken)
    {
        var user = await _mediator.Send(new GetUserByIdQuery(userId), cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException("User", userId.ToString());

        // Not the guest label as a fallback: that name was chosen by whoever proposed, and the seat is now the account's.
        var profileName = PlayerDisplayNames.ForPublicClamped(user.DisplayName, user.Email, RosterDisplayNames.Player);

        return RosterDisplayNames.Unique(profileName, RosterDisplayNames.TakenAt(session, seat.Id));
    }
}

/// <summary>
/// Handles <see cref="DeclineLiveSeatProposalCommand"/> (#5368): the seat stays a guest with its name. The creator is not
/// told; the table sees the seat lose its «in attesa di conferma».
/// </summary>
internal sealed class DeclineLiveSeatProposalCommandHandler : ICommandHandler<DeclineLiveSeatProposalCommand, Guid>
{
    private readonly ILiveSessionRepository _sessionRepository;
    private readonly TimeProvider _timeProvider;
    private readonly IUnitOfWork _unitOfWork;

    public DeclineLiveSeatProposalCommandHandler(
        ILiveSessionRepository sessionRepository,
        TimeProvider timeProvider,
        IUnitOfWork unitOfWork)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    }

    public async Task<Guid> Handle(DeclineLiveSeatProposalCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var session = await _sessionRepository.GetByIdAsync(command.SessionId, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException("LiveGameSession", command.SessionId.ToString());

        var player = session.DeclineSeatProposal(command.UserId, _timeProvider);
        await _sessionRepository.UpdateAsync(session, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return player.Id;
    }
}
