using System.Text.Json;
using Api.BoundedContexts.SessionTracking.Application.DTOs;
using Api.BoundedContexts.SessionTracking.Application.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SessionTracking;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Commands;

/// <summary>
/// Session Flow v2.1 — Plan 1bis T3.
/// Handles <see cref="CompleteGameNightCommand"/>: cascade-finalizes all
/// non-finalized sessions in the game night, marks link rows as Completed,
/// transitions the <c>GameNightEvent</c> entity to <c>Completed</c>, and
/// emits diary events (<c>session_finalized</c> per session +
/// <c>gamenight_completed</c> once).
///
/// Works at the persistence layer (EF entities) because the
/// <c>GameNightEvent</c> aggregate is <c>internal sealed</c> in the
/// GameManagement domain and the handler needs cross-BC coordination
/// with SessionTracking entities.
/// </summary>
/// <remarks>
/// #5515: also <see cref="CompleteGameNightBySystemCommand"/>, the same conclusion without the organizer check, for the
/// nights of an organizer who deletes their account. Its diary entries have no author: <c>CreatedBy</c> is null, as on
/// the entries of a deleted account.
/// </remarks>
internal sealed class CompleteGameNightCommandHandler
    : IRequestHandler<CompleteGameNightCommand, CompleteGameNightResult>,
      IRequestHandler<CompleteGameNightBySystemCommand, CompleteGameNightResult>
{
    private readonly MeepleAiDbContext _db;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly IDiaryStreamService _diaryStream;

    public CompleteGameNightCommandHandler(MeepleAiDbContext db, IUnitOfWork unitOfWork, TimeProvider timeProvider, IDiaryStreamService diaryStream)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _diaryStream = diaryStream ?? throw new ArgumentNullException(nameof(diaryStream));
    }

    public Task<CompleteGameNightResult> Handle(
        CompleteGameNightCommand request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CompleteAsync(request.GameNightEventId, request.UserId, cancellationToken);
    }

    public Task<CompleteGameNightResult> Handle(
        CompleteGameNightBySystemCommand request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CompleteAsync(request.GameNightEventId, organizerId: null, cancellationToken);
    }

    // organizerId: the caller, who must be the organizer; null for the system, which is not checked and writes the
    // diary entries without an author.
    private async Task<CompleteGameNightResult> CompleteAsync(
        Guid gameNightEventId,
        Guid? organizerId,
        CancellationToken cancellationToken)
    {

        // ── 1. Load GameNightEvent entity ──────────────────────────────
        // Issue #3866: `.AsTracking()` is REQUIRED on all three reads in this handler. The
        // DbContext default is NoTracking (PERF-06), so they came back DETACHED: the night stayed
        // InProgress, its sessions stayed Active and their links stayed open, while the handler
        // returned a result describing a completion that never happened.
        var nightEntity = await _db.GameNightEvents
            .AsTracking()
            .FirstOrDefaultAsync(e => e.Id == gameNightEventId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException(
                $"GameNightEvent {gameNightEventId} not found.");

        // #5515: a night without an organizer (a deleted account) matches no caller; only the system concludes it.
        if (organizerId is { } caller && nightEntity.OrganizerId != caller)
            throw new ForbiddenException("Only the night organizer can complete it.");

        // Epic #3188 Slice 4 — accept BOTH Published and InProgress as completable.
        //   • InProgress — the classic case: a session already went live (invariante #15 flipped the
        //                  night Published → InProgress on first go-live).
        //   • Published  — a DRAFT-ONLY night (Slice 3: an ad-hoc envelope is born Published and stays
        //                  Published while it holds only never-promoted Pending drafts). Completing it
        //                  cascade-finalizes those drafts below and closes their links — otherwise a
        //                  night whose sessions never went live could never be completed.
        // Draft / Cancelled / Completed / Corrupted stay rejected (409) — mirrors the Published||InProgress
        // guard on GameNightEvent.FinalizeNight and ResolveGameNightAsync's attach guard.
        if (!string.Equals(nightEntity.Status, "InProgress", StringComparison.Ordinal)
            && !string.Equals(nightEntity.Status, "Published", StringComparison.Ordinal))
            throw new ConflictException(
                $"GameNightEvent is in status '{nightEntity.Status}', cannot complete.");

        // ── 2. Discover sessions linked to this night ──────────────────
        var links = await _db.GameNightSessions
            .AsTracking()
            .Where(gns => gns.GameNightEventId == nightEntity.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var linkSessionIds = links.Select(l => l.SessionId).ToList();
        var sessionCount = linkSessionIds.Count;

        // ── 3. Cascade-finalize non-finalized sessions ─────────────────
#pragma warning disable MA0006 // EF LINQ expression — string.Equals does not translate to SQL
        var nonFinalizedSessions = await _db.SessionTrackingSessions
            .AsTracking()
            .Where(s => linkSessionIds.Contains(s.Id) && s.Status != "Finalized")
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
#pragma warning restore MA0006

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var finalizedCount = 0;
        var diaryEntities = new List<SessionEventEntity>();

        foreach (var session in nonFinalizedSessions)
        {
            session.Status = "Finalized";
            session.FinalizedAt = now;
            session.UpdatedAt = now;
            finalizedCount++;

            var durationSec = (int)(now - session.SessionDate).TotalSeconds;
            if (durationSec < 0) durationSec = 0;

            var sessionDiary = new SessionEventEntity
            {
                Id = Guid.NewGuid(),
                SessionId = session.Id,
                GameNightId = nightEntity.Id,
                EventType = "session_finalized",
                Timestamp = now,
                Payload = JsonSerializer.Serialize(new
                {
                    winnerId = (Guid?)null,
                    reason = "cascade_from_gamenight_complete",
                    durationSeconds = durationSec
                }),
                CreatedBy = organizerId,
                Source = "system",
                IsDeleted = false
            };
            _db.SessionEvents.Add(sessionDiary);
            diaryEntities.Add(sessionDiary);
        }

        // ── 4. Mark GameNightSession links as Completed ────────────────
#pragma warning disable MA0006 // In-memory LINQ on materialized list — ordinal comparison is fine
        foreach (var link in links.Where(l => l.Status != "Completed"))
#pragma warning restore MA0006
        {
            link.Status = "Completed";
            link.CompletedAt = _timeProvider.GetUtcNow();
        }

        // ── 5. Transition GameNight to Completed ───────────────────────
        nightEntity.Status = "Completed";
        nightEntity.UpdatedAt = _timeProvider.GetUtcNow();

        // ── 6. Emit gamenight_completed diary event ────────────────────
        var durationSeconds = (int)(now - nightEntity.CreatedAt).TotalSeconds;
        if (durationSeconds < 0) durationSeconds = 0;

        var anchorSessionId = linkSessionIds.FirstOrDefault();
        if (anchorSessionId != Guid.Empty)
        {
            var nightDiary = new SessionEventEntity
            {
                Id = Guid.NewGuid(),
                SessionId = anchorSessionId,
                GameNightId = nightEntity.Id,
                EventType = "gamenight_completed",
                Timestamp = now,
                Payload = JsonSerializer.Serialize(new
                {
                    gameNightEventId = nightEntity.Id,
                    sessionCount,
                    finalizedSessionCount = finalizedCount,
                    durationSeconds
                }),
                CreatedBy = organizerId,
                Source = "system",
                IsDeleted = false
            };
            _db.SessionEvents.Add(nightDiary);
            diaryEntities.Add(nightDiary);
        }

        // ── 7. Atomic save ─────────────────────────────────────────────
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Publish diary events to SSE stream after successful save.
        foreach (var de in diaryEntities)
        {
            _diaryStream.Publish(de.SessionId, new SessionEventDto(
                de.Id, de.SessionId, de.GameNightId,
                de.EventType, de.Timestamp, de.Payload,
                de.CreatedBy, de.Source));
        }

        return new CompleteGameNightResult(
            GameNightEventId: nightEntity.Id,
            SessionCount: sessionCount,
            FinalizedSessionCount: finalizedCount,
            DurationSeconds: durationSeconds);
    }
}
