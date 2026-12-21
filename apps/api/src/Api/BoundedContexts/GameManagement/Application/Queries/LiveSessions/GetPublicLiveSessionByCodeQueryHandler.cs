using Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Infrastructure;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Domain.Validation;
using Api.SharedKernel.Infrastructure.Persistence;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// Handles <see cref="GetPublicLiveSessionByCodeQuery"/>. Loads the session by code and projects it
/// server-side into the narrow <see cref="PublicLiveSessionDto"/> (NOT the full MapToDto). Returns null
/// for an unknown code so the endpoint maps it to 404. Code-as-capability — no visibility gate. Issue #2590.
/// Seat names go through <see cref="PlayerDisplayNames.ForPublicSeat(string?, Guid?, IReadOnlyDictionary{Guid, PlayerDisplayNames.LinkedAccount}, string)"/>
/// (#5323, #5338), and a seat taken away from the table is not listed.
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

        // #5323, #5338: anyone holding the code reads this lobby. A seat linked to an account is named by the account's
        // profile, not by the name on the seat: the host links any account and writes any name, and judged against the
        // account's address that name made this lobby an oracle on the part before the «@». A guest keeps its own name,
        // judged by shape; so does the seat of a deleted user, whose UserId is set to null. A seat taken away from the
        // table is not shown: the page reads the game being played, and the web app drops those seats already. Nobody
        // else leaves the scoreboard: only an unfit name becomes neutral.
        // #5368: a seat proposed to an account that has not answered shows a neutral label, not the host's text: the host
        // usually writes the profile name of the person proposed. The table (IsAuthorizedParticipant) keeps the label.
        var seats = session.Players.Where(p => p.IsActive).ToList();
        var accounts = await LinkedAccounts
            .ReadAsync(_db, seats.Select(p => p.UserId), cancellationToken)
            .ConfigureAwait(false);

        var players = seats
            .Select(p => new PublicLiveSessionPlayerDto(
                p.Id,
                p.AwaitsConfirmation
                    ? PlayerDisplayNames.AwaitingConfirmation
                    : PlayerDisplayNames.ForPublicSeat(p.DisplayName, p.UserId, accounts, PlayerDisplayNames.Player),
                p.Color,
                p.TotalScore,
                p.CurrentRank,
                p.IsActive))
            .ToList();

        return new PublicLiveSessionDto(
            session.Id,
            session.SessionCode,
            session.GameName,
            Slugifier.Slugify(session.GameName),
            session.Status,
            players);
    }
}
