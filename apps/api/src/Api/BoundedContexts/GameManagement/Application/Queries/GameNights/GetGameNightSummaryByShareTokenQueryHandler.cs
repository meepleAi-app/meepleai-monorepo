using Api.BoundedContexts.GameManagement.Application.DTOs.GameNights;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.Infrastructure;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries.GameNights;

/// <summary>
/// Handles the anonymous shared-summary read (#2702). The token is a cryptographic secret —
/// possession authorises the read — so there is no participant/organiser check. A revoked or
/// unknown token resolves to null → 404. The projected summary never re-exposes the token
/// (<c>isViewerOrganizer: false</c>).
/// <para>
/// #5323: anyone holding the token reads the names, so the seat names go through
/// <see cref="GameNightSummaryPublicSeats"/>: one that is, or holds, the linked user's address or is the part of it
/// before the «@» (what an accepted invitation stores as the name) leaves the winner without a name and shows the
/// leaderboard row as «Giocatore». Ranks and the count of winners stay true, and the MVP is never a neutral name.
/// </para>
/// </summary>
internal sealed class GetGameNightSummaryByShareTokenQueryHandler
    : IQueryHandler<GetGameNightSummaryByShareTokenQuery, GameNightSummaryDto>
{
    private readonly IGameNightEventRepository _repository;
    private readonly MeepleAiDbContext _db;

    public GetGameNightSummaryByShareTokenQueryHandler(
        IGameNightEventRepository repository, MeepleAiDbContext db)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<GameNightSummaryDto> Handle(
        GetGameNightSummaryByShareTokenQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var gameNight = await _repository.GetByShareTokenAsync(query.ShareToken, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException("SharedGameNight", query.ShareToken);

        var winnerName = await GameNightSummaryWinnerResolver
            .BuildForPublicAsync(_db, gameNight, cancellationToken).ConfigureAwait(false);
        var eventCounts = await GameNightSummaryEventCounts
            .BuildAsync(_db, gameNight.Id, cancellationToken).ConfigureAwait(false);
        var leaderboard = await GameNightSummaryLeaderboard
            .BuildForPublicAsync(_db, gameNight, cancellationToken).ConfigureAwait(false);

        return GameNightSummaryMapper.Map(
            gameNight, winnerName, eventCounts, leaderboard, isViewerOrganizer: false);
    }
}
