using Api.BoundedContexts.GameManagement.Application.DTOs.GameNights;
using Api.BoundedContexts.GameManagement.Application.Queries.GameNights;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Api.SharedKernel.Domain.Validation;

namespace Api.BoundedContexts.GameManagement.Application.Queries.GameNights;

/// <summary>
/// Handles retrieval of RSVPs for a game night.
/// Issue #46: GameNight API endpoints.
/// Issue #43: Enriches DTO with UserName via batch user lookup, uses NotFoundException.
/// <para>
/// #5333: an invitation is a relation the organizer makes alone, with any user id: a draft does not even tell the
/// invitee (<c>PreInvite</c>), and a draft can be cancelled without ever being published. Until they accept, an
/// invitee is named by <see cref="PlayerDisplayNames.ForPublic"/>, as the regulars are, whatever the night's state:
/// who has not answered, who declined and who said maybe did not join the night. Once they accepted, they are named
/// by <see cref="PlayerDisplayNames.ForOthers"/>, like every player of a night. The caller's own name is no
/// stranger's, and stays as for a player.
/// </para>
/// </summary>
internal sealed class GetGameNightRsvpsQueryHandler : IQueryHandler<GetGameNightRsvpsQuery, IReadOnlyList<GameNightRsvpDto>>
{
    private readonly IGameNightEventRepository _repository;
    private readonly MeepleAiDbContext _context;

    public GetGameNightRsvpsQueryHandler(
        IGameNightEventRepository repository,
        MeepleAiDbContext context)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task<IReadOnlyList<GameNightRsvpDto>> Handle(GetGameNightRsvpsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var gameNight = await _repository.GetByIdAsync(query.GameNightId, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException("GameNightEvent", query.GameNightId.ToString());

        // #2698: participant-scoped read (organizer or invited) — closes the cross-tenant IDOR
        // where any authenticated user could read another user's roster + member names.
        var isParticipant = await GameNightParticipation
            .IsParticipantAsync(gameNight, query.CallerUserId, _repository, cancellationToken)
            .ConfigureAwait(false);
        if (!isParticipant)
            throw new ForbiddenException("Only the organizer or an invited player can view this game night's RSVPs.");

        var userIds = gameNight.Rsvps.Select(r => r.UserId).Distinct().ToList();
        var notJoined = gameNight.Rsvps
            .Where(r => r.Status != RsvpStatus.Accepted && r.UserId != query.CallerUserId)
            .Select(r => r.UserId)
            .ToHashSet();
        var userNames = await GameNightUserNames
            .LoadAsync(_context, userIds, PlayerDisplayNames.Player, notJoined, cancellationToken)
            .ConfigureAwait(false);

        return gameNight.Rsvps.Select(r => GameNightMapperHelper.MapToRsvpDto(
            r, userNames.GetValueOrDefault(r.UserId, "Unknown"))).ToList();
    }
}
