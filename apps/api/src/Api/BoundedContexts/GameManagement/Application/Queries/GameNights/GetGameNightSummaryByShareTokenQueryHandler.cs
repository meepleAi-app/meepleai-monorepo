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
/// #5323, #5338: anyone holding the token reads the names, so the seats are named through
/// <see cref="GameNightSummaryPublicSeats"/>: a seat linked to an account by the account's profile, a guest by its own
/// name. A name that is, or holds, an address, or is the part of the account's address before the «@» (what an
/// accepted invitation stores as the name), leaves the winner without a name and shows the leaderboard row as
/// «Giocatore». Ranks and the count of winners stay true. The MVP is never a neutral name, and never someone with fewer
/// wins than a hidden winner: <see cref="GameNightSummaryWinnerResolver.PublicMvp"/>.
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

        var seats = await GameNightSummaryPublicSeats
            .ReadAsync(_db, gameNight.Sessions.Select(s => s.SessionId).ToList(), cancellationToken)
            .ConfigureAwait(false);
        var eventCounts = await GameNightSummaryEventCounts
            .BuildAsync(_db, gameNight.Id, cancellationToken).ConfigureAwait(false);

        var summary = GameNightSummaryMapper.Map(
            gameNight,
            GameNightSummaryWinnerResolver.ForPublic(seats),
            eventCounts,
            GameNightSummaryLeaderboard.ForPublic(seats),
            isViewerOrganizer: false);

        // The mapper counts the MVP on the names it is given, and here a hidden winner has none: its wins would go
        // uncounted and the next winner would take its place.
        return summary with { Mvp = GameNightSummaryWinnerResolver.PublicMvp(gameNight, seats) };
    }
}
