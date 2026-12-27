using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.SharedKernel.Application.Interfaces;
using MediatR;

namespace Api.BoundedContexts.GameManagement.Application.Commands.GameNights;

/// <summary>
/// #5515: what happens to the game nights, and to the live games, of a user whose account is being deleted. Sent by
/// <c>DeleteOwnAccountCommandHandler</c> and <c>DeleteUserCommandHandler</c>, inside the transaction that deletes the
/// user row, so a deletion that fails changes none of it.
/// </summary>
/// <remarks>
/// <para>
/// The decisions are the user's (#5515, issuecomment-7972896111 and issuecomment-8119632661), in this order:
/// </para>
/// <list type="number">
/// <item><b>D1b</b> — a live game the user created and is still playing (InProgress or Paused) is closed by the system
/// with the scores recorded so far, as «Termina partita» does, and its game-night sitting with it.</item>
/// <item><b>D1a</b> — a night the user organizes that is in progress is concluded by the system, as «Concludi serata»
/// does: open sittings finalized, links closed, the diary kept, nobody notified.</item>
/// <item><b>D1c</b> — a draft, or a published night that never went live, is cancelled whatever its date, ad-hoc nights
/// included: the invitees are told by today's cancellation notifications.</item>
/// </list>
/// <para>
/// Completed, Cancelled and Corrupted nights stay as they are. Then the user row goes, and the foreign key sets the
/// organizer to null: what remains are nights that are over, which the participants still read and nobody manages.
/// </para>
/// <para>
/// The live games come first: a published night with the user's own game being played is cancelled once that game is
/// closed, not refused with the 409 of a game being played. A published night with somebody else's game still being
/// played is not cancelled under them: it is concluded, as a night that did go live (its status never caught up).
/// </para>
/// <para>
/// None of the three goes through the organizer's commands: they check the caller, and this user is about to stop
/// existing. They are the system commands (<c>…BySystemCommand</c>), internal and reachable from no route. Run twice,
/// it finds nothing left to do: every step selects by a state that it leaves behind.
/// </para>
/// </remarks>
/// <param name="UserId">The user who is leaving.</param>
internal sealed record CloseDepartingOrganizerGameNightsCommand(Guid UserId) : ICommand;

internal sealed class CloseDepartingOrganizerGameNightsCommandHandler
    : ICommandHandler<CloseDepartingOrganizerGameNightsCommand>
{
    private readonly ILiveSessionRepository _liveSessions;
    private readonly IGameNightEventRepository _gameNights;
    private readonly IMediator _mediator;
    private readonly ILogger<CloseDepartingOrganizerGameNightsCommandHandler> _logger;

    public CloseDepartingOrganizerGameNightsCommandHandler(
        ILiveSessionRepository liveSessions,
        IGameNightEventRepository gameNights,
        IMediator mediator,
        ILogger<CloseDepartingOrganizerGameNightsCommandHandler> logger)
    {
        _liveSessions = liveSessions ?? throw new ArgumentNullException(nameof(liveSessions));
        _gameNights = gameNights ?? throw new ArgumentNullException(nameof(gameNights));
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task Handle(CloseDepartingOrganizerGameNightsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var gamesClosed = await CloseLiveGamesAsync(command.UserId, cancellationToken).ConfigureAwait(false);

        var concluded = 0;
        var cancelled = 0;
        var nightIds = await _gameNights.GetOpenNightIdsOrganizedByAsync(command.UserId, cancellationToken)
            .ConfigureAwait(false);
        foreach (var nightId in nightIds)
        {
            var night = await _gameNights.GetByIdAsync(nightId, cancellationToken).ConfigureAwait(false);
            if (night is null)
                continue;

            if (await IsInProgressAsync(night, cancellationToken).ConfigureAwait(false))
            {
                await _mediator.Send(new CompleteGameNightBySystemCommand(night.Id), cancellationToken)
                    .ConfigureAwait(false);
                concluded++;
            }
            else
            {
                await _mediator.Send(new CancelGameNightBySystemCommand(night.Id), cancellationToken)
                    .ConfigureAwait(false);
                cancelled++;
            }
        }

        _logger.LogInformation(
            "Account deletion of {UserId}: {GamesClosed} live game(s) closed, {Concluded} game night(s) concluded, "
            + "{Cancelled} cancelled",
            command.UserId, gamesClosed, concluded, cancelled);
    }

    /// <summary>
    /// D1b: the live games the user created that are being played. A game in setup has no score to keep and cannot be
    /// completed (the domain wants it started): it stays, without its creator.
    /// </summary>
    private async Task<int> CloseLiveGamesAsync(Guid userId, CancellationToken cancellationToken)
    {
        var active = await _liveSessions.GetActiveByUserIdAsync(userId, cancellationToken).ConfigureAwait(false);
        var closed = 0;
        foreach (var game in active.Where(g => g.Status is LiveSessionStatus.InProgress or LiveSessionStatus.Paused))
        {
            await _mediator.Send(new CompleteLiveSessionCommand(game.Id), cancellationToken).ConfigureAwait(false);

            // The follow-up «Termina partita» sends: the sitting of the night, if the game has one, completes with the
            // winner and the ranks of the live game.
            await _mediator.Send(new CompleteNightLinkForLiveSessionCommand(game.Id), cancellationToken)
                .ConfigureAwait(false);
            closed++;
        }

        return closed;
    }

    /// <summary>
    /// D1a or D1c. In progress by its status, or published with a game still being played: someone else's, since the
    /// user's own were closed above.
    /// </summary>
    private async Task<bool> IsInProgressAsync(GameNightEvent night, CancellationToken cancellationToken) =>
        night.Status == GameNightStatus.InProgress
        || (night.Status == GameNightStatus.Published
            && await CancelGameNightCommandHandler.HasAGameBeingPlayedAsync(_liveSessions, night, cancellationToken)
                .ConfigureAwait(false));
}
