using Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Infrastructure;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Domain.Validation;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// Handles <see cref="GetPublicLiveSessionByCodeQuery"/>. Loads the session by code and projects it
/// server-side into the narrow <see cref="PublicLiveSessionDto"/> (NOT the full MapToDto). Returns null
/// for an unknown code so the endpoint maps it to 404. Code-as-capability — no visibility gate. Issue #2590.
/// Seat names go through <see cref="PlayerDisplayNames.ForPublic"/> against the linked user's address (#5323).
/// </summary>
internal sealed class GetPublicLiveSessionByCodeQueryHandler
    : IQueryHandler<GetPublicLiveSessionByCodeQuery, PublicLiveSessionDto?>
{
    private readonly ILiveSessionRepository _sessionRepository;
    private readonly MeepleAiDbContext _db;

    public GetPublicLiveSessionByCodeQueryHandler(ILiveSessionRepository sessionRepository, MeepleAiDbContext db)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<PublicLiveSessionDto?> Handle(
        GetPublicLiveSessionByCodeQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var session = await _sessionRepository
            .GetByCodeAsync(query.SessionCode, cancellationToken)
            .ConfigureAwait(false);

        if (session is null)
        {
            return null;
        }

        // #5323: anyone holding the code reads this lobby. A seat name is a snapshot: seated by the server it went
        // through ForOthers, which keeps the part of the address before the «@» that an accepted invitation stores as
        // the name; seated by the wizard or the host it is the name as typed, which can be the address. Judge it with
        // ForPublic against the linked user's address. Nobody leaves the scoreboard: only an unfit name becomes neutral.
        var linkedEmails = await ReadLinkedEmailsAsync(session.Players, cancellationToken).ConfigureAwait(false);

        var players = session.Players
            .Select(p => new PublicLiveSessionPlayerDto(
                p.Id, PublicName(p, linkedEmails), p.Color, p.TotalScore, p.CurrentRank, p.IsActive))
            .ToList();

        return new PublicLiveSessionDto(
            session.Id,
            session.SessionCode,
            session.GameName,
            Slugifier.Slugify(session.GameName),
            session.Status,
            players);
    }

    /// <summary>
    /// The seat name as an anonymous visitor may see it. A guest has no address and is judged by shape, and so is the
    /// seat of a deleted user: <c>session_players.UserId</c> is ON DELETE SET NULL. A linked id without a users row
    /// (a read racing the deletion) has nothing to compare with, so it stays neutral.
    /// </summary>
    private static string PublicName(LiveSessionPlayer seat, IReadOnlyDictionary<Guid, string> linkedEmails)
    {
        if (seat.UserId is not { } userId)
            return PlayerDisplayNames.ForPublic(seat.DisplayName, email: null, PlayerDisplayNames.Player);

        return linkedEmails.TryGetValue(userId, out var email)
            ? PlayerDisplayNames.ForPublic(seat.DisplayName, email, PlayerDisplayNames.Player)
            : PlayerDisplayNames.Player;
    }

    /// <summary>The addresses of the users the seats are linked to, by user id, in one query.</summary>
    private async Task<Dictionary<Guid, string>> ReadLinkedEmailsAsync(
        IReadOnlyList<LiveSessionPlayer> seats, CancellationToken cancellationToken)
    {
        var userIds = seats
            .Where(p => p.UserId.HasValue)
            .Select(p => p.UserId!.Value)
            .Distinct()
            .ToList();
        if (userIds.Count == 0)
            return new Dictionary<Guid, string>();

        return await _db.Users
            .AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.Email })
            .ToDictionaryAsync(u => u.Id, u => u.Email, cancellationToken)
            .ConfigureAwait(false);
    }
}
