using System.Linq.Expressions;
using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities.GameManagement;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Validation;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries.Dashboard;

/// <summary>
/// Handler for <see cref="GetFriendsActivityQuery"/>.
/// Asse C (#1898) WP1 T1 DEC-2: computes the dashboard "Cosa fanno i tuoi"
/// activity feed.
///
/// <para>Algorithm:
/// <list type="number">
///   <item>Find GameNights where the current user sits at the table (organizer, RSVP row, or an email
///         invitation accepted while logged in — the one rule, #4759/#4943), scheduled in the last
///         <see cref="FriendsWindowDays"/> days. These are the "shared game nights".</item>
///   <item>Collect distinct other User-linked participants from those nights:
///         organizers, RSVP user ids and accepted email guests bound to their account, excluding the
///         current user. These are qualified "friends" (MAJ-5).</item>
///   <item>Project recent activities by those friends on the GameNights the current user also sits at
///         (the same rule as step 1, the lists and the detail gate: #4760, decision of 2026-11-23), Draft
///         excluded, into three verbs:
///         <c>created</c> (friend is organizer, status != Completed),
///         <c>completed</c> (friend is organizer, status == Completed),
///         <c>joined</c> (friend has an Accepted RSVP, or accepted an email invitation).
///         A friend's night the current user is not at stays out, title and id included: the detail would
///         answer 403 to the link, and a title is what a surprise gives away.</item>
///   <item>Order by timestamp DESC and take <see cref="GetFriendsActivityQuery.Limit"/>.</item>
/// </list></para>
///
/// <para>RSVP/Status comparisons use string literals because the persistence
/// entities store these as strings (see <c>GameNightEventEntity.Status</c> and
/// <c>GameNightRsvpEntity.Status</c>). Enum-based comparisons would not translate
/// to SQL.</para>
/// </summary>
internal sealed class GetFriendsActivityQueryHandler
    : IQueryHandler<GetFriendsActivityQuery, IReadOnlyList<FriendActivityDto>>
{
    /// <summary>
    /// Spec MAJ-5: friendship qualification window. A User-linked player counts
    /// as a "friend" if they share at least one GameNight with the current user
    /// scheduled within this window.
    /// </summary>
    private const int FriendsWindowDays = 90;

    private const string GameNightEntityType = "gameNight";
    private const string CompletedStatus = "Completed";
    // nameof, not a literal: a rename of the enum member must not reopen the feed to Drafts in silence (#4760).
    private const string DraftStatus = nameof(GameNightStatus.Draft);
    private const string AcceptedRsvp = "Accepted";

    private readonly MeepleAiDbContext _context;

    public GetFriendsActivityQueryHandler(MeepleAiDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task<IReadOnlyList<FriendActivityDto>> Handle(
        GetFriendsActivityQuery request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.UserId == Guid.Empty)
        {
            return Array.Empty<FriendActivityDto>();
        }

        var now = DateTimeOffset.UtcNow;
        var windowStart = now.AddDays(-FriendsWindowDays);

        // «The current user sits at this night», read once: it picks the friends (step 1) and the nights
        // whose activity the current user may see (step 2).
        var participatedBy = await GameNightInvitationQueries
            .ParticipatedByAsync(_context, request.UserId, cancellationToken)
            .ConfigureAwait(false);

        // Step 1: discover friend user ids from shared game nights in the window.
        var friendUserIds = await DiscoverFriendUserIdsAsync(
            request.UserId,
            participatedBy,
            windowStart,
            cancellationToken).ConfigureAwait(false);

        if (friendUserIds.Count == 0)
        {
            return Array.Empty<FriendActivityDto>();
        }

        // #4943: the nights a friend sits at through an email invitation, read once for all friends. They
        // are both a reason to load the night (step 2) and a «joined» activity (step 4).
        var friendGuestSeats = await GameNightInvitationQueries
            .AcceptedGuestSeatsAsync(_context, i => friendUserIds.Contains(i.RespondedByUserId!.Value), cancellationToken)
            .ConfigureAwait(false);
        var guestSeatsByNight = friendGuestSeats
            .GroupBy(s => s.GameNightId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var friendGuestNightIds = guestSeatsByNight.Keys.ToList();

        // Step 2: load recent GameNights touched by any of those friends, among the ones the current user
        // sits at and that are no longer a Draft (#4760). Both filters come before the Take, or the nights
        // they drop would eat the overfetch.
        // Overfetch (Limit * 3) so the per-night fan-out (1 organizer activity +
        // N accepted-RSVP activities) still has enough material after the final
        // timestamp-desc sort.
        var overfetchCount = Math.Max(request.Limit * 3, request.Limit);
        var recentNights = await _context.GameNightEvents
            .AsNoTracking()
            .Where(participatedBy)
            .Where(gn => gn.Status != DraftStatus)
            .Where(gn => (gn.OrganizerId != null && friendUserIds.Contains(gn.OrganizerId.Value))
                || gn.Rsvps.Any(r => friendUserIds.Contains(r.UserId))
                || friendGuestNightIds.Contains(gn.Id))
            .OrderByDescending(gn => gn.UpdatedAt ?? gn.CreatedAt)
            .Take(overfetchCount)
            .Select(gn => new GameNightProjection(
                gn.Id,
                gn.Title,
                gn.OrganizerId,
                gn.Status,
                gn.CreatedAt,
                gn.UpdatedAt,
                gn.Rsvps
                    .Where(r => friendUserIds.Contains(r.UserId) && r.Status == AcceptedRsvp)
                    .Select(r => new RsvpProjection(r.UserId, r.RespondedAt))
                    .ToList()))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Step 3: hydrate display info for all friend user ids that actually
        // appear in the projections (organizer or accepted-RSVP author).
        var friendInfoMap = await LoadFriendDisplayInfoAsync(
            friendUserIds,
            cancellationToken).ConfigureAwait(false);

        // Step 4: fan out into FriendActivityDto and sort/limit.
        var activities = new List<FriendActivityDto>(capacity: overfetchCount);

        foreach (var night in recentNights)
        {
            // Organizer activity: "created" or "completed". #5515: none for a night whose organizer deleted their account.
            if (night.OrganizerId is { } organizerId
                && friendUserIds.Contains(organizerId)
                && friendInfoMap.TryGetValue(organizerId, out var organizer))
            {
                var verb = string.Equals(night.Status, CompletedStatus, StringComparison.Ordinal)
                    ? "completed"
                    : "created";

                activities.Add(new FriendActivityDto(
                    FriendUserId: organizerId,
                    Avatar: organizer.AvatarUrl ?? string.Empty,
                    Name: organizer.DisplayName,
                    Verb: verb,
                    GameOrEventId: night.Id,
                    GameOrEventType: GameNightEntityType,
                    GameOrEventName: night.Title,
                    Timestamp: night.UpdatedAt ?? night.CreatedAt));
            }

            // Joined activities: accepted RSVPs by friends, and seats taken through an email invitation
            // (#4943). One per (friend, night): a friend with both an RSVP row and an accepted invitation on
            // the same night joined it once.
            var joined = night.FriendAcceptedRsvps
                .Select(r => (r.UserId, r.RespondedAt))
                .Concat(guestSeatsByNight.TryGetValue(night.Id, out var seats)
                    ? seats.Select(s => (s.UserId, s.RespondedAt))
                    : [])
                .GroupBy(j => j.UserId)
                .Select(g => g.First());

            foreach (var (userId, respondedAt) in joined)
            {
                if (userId == night.OrganizerId)
                {
                    // Avoid double-counting when an organizer also has an RSVP row
                    // (defensive — RSVPs typically don't include the organizer).
                    continue;
                }

                if (!friendInfoMap.TryGetValue(userId, out var friend))
                {
                    continue;
                }

                activities.Add(new FriendActivityDto(
                    FriendUserId: userId,
                    Avatar: friend.AvatarUrl ?? string.Empty,
                    Name: friend.DisplayName,
                    Verb: "joined",
                    GameOrEventId: night.Id,
                    GameOrEventType: GameNightEntityType,
                    GameOrEventName: night.Title,
                    Timestamp: respondedAt ?? night.CreatedAt));
            }
        }

        return activities
            .OrderByDescending(a => a.Timestamp)
            .Take(request.Limit)
            .ToList();
    }

    /// <summary>
    /// Discovers User-linked friends of <paramref name="userId"/> by looking at
    /// GameNights scheduled within the friends window where the current user sits at the table
    /// (<see cref="GameNightInvitationQueries.ParticipatedByAsync"/>: organizer, RSVP row, or an email
    /// invitation accepted while logged in). The friends are everybody else at those tables: the
    /// organizer, the RSVP rows, and the email guests bound to their account (#4943). A Draft makes
    /// nobody a friend (#4760): it is not activity yet, so it does not decide whose activity is shown.
    /// </summary>
    private async Task<HashSet<Guid>> DiscoverFriendUserIdsAsync(
        Guid userId,
        Expression<Func<GameNightEventEntity, bool>> participatedBy,
        DateTimeOffset windowStart,
        CancellationToken cancellationToken)
    {
        // Composite query: pull (Id, OrganizerId, RsvpUserIds) for shared nights only.
        var sharedNights = await _context.GameNightEvents
            .AsNoTracking()
            .Where(gn => gn.ScheduledAt >= windowStart)
            .Where(participatedBy)
            .Where(gn => gn.Status != DraftStatus)
            .Select(gn => new SharedNightProjection(
                gn.Id,
                gn.OrganizerId,
                gn.Rsvps.Select(r => r.UserId).ToList()))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var friendIds = new HashSet<Guid>();
        foreach (var night in sharedNights)
        {
            // #5515: a night without an organizer (a deleted account) gives no friend for it.
            if (night.OrganizerId is { } organizerId && organizerId != userId)
            {
                friendIds.Add(organizerId);
            }

            foreach (var participantId in night.ParticipantUserIds)
            {
                if (participantId != userId)
                {
                    friendIds.Add(participantId);
                }
            }
        }

        if (sharedNights.Count > 0)
        {
            var sharedNightIds = sharedNights.Select(n => n.Id).ToList();
            var guestSeats = await GameNightInvitationQueries
                .AcceptedGuestSeatsAsync(_context, i => sharedNightIds.Contains(i.GameNightId), cancellationToken)
                .ConfigureAwait(false);
            foreach (var seat in guestSeats)
            {
                if (seat.UserId != userId)
                {
                    friendIds.Add(seat.UserId);
                }
            }
        }

        return friendIds;
    }

    /// <summary>
    /// Loads display info (DisplayName/AvatarUrl) for the given user ids.
    /// <para>
    /// #5333: a friend's name goes through <see cref="PlayerDisplayNames.ForOthers"/>: never their address, nor a name
    /// that holds it, and the neutral name when there is no usable one. It used to be made up from the part of the
    /// address before the «@» when the name was missing. The part before the «@» that a friend chose as their name
    /// stays (#4780): among the players of a night it is a known face. Only a friend who acted is named: the organizer
    /// of a night shared with the reader, or one who accepted it.
    /// </para>
    /// </summary>
    private async Task<Dictionary<Guid, FriendDisplayInfo>> LoadFriendDisplayInfoAsync(
        HashSet<Guid> userIds,
        CancellationToken cancellationToken)
    {
        if (userIds.Count == 0)
        {
            return new Dictionary<Guid, FriendDisplayInfo>();
        }

        var users = await _context.Users
            .AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new
            {
                u.Id,
                u.DisplayName,
                u.Email,
                u.AvatarUrl,
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return users.ToDictionary(
            u => u.Id,
            u => new FriendDisplayInfo(
                DisplayName: PlayerDisplayNames.ForOthers(u.DisplayName, u.Email, PlayerDisplayNames.Player),
                AvatarUrl: u.AvatarUrl));
    }

    // ── Projection records (private nested) ─────────────────────────────────

    private sealed record SharedNightProjection(
        Guid Id,
        Guid? OrganizerId,
        List<Guid> ParticipantUserIds);

    private sealed record GameNightProjection(
        Guid Id,
        string Title,
        Guid? OrganizerId,
        string Status,
        DateTimeOffset CreatedAt,
        DateTimeOffset? UpdatedAt,
        List<RsvpProjection> FriendAcceptedRsvps);

    private sealed record RsvpProjection(
        Guid UserId,
        DateTimeOffset? RespondedAt);

    private sealed record FriendDisplayInfo(
        string DisplayName,
        string? AvatarUrl);
}
