using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;

namespace Api.BoundedContexts.GameManagement.Application.DTOs.GameNights;

/// <summary>
/// Mapper helper for GameNight domain entities to DTOs.
/// Issue #46: GameNight API endpoints.
/// Issue #43: Added OrganizerName, UserName, PendingCount enrichment.
/// </summary>
internal static class GameNightMapperHelper
{
    // #4706: `guests` are the guests invited by email, added to the member counts. Omitted (zeros) only
    // where the caller has no guest data to give; every read that shows the counts passes it.
    // #4921: `viewerRsvpStatus` is the state already derived for the viewer (GameNightParticipation
    // .ViewerRsvpStatusAsync, which also knows the email guests); without it the RSVP row decides.
    public static GameNightDto MapToDto(
        GameNightEvent gameNight,
        string? organizerName,
        Guid? viewerId = null,
        GuestInvitationCounts guests = default,
        RsvpStatus? viewerRsvpStatus = null)
    {
        ArgumentNullException.ThrowIfNull(gameNight);

        return new GameNightDto(
            Id: gameNight.Id,
            OrganizerId: gameNight.OrganizerId,
            OrganizerName: organizerName,
            Title: gameNight.Title,
            Description: gameNight.Description,
            ScheduledAt: gameNight.ScheduledAt,
            Location: gameNight.Location,
            MaxPlayers: gameNight.MaxPlayers,
            GameIds: gameNight.GameIds,
            Status: gameNight.Status,
            AcceptedCount: gameNight.AcceptedCount + guests.Accepted,
            PendingCount: gameNight.Rsvps.Count(r => r.Status == RsvpStatus.Pending) + guests.Pending,
            TotalInvited: gameNight.Rsvps.Count + guests.Total,
            // #3084: the sessions collection is already eager-loaded on the read paths
            // (e.g. GetCompletedAsync .Include(e => e.Sessions)), so this is in-memory.
            SessionCount: gameNight.Sessions.Count,
            CreatedAt: gameNight.CreatedAt,
            UpdatedAt: gameNight.UpdatedAt,
            ViewerRsvpStatus: viewerRsvpStatus ?? (viewerId.HasValue ? gameNight.GetRsvp(viewerId.Value)?.Status : null));
    }

    public static GameNightRsvpDto MapToRsvpDto(GameNightRsvp rsvp, string userName)
    {
        ArgumentNullException.ThrowIfNull(rsvp);

        return new GameNightRsvpDto(
            Id: rsvp.Id,
            UserId: rsvp.UserId,
            UserName: userName,
            Status: rsvp.Status,
            RespondedAt: rsvp.RespondedAt,
            CreatedAt: rsvp.CreatedAt);
    }
}
