using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;

namespace Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;

/// <summary>
/// Handles adding a player to a live session.
/// Issue #4749: CQRS commands for live sessions.
/// </summary>
internal class AddPlayerToLiveSessionCommandHandler : ICommandHandler<AddPlayerToLiveSessionCommand, Guid>
{
    private readonly ILiveSessionRepository _sessionRepository;
    private readonly TimeProvider _timeProvider;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IMediator _mediator;

    public AddPlayerToLiveSessionCommandHandler(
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

    public async Task<Guid> Handle(AddPlayerToLiveSessionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var session = await LoadAsync(command, cancellationToken).ConfigureAwait(false);

        // A live game of its own, with no tracking session: the seat is all there is.
        if (session.TrackingSessionId is not { } trackingSessionId || command.Role == PlayerRole.Spectator)
        {
            var player = Seat(session, command);
            await _sessionRepository.UpdateAsync(session, cancellationToken).ConfigureAwait(false);
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return player.Id;
        }

        // #5190 (decision of 2026-11-29): a player added at the table joins the tracking session too, in the same
        // transaction. The tracking session is the record of the game, and the close from the live ranks its
        // participants only (CompleteNightLinkForLiveSessionCommand.LiveRanks): left out, the added player had no rank,
        // and everyone after them moved up one. Same name in both, so a guest is found again by name. A spectator does
        // not play, so it stays out. The players seated at a night's start or go-live come with the tracking roster and
        // never pass here. The players seated by the «Chi gioca?» sheet (CreateLiveSessionCommand.InitialPlayers, #5315)
        // do not pass here either, and their companion holds its owner alone: that game is in no night, so no close
        // ranks its participants. A player added later to such a game does join the companion, so its roster is the
        // owner plus the players added after the start. Read again inside the delegate: the strategy may run it again
        // after a transient failure.
        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var live = await LoadAsync(command, ct).ConfigureAwait(false);
            var player = Seat(live, command);
            await _sessionRepository.UpdateAsync(live, ct).ConfigureAwait(false);
            await _unitOfWork.SaveChangesAsync(ct).ConfigureAwait(false);

            // #5369: senza creatore (account cancellato) non c'è un proprietario a nome del quale aggiungere il giocatore
            // alla sessione di tracciamento. LoadAsync lascia arrivare qui solo una chiamata interna senza richiedente.
            var requestedBy = live.CreatedByUserId
                ?? throw new ConflictException(
                    $"Live session {live.Id} has no creator any more; players cannot be added to its tracking session.");
            await _mediator.Send(
                new AddParticipantCommand(trackingSessionId, player.DisplayName, player.UserId, requestedBy),
                ct).ConfigureAwait(false);

            return player.Id;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<LiveGameSession> LoadAsync(AddPlayerToLiveSessionCommand command, CancellationToken cancellationToken)
    {
        var session = await _sessionRepository.GetByIdAsync(command.SessionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException("LiveGameSession", command.SessionId.ToString());

        // #4398: solo il proprietario aggiunge giocatori; un ospite entra dalla sua rotta di invito.
        if (command.RequestedByUserId is { } requester && session.CreatedByUserId != requester)
        {
            throw new ForbiddenException("Only the session host can add players.");
        }

        return session;
    }

    /// <summary>
    /// The seat keeps the name trimmed (<c>LiveSessionPlayer</c>), as the tracking session does
    /// (<c>ParticipantInfo.Create</c>): the close matches a guest by the exact name, so the two must agree.
    /// </summary>
    private LiveSessionPlayer Seat(LiveGameSession session, AddPlayerToLiveSessionCommand command) =>
        session.AddPlayer(
            command.UserId,
            command.DisplayName,
            command.Color,
            _timeProvider,
            command.Role,
            command.AvatarUrl);
}

/// <summary>
/// Handles removing a player from a live session.
/// Issue #4749: CQRS commands for live sessions.
/// </summary>
internal class RemovePlayerFromLiveSessionCommandHandler : ICommandHandler<RemovePlayerFromLiveSessionCommand>
{
    private readonly ILiveSessionRepository _sessionRepository;
    private readonly TimeProvider _timeProvider;
    private readonly IUnitOfWork _unitOfWork;

    public RemovePlayerFromLiveSessionCommandHandler(
        ILiveSessionRepository sessionRepository,
        TimeProvider timeProvider,
        IUnitOfWork unitOfWork)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    }

    public async Task Handle(RemovePlayerFromLiveSessionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var session = await _sessionRepository.GetByIdAsync(command.SessionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException("LiveGameSession", command.SessionId.ToString());

        session.RemovePlayer(command.PlayerId, _timeProvider);
        await _sessionRepository.UpdateAsync(session, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Handles updating player turn order in a live session.
/// Issue #4749: CQRS commands for live sessions.
/// </summary>
internal class UpdatePlayerOrderCommandHandler : ICommandHandler<UpdatePlayerOrderCommand>
{
    private readonly ILiveSessionRepository _sessionRepository;
    private readonly TimeProvider _timeProvider;
    private readonly IUnitOfWork _unitOfWork;

    public UpdatePlayerOrderCommandHandler(
        ILiveSessionRepository sessionRepository,
        TimeProvider timeProvider,
        IUnitOfWork unitOfWork)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    }

    public async Task Handle(UpdatePlayerOrderCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var session = await _sessionRepository.GetByIdAsync(command.SessionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException("LiveGameSession", command.SessionId.ToString());

        session.SetTurnOrder(command.PlayerIds, _timeProvider);
        await _sessionRepository.UpdateAsync(session, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
