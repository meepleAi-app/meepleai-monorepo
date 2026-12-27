using System.Text.Json;
using MediatR;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Application.DTOs;
using Api.BoundedContexts.SessionTracking.Application.Services;
using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.SessionTracking.Domain.Events;
using Api.BoundedContexts.SessionTracking.Domain.Repositories;
using Api.BoundedContexts.SessionTracking.Domain.Services;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SessionTracking;
using Api.Infrastructure.Extensions;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.SessionTracking.Application.Commands;

public class FinalizeSessionCommandHandler
    : IRequestHandler<FinalizeSessionCommand, FinalizeSessionResult>,
      IRequestHandler<FinalizeSessionBySystemCommand, FinalizeSessionResult>
{
    private readonly ISessionRepository _sessionRepository;
    private readonly IScoreEntryRepository _scoreEntryRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ISessionSyncService _syncService;
    private readonly MeepleAiDbContext _db;
    private readonly TimeProvider _timeProvider;
    private readonly IDiaryStreamService _diaryStream;

    public FinalizeSessionCommandHandler(
        ISessionRepository sessionRepository,
        IScoreEntryRepository scoreEntryRepository,
        IUnitOfWork unitOfWork,
        ISessionSyncService syncService,
        MeepleAiDbContext db,
        TimeProvider timeProvider,
        IDiaryStreamService diaryStream)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _scoreEntryRepository = scoreEntryRepository ?? throw new ArgumentNullException(nameof(scoreEntryRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _syncService = syncService ?? throw new ArgumentNullException(nameof(syncService));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _diaryStream = diaryStream ?? throw new ArgumentNullException(nameof(diaryStream));
    }

    public Task<FinalizeSessionResult> Handle(FinalizeSessionCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return FinalizeAsync(request.SessionId, request.FinalRanks, request.NoWinner, request.RequestedBy, cancellationToken);
    }

    /// <summary>
    /// #5515: the finalize the system does, with no caller and so no IDOR guard. Explicit, because the command is
    /// internal and this class is public.
    /// </summary>
    Task<FinalizeSessionResult> IRequestHandler<FinalizeSessionBySystemCommand, FinalizeSessionResult>.Handle(
        FinalizeSessionBySystemCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return FinalizeAsync(request.SessionId, request.FinalRanks, request.NoWinner, requestedBy: null, cancellationToken);
    }

    // requestedBy: the caller the IDOR guard checks; null only for FinalizeSessionBySystemCommand.
    private async Task<FinalizeSessionResult> FinalizeAsync(
        Guid sessionId,
        Dictionary<Guid, int> finalRanks,
        bool noWinner,
        Guid? requestedBy,
        CancellationToken cancellationToken)
    {
        var request = new FinalizeRequest(sessionId, finalRanks, noWinner);

        // Verify session exists and can be finalized
        var session = await _sessionRepository.GetByIdAsync(request.SessionId, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException($"Session {request.SessionId} not found");

        // IDOR guard (security review high-priority): only the session owner or a registered
        // (User-linked) participant may finalize. Finalizing destroys the live session and triggers
        // the KB cleanup + game-night link-close cascade, so this must run before any state mutation.
        // Mirrors UpdateSessionScoresCommandHandler. #5515: skipped only by the system finalize, which has no caller.
        if (requestedBy is { } caller &&
            session.UserId != caller &&
            !session.Participants.Any(p => p.UserId == caller))
        {
            throw new ForbiddenException(
                $"User {caller} is not authorized to finalize session {request.SessionId}.");
        }

        if (session.Status != SessionStatus.Active && session.Status != SessionStatus.Paused)
        {
            throw new ConflictException($"Cannot finalize session with status {session.Status}");
        }

        // Verify all participants have ranks
        var allParticipantIds = session.Participants.Select(p => p.Id).ToHashSet();
        var rankedParticipantIds = request.FinalRanks.Keys.ToHashSet();

        if (!allParticipantIds.SetEquals(rankedParticipantIds))
        {
            throw new ConflictException("All participants must have a final rank");
        }

        // Get all score entries for final score calculation
        var scoreEntries = await _scoreEntryRepository.GetBySessionIdAsync(request.SessionId, cancellationToken).ConfigureAwait(false);

        // Calculate final scores
        var finalScores = scoreEntries
            .GroupBy(e => e.ParticipantId)
            .ToDictionary(
                g => g.Key,
                g => g.Sum(e => e.ScoreValue)
            );

        // Finalize session using domain method
        session.Finalize();

        // #4780: the ranks are kept on the participants. They were computed and dropped («known limitation»), and the
        // history's winner, the night recap's leaderboard and the export read an empty column.
        session.RecordFinalRanks(request.FinalRanks);

        // #4780: the winner is the single participant ranked 1. A tie at the top (1, 1, 3 — a competition ranking is
        // valid since #4780) gives none, and FirstOrDefault would have picked one of the two. With NoWinner the ranks
        // only order the participants (#4752). The event and the diary below read the same value.
        var winnerIdRaw = WinnerOf(request);

        // BE-3 #1590: emit session.finalized domain event BEFORE UpdateAsync so it is collected
        // (SessionRepository.UpdateAsync calls CollectDomainEvents — Task 5) and durably logged to
        // domain_event_logs atomically with the session update + the session_events diary row below.
        // This MediatR dispatch ALSO activates the previously-dormant KnowledgeBase
        // SessionFinalizedEventHandler cascade cleanup (it was raised for SSE only until now).
        var winnerIdForEvent = winnerIdRaw;
        var winnerNameForEvent = winnerIdForEvent != Guid.Empty
            ? session.Participants.FirstOrDefault(p => p.Id == winnerIdForEvent)?.DisplayName
            : null;
        var finalizedAtForEvent = session.FinalizedAt ?? _timeProvider.GetUtcNow().UtcDateTime;
        var durationMinutesForEvent = Math.Max(0, (int)(finalizedAtForEvent - session.SessionDate).TotalMinutes);
        string? gameNameForEvent = null;
        if (session.GameId != Guid.Empty)
        {
            gameNameForEvent = await _db.SharedGames
                .AsNoTracking()
                .Where(g => g.Id == session.GameId)
                .Select(g => g.Title)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        // #1642: construct the event once and reuse the same instance for both the
        // domain-event pipeline (AddDomainEvent → collector → MediatR via SaveChangesAsync)
        // and the SSE broadcast (PublishEventAsync).  Previously two separate instances were
        // built; the second (SSE path) was sparse — missing UserId/GameId/GameName/PlayerCount/
        // WinnerName — and introduced latent risk if a non-idempotent handler were added later.
        var sessionFinalizedEvent = new SessionFinalizedEvent
        {
            SessionId = session.Id,
            UserId = session.UserId,
            GameId = session.GameId,
            GameName = gameNameForEvent,
            PlayerCount = session.Participants.Count,
            WinnerId = winnerIdForEvent != Guid.Empty ? winnerIdForEvent : null,
            WinnerName = winnerNameForEvent,
            FinalRanks = request.FinalRanks,
            DurationMinutes = durationMinutesForEvent,
            Timestamp = _timeProvider.GetUtcNow().UtcDateTime,
        };
        session.AddDomainEvent(sessionFinalizedEvent);

        // Save session (adds tracked changes; SaveChangesAsync below flushes)
        await _sessionRepository.UpdateAsync(session, cancellationToken).ConfigureAwait(false);

        Guid? winnerIdNullable = winnerIdRaw != Guid.Empty ? winnerIdRaw : null;

        // P1B-T2: emit session_finalized diary event in the same transaction.
        // Compute scoreboard snapshot (totals per participant).
        var scoreboardSnapshot = await _db.SessionTrackingScoreEntries
            .AsNoTracking()
            .Where(e => e.SessionId == session.Id)
            .GroupBy(e => e.ParticipantId)
            .Select(g => new
            {
                participantId = g.Key,
                total = g.Sum(e => e.ScoreValue)
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Resolve GameNightId via the link row (if any) so the diary entry is
        // correlated with the cross-game timeline.
        var gameNightId = await _db.ResolveGameNightIdAsync(session.Id, cancellationToken).ConfigureAwait(false);

        // Issue #3157 C1 — close this session's game_night_sessions link so a finalized
        // session does not leave an orphaned open live-slot. Without this, once the
        // restored ix_game_night_sessions_unique_active partial unique index is in place a
        // NEW session in the same night (minting a fresh InProgress link) would hit a unique
        // violation.
        //
        // Epic #3188 Slice 4 — broaden the close to BOTH non-terminal link states:
        //   • InProgress — a session that went live (Slice 2 go-live promoted Pending → InProgress).
        //   • Pending    — a never-promoted DRAFT link (Slice 3: a direct create is born Pending and
        //                  the Session stays Active without ever going live). Finalizing such a Session
        //                  must not leave its draft link orphaned as Pending; it becomes Completed too
        //                  (parity with the live path — a finalized session's link is terminal).
        // Guarded on the two non-terminal statuses → idempotent, and a no-op when Path B
        // (CompleteGameNightSession) or the CompleteGameNight cascade already closed the link to a
        // terminal state (Completed / Skipped).
        // #3866: `.AsTracking()` is REQUIRED — the DbContext default is NoTracking (PERF-06), so
        // without it the two assignments below reached no change tracker and the link stayed open.
        // Finalizing a session left its GameNightSession link Pending (or InProgress) forever.
        var openLink = await _db.GameNightSessions
            .AsTracking()
            .FirstOrDefaultAsync(
                l => l.SessionId == session.Id
                    && (l.Status == nameof(GameNightSessionStatus.InProgress)
                        || l.Status == nameof(GameNightSessionStatus.Pending)),
                cancellationToken)
            .ConfigureAwait(false);
        if (openLink is not null)
        {
            openLink.Status = nameof(GameNightSessionStatus.Completed);
            openLink.CompletedAt = _timeProvider.GetUtcNow().UtcDateTime;
        }

        var finalizedAt = session.FinalizedAt ?? _timeProvider.GetUtcNow().UtcDateTime;
        var durationSeconds = (int)(finalizedAt - session.SessionDate).TotalSeconds;
        if (durationSeconds < 0) durationSeconds = 0;

        var finalizedPayload = JsonSerializer.Serialize(new
        {
            winnerId = winnerIdNullable,
            durationSeconds,
            scoreboard = scoreboardSnapshot
        });

        var diaryEntity = new SessionEventEntity
        {
            Id = Guid.NewGuid(),
            SessionId = session.Id,
            GameNightId = gameNightId,
            EventType = "session_finalized",
            Timestamp = _timeProvider.GetUtcNow().UtcDateTime,
            Payload = finalizedPayload,
            CreatedBy = session.UserId,
            Source = "system",
            IsDeleted = false
        };
        _db.SessionEvents.Add(diaryEntity);

        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _diaryStream.Publish(diaryEntity.SessionId, new SessionEventDto(
            diaryEntity.Id, diaryEntity.SessionId, diaryEntity.GameNightId,
            diaryEntity.EventType, diaryEntity.Timestamp, diaryEntity.Payload,
            diaryEntity.CreatedBy, diaryEntity.Source));

        var winnerId = winnerIdRaw;

        // UserLibrary integration placeholder
        if (session.GameId != Guid.Empty)
        {
            // CreateGamesPlayedCommand integration
        }

        // GST-003: Publish SSE event for session finalization.
        // #1642: reuse the single sessionFinalizedEvent instance (full payload) instead of
        // constructing a sparse second instance.  PublishEventAsync writes to an in-memory
        // Channel — it does NOT go through MediatR — so there is no dual-dispatch risk.
        await _syncService.PublishEventAsync(request.SessionId, sessionFinalizedEvent, cancellationToken).ConfigureAwait(false);

        // Invariante #13 (#1896 WP2 T4): detect a coexisting live session linked to the same
        // GameNightEvent. When present, the response will carry X-Warning-Code:
        // SAVED_WHILE_LIVE_ACTIVE so the FE can surface a non-blocking toast informing the
        // user that draft+live siblings coexist. The operation itself is NOT blocked — 200 OK.
        // Reuses gameNightId already resolved on line 150 (avoids a second round-trip).
        // IsLive == (StartedAt != null && FinalizedAt == null). We exclude the current session
        // by Id (its FinalizedAt was just set, but explicit exclusion is defensive against
        // tracking-state ambiguity in InMemory provider used by unit tests).
        bool liveActiveWarning = false;
        if (gameNightId is not null)
        {
            liveActiveWarning = await _db.SessionTrackingSessions
                .AsNoTracking()
                .Where(s => s.Id != session.Id)
                .Where(s => s.StartedAt != null && s.FinalizedAt == null)
                .Where(s => _db.GameNightSessions.Any(link =>
                    link.SessionId == s.Id && link.GameNightEventId == gameNightId))
                .AnyAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        return new FinalizeSessionResult(
            winnerId != Guid.Empty ? winnerId : null,
            finalScores,
            LiveActiveWarning: liveActiveWarning
        );
    }

    /// <summary>What the two commands share: the session, its ranks, and whether nobody won.</summary>
    private sealed record FinalizeRequest(Guid SessionId, Dictionary<Guid, int> FinalRanks, bool NoWinner);

    /// <summary>The single participant ranked 1, or <see cref="Guid.Empty"/> with a tie at the top or NoWinner.</summary>
    private static Guid WinnerOf(FinalizeRequest request)
    {
        if (request.NoWinner)
            return Guid.Empty;

        var firstPlace = request.FinalRanks.Where(kvp => kvp.Value == 1).Select(kvp => kvp.Key).Take(2).ToList();
        return firstPlace.Count == 1 ? firstPlace[0] : Guid.Empty;
    }
}
