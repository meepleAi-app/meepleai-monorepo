using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Domain.Repositories;
using Api.BoundedContexts.SessionTracking.Domain.Services;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Commands.GameNights;

/// <summary>
/// Handles completing the current in-progress session within a game night (#2634 C4).
/// Atomically: completes the GameNightSession (setting the winner) AND finalizes the correlated
/// tracking Session via <see cref="FinalizeSessionCommand"/> — so the tracking Session doesn't
/// stay live (no orphan / no diverging winner) and its finalize events fire. The WinnerId is
/// write-validated as a participant of the session (409, never a silent no-winner).
/// </summary>
internal sealed class CompleteGameNightSessionCommandHandler : ICommandHandler<CompleteGameNightSessionCommand>
{
    private readonly IGameNightEventRepository _repository;
    private readonly ISessionRepository _sessionRepository;
    private readonly IMediator _mediator;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAutoSaveSchedulerService _autoSaveScheduler;

    public CompleteGameNightSessionCommandHandler(
        IGameNightEventRepository repository,
        ISessionRepository sessionRepository,
        IMediator mediator,
        IUnitOfWork unitOfWork,
        IAutoSaveSchedulerService autoSaveScheduler)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _autoSaveScheduler = autoSaveScheduler ?? throw new ArgumentNullException(nameof(autoSaveScheduler));
    }

    public async Task Handle(CompleteGameNightSessionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // #3636: ExecuteInTransactionAsync — BeginTransactionAsync lancia sotto la retry strategy
        // attiva fuori da Testing. Rollback e commit sono ora della UoW, quindi `commitStarted` e i
        // rollback manuali spariscono; i catch restano solo per mappare l'eccezione.
        // #5158: the night is read, and checked, INSIDE the delegate. Read before it, a retry after a transient
        // failure found the aggregate the failed attempt had already completed, and CompleteCurrentSession refused
        // it («no in-progress session») with a 409. Each attempt now starts from the database.
        Guid completedSessionId;
        try
        {
            completedSessionId = await _unitOfWork.ExecuteInTransactionAsync(async ct =>
            {
                var gameNight = await _repository.GetByIdAsync(command.GameNightId, ct).ConfigureAwait(false)
                    ?? throw new NotFoundException("GameNightEvent", command.GameNightId.ToString());

                if (gameNight.OrganizerId != command.UserId)
                    throw new ForbiddenException("Only the organizer can complete sessions.");

                var currentSession = gameNight.CurrentSession
                    ?? throw new ConflictException("No in-progress session to complete.");
                var trackingSessionId = currentSession.SessionId;

                // Load the tracking Session up front to (a) write-validate the winner and (b) build the
                // finalize ranks — a WinnerId that is not a participant is a 409, not a silent no-winner
                // (panel must-fix #3).
                var session = await _sessionRepository.GetByIdAsync(trackingSessionId, ct).ConfigureAwait(false)
                    ?? throw new NotFoundException("Session", trackingSessionId.ToString());

                if (command.WinnerId is { } winnerId)
                {
                    var winner = session.Participants.FirstOrDefault(p => p.Id == winnerId)
                        ?? throw new ConflictException("Winner must be a participant of the session.");

                    // #4780 PR 4: the winner of a night is a player with an account (decision of 2026-11-25). The close
                    // from the live game already leaves a guest's first place without a winner; the hand-picked one did not.
                    if (!winner.UserId.HasValue)
                        throw new ConflictException("A guest cannot be the winner: the winner of a night is a player with an account.");
                }

                // #4780: from the live, the live ranks — when they still name exactly this session's participants (one
                // could have joined since they were read). Otherwise, the ranks the night always built.
                var finalRanks = command.FinalRanks is { } liveRanks && RanksEveryParticipant(liveRanks, session.Participants)
                    ? new Dictionary<Guid, int>(liveRanks)
                    : BuildFinalRanks(session.Participants, command.WinnerId);

                try
                {
                    gameNight.CompleteCurrentSession(command.WinnerId);
                }
                catch (InvalidOperationException ex)
                {
                    // The aggregate's own guard (no in-progress session to complete) speaks to the user: a
                    // 409 with its message. Only this call is in the catch (#4780, as the start and go-live
                    // did in #4752): an InvalidOperationException from EF, Npgsql or the finalize below is
                    // not a conflict, and must neither become a 409 nor leak its message.
                    throw new ConflictException(ex.Message);
                }

                await _repository.UpdateAsync(gameNight, ct).ConfigureAwait(false);
                await _unitOfWork.SaveChangesAsync(ct).ConfigureAwait(false);

            // Cross-BC: finalize the tracking Session in the SAME transaction. Session.Finalize
            // enforces Active/Paused; its inner SaveChangesAsync enlists in this ambient tx, so the
            // DB changes (GameNightSession complete + tracking Session finalize) roll back together.
            // KNOWN RISK (accepted, → SI-3-proper): FinalizeSessionCommandHandler's SSE side-effects
            // (_diaryStream.Publish + _syncService.PublishEventAsync) fire before the commit, so a
            // rare commit failure leaves phantom broadcasts — clients self-correct on the next poll.
            // See must-fix #5 in the C4 spec (2026-07-05-issue-2634-c4-winner-completa-design.md).
            // #3636 amplia leggermente quella finestra già accettata: sotto la retry strategy il
            // delegate può essere rieseguito, quindi i broadcast possono ripetersi. Stesso effetto
            // (i client si riallineano), stessa mitigazione; spostarli fuori è SI-3-proper.
            // RequestedBy = session.UserId: this is a trusted internal orchestration path. The caller's
            // authority was already enforced above (the organizer check) — the FinalizeSessionCommand
            // IDOR guard targets direct HTTP callers, so we finalize on behalf of the tracking session's
            // owner to avoid spuriously blocking a legitimate game-night completion.
                await _mediator.Send(
                    // #5369: l'organizzatore, se l'account del proprietario della sessione è stato cancellato.
                    new FinalizeSessionCommand(trackingSessionId, finalRanks, session.UserId ?? command.UserId, NoWinner: !command.WinnerId.HasValue),
                    ct).ConfigureAwait(false);

                return trackingSessionId;
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("The session was modified concurrently. Please retry.");
        }

        await _autoSaveScheduler.RemoveAsync(completedSessionId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The ranks <see cref="FinalizeSessionCommand"/> needs when the night completes the game itself (no live
    /// ranks, #4780): every participant, 1..N with no ties, a valid competition ranking. The winner is 1 and the
    /// rest follow in join order; with no
    /// winner the order is just the join order, and <c>NoWinner</c> tells the finalize not to record rank 1
    /// as one.
    ///
    /// <para>Before #4752 this gave the winner 1 and EVERYONE ELSE 2, and "all 2" with no winner. That is
    /// 1..N only for exactly two participants: with three or more (<c>[1,2,2]</c>) or with no winner
    /// (<c>[2,2]</c>) the finalize failed its own validation, so a night game could not be completed.
    /// The unit tests mocked the finalize away and never saw it.</para>
    /// </summary>
    private static bool RanksEveryParticipant(
        IReadOnlyDictionary<Guid, int> ranks,
        IEnumerable<Api.BoundedContexts.SessionTracking.Domain.Entities.Participant> participants)
    {
        var ids = participants.Select(p => p.Id).ToHashSet();
        return ids.SetEquals(ranks.Keys);
    }

    internal static Dictionary<Guid, int> BuildFinalRanks(
        IEnumerable<Api.BoundedContexts.SessionTracking.Domain.Entities.Participant> participants, Guid? winnerId)
    {
        var ranks = new Dictionary<Guid, int>();
        var next = 1;

        if (winnerId is { } winner)
            ranks[winner] = next++;

        foreach (var participant in participants.OrderBy(p => p.JoinOrder).ThenBy(p => p.Id))
        {
            if (!ranks.ContainsKey(participant.Id))
                ranks[participant.Id] = next++;
        }

        return ranks;
    }
}
