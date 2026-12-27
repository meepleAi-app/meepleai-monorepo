using Api.BoundedContexts.GameManagement.Application.Queries.GameNights;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.Extensions.Caching.Hybrid;

namespace Api.BoundedContexts.GameManagement.Application.Commands.GameNights;

/// <summary>
/// Handles cancellation of a game night event.
/// Issue #46: GameNight API endpoints.
/// Issue #43: Uses NotFoundException, calls UpdateAsync, publishes domain events via aggregate.
/// </summary>
/// <remarks>
/// <para>
/// #4856: the cancellation changes the NIGHT, not its invitations (another aggregate), and the public page behind
/// each invitation link is cached for a minute under a per-token tag. The tag of every invitation of the night is
/// dropped here, in the handler and not from the cancellation event: the events of staging and production run from
/// the outbox seconds later, after the emails to the guests, and the link would keep showing the night meanwhile
/// (<c>CancelGameNightInvitationCommandHandler</c> drops its own page the same way, #4698). It is done even when
/// the night was already cancelled, so a retry repairs a drop that failed the first time.
/// </para>
/// <para>
/// Best effort: the cancellation is committed, so a failure to drop (an L2 that is down) is a warning and not a 500
/// that makes the organizer repeat a done thing; the page expires within a minute anyway. It evicts the
/// distributed entry and this process's local one only.
/// </para>
/// <para>
/// #5515: also <see cref="CancelGameNightBySystemCommand"/>, the cancellation of the account deletion, without the
/// organizer check.
/// </para>
/// </remarks>
internal sealed class CancelGameNightCommandHandler
    : ICommandHandler<CancelGameNightCommand>,
      ICommandHandler<CancelGameNightBySystemCommand>
{
    /// <summary>#4780: the 409 of a night whose game is being played. The client says «termina prima la partita».</summary>
    public const string LiveGameInProgressCode = "game_night_has_live_game";

    private readonly IGameNightEventRepository _repository;
    private readonly IGameNightInvitationRepository _invitations;
    private readonly ILiveSessionRepository _liveSessions;
    private readonly IUnitOfWork _unitOfWork;
    private readonly HybridCache _cache;
    private readonly ILogger<CancelGameNightCommandHandler> _logger;

    public CancelGameNightCommandHandler(
        IGameNightEventRepository repository,
        IGameNightInvitationRepository invitations,
        ILiveSessionRepository liveSessions,
        IUnitOfWork unitOfWork,
        HybridCache cache,
        ILogger<CancelGameNightCommandHandler> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _invitations = invitations ?? throw new ArgumentNullException(nameof(invitations));
        _liveSessions = liveSessions ?? throw new ArgumentNullException(nameof(liveSessions));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task Handle(CancelGameNightCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return CancelAsync(command.GameNightId, command.UserId, cancellationToken);
    }

    public Task Handle(CancelGameNightBySystemCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return CancelAsync(command.GameNightId, organizerId: null, cancellationToken);
    }

    // organizerId: the caller, who must be the organizer; null for the system, which is not checked.
    private async Task CancelAsync(Guid gameNightId, Guid? organizerId, CancellationToken cancellationToken)
    {
        var gameNight = await _repository.GetByIdAsync(gameNightId, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException("GameNightEvent", gameNightId.ToString());

        // #5515: a night without an organizer (a deleted account) matches no caller.
        if (organizerId is { } caller && gameNight.OrganizerId != caller)
            throw new AccessDeniedException("Only the organizer can cancel a game night");

        // #4780 (decision of 2026-11-25): a night is not cancelled under a game being played. Its live game and the
        // correlated GameSession would keep their quota slot until someone ended them, from a night nobody can open
        // any more. «Being played» is a live game started and not completed — InProgress or Paused: a pause frees the
        // night's link (it goes back to Pending), so the link alone does not say it. Not asked again of a night
        // already cancelled, so that a retry stays the no-op it was.
        if (gameNight.Status is not (GameNightStatus.Cancelled or GameNightStatus.Completed)
            && await HasAGameBeingPlayedAsync(_liveSessions, gameNight, cancellationToken).ConfigureAwait(false))
        {
            throw new ConflictException(
                LiveGameInProgressCode, "A game of this night is being played: end it before cancelling the night.");
        }

        try
        {
            gameNight.Cancel();
        }
        catch (InvalidOperationException ex)
        {
            throw new ConflictException(ex.Message);
        }

        await _repository.UpdateAsync(gameNight, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await DropCachedPagesAsync(gameNight.Id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// True when a sitting of the night has a live game started and not completed. A night has at most five sittings,
    /// so one read each. #5515: the account deletion asks it too, to tell a published night being played from one
    /// that never went live.
    /// </summary>
    internal static async Task<bool> HasAGameBeingPlayedAsync(
        ILiveSessionRepository liveSessions, GameNightEvent gameNight, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(liveSessions);
        ArgumentNullException.ThrowIfNull(gameNight);

        foreach (var sitting in gameNight.Sessions)
        {
            var live = await liveSessions
                .GetByTrackingSessionIdAsync(sitting.SessionId, cancellationToken)
                .ConfigureAwait(false);
            if (live?.Status is LiveSessionStatus.InProgress or LiveSessionStatus.Paused)
                return true;
        }

        return false;
    }

    private async Task DropCachedPagesAsync(Guid gameNightId, CancellationToken cancellationToken)
    {
        IReadOnlyList<GameNightInvitation> invitations;
        try
        {
            invitations = await _invitations.GetByGameNightIdAsync(gameNightId, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Best effort after a committed cancellation: see the remarks of the handler
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Could not list the invitations of cancelled game night {GameNightId} to drop their cached pages; they expire on their own",
                gameNightId);
            return;
        }
#pragma warning restore CA1031

        foreach (var invitation in invitations)
        {
            try
            {
                await _cache
                    .RemoveByTagAsync(GetGameNightInvitationByTokenQueryHandler.CacheTagPrefix + invitation.Token, cancellationToken)
                    .ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Best effort after a committed cancellation: see the remarks of the handler
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "Could not drop the cached page of an invitation of cancelled game night {GameNightId}; it expires on its own",
                    gameNightId);
            }
#pragma warning restore CA1031
        }
    }
}
