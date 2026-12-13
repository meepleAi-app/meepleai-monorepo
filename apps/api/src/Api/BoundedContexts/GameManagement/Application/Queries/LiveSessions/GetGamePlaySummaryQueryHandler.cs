using System.Text.Json;
using Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.UserLibrary.Application.Queries.PrivateGames;
using Api.Infrastructure;
using Api.Infrastructure.Entities.GameManagement;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// Handles <see cref="GetGamePlaySummaryQuery"/>. #5315: due proiezioni senza tracciamento su
/// <c>live_game_sessions</c>, ristrette alle partite del gioco create dall'utente
/// (<see cref="LiveSessionParticipation.CreatedBy"/>, decisione del 2026-12-13): la partita di un altro non diventa
/// il suo «Riprendi» né la sua «Ultima partita», anche se ci siede col suo account. I giocatori con account portano
/// il nome del loro profilo (<see cref="LiveSessionParticipation.SeatName"/>). Le statistiche della libreria e le
/// <c>PlayRecords</c> non c'entrano: le prime contano solo le partite registrate a mano, e nessuna delle due conosce
/// i giochi privati.
/// </summary>
internal sealed class GetGamePlaySummaryQueryHandler : IQueryHandler<GetGamePlaySummaryQuery, GamePlaySummaryDto>
{
    /// <summary>
    /// Una partita «in corso» per «Riprendi»: ogni stato prima di <c>Completed</c>. <c>Setup</c> sta fra
    /// <c>Created</c> e <c>InProgress</c>, ed è anche lui una partita non finita.
    /// </summary>
    private static readonly int[] UnfinishedStatuses =
    [
        (int)LiveSessionStatus.Created,
        (int)LiveSessionStatus.Setup,
        (int)LiveSessionStatus.InProgress,
        (int)LiveSessionStatus.Paused,
    ];

    private readonly MeepleAiDbContext _db;
    private readonly IMediator _mediator;

    public GetGamePlaySummaryQueryHandler(MeepleAiDbContext db, IMediator mediator)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
    }

    public async Task<GamePlaySummaryDto> Handle(GetGamePlaySummaryQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.PrivateGameId is { } privateGameId)
        {
            await EnsureCallerOwnsPrivateGameAsync(privateGameId, query.UserId, cancellationToken)
                .ConfigureAwait(false);
        }

        var sessions = SessionsOfTheGame(query).CreatedBy(query.UserId);

        // La partita non finita toccata per ultima, come le partite attive del cruscotto (UpdatedAt).
        var active = await sessions
            .Where(s => UnfinishedStatuses.Contains(s.Status))
            .OrderByDescending(s => s.UpdatedAt)
            .ThenByDescending(s => s.CreatedAt)
            .ThenBy(s => s.Id)
            .Select(s => new
            {
                s.Id,
                s.Status,
                s.StartedAt,
                PlayerCount = s.Players.Count(p => p.IsActive && p.Role != LiveSessionParticipation.SpectatorRole),
            })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        var completed = await sessions
            .Where(s => s.Status == (int)LiveSessionStatus.Completed && s.CompletedAt != null)
            .OrderByDescending(s => s.CompletedAt)
            .ThenBy(s => s.Id)
            .Select(s => new
            {
                s.Id,
                CompletedAt = s.CompletedAt!.Value,
                s.StartedAt,
                s.TurnOrderJson,
                Seats = s.Players
                    .Where(p => p.IsActive && p.Role != LiveSessionParticipation.SpectatorRole)
                    .Select(p => new Seat(
                        p.Id,
                        p.UserId,
                        p.DisplayName,
                        p.User != null ? p.User.DisplayName : null,
                        p.User != null ? p.User.Email : null,
                        p.JoinedAt,
                        p.CurrentRank))
                    .ToList(),
            })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return new GamePlaySummaryDto(
            active is null
                ? null
                : new ActiveSessionDto(
                    active.Id, ((LiveSessionStatus)active.Status).ToString(), active.StartedAt, active.PlayerCount),
            completed is null
                ? null
                : new CompletedSessionDto(
                    completed.Id,
                    completed.CompletedAt,
                    DurationMinutes(completed.StartedAt, completed.CompletedAt),
                    PlayersOf(completed.Seats, completed.TurnOrderJson)));
    }

    /// <summary>I giocatori in ordine di posto, col nome del profilo se hanno un account, e il vincitore segnato.</summary>
    private static List<CompletedSessionPlayerDto> PlayersOf(IReadOnlyList<Seat> seats, string? turnOrderJson)
    {
        var winner = Winner(seats);
        return InSeatOrder(seats, turnOrderJson)
            .Select(seat => new CompletedSessionPlayerDto(
                seat.UserId,
                LiveSessionParticipation.SeatName(seat.ProfileName, seat.Email, seat.SeatLabel),
                seat == winner))
            .ToList();
    }

    private IQueryable<LiveGameSessionEntity> SessionsOfTheGame(GetGamePlaySummaryQuery query)
    {
        var sessions = _db.LiveGameSessions.AsNoTracking();
        if (query.PrivateGameId is { } privateGameId)
            return sessions.Where(s => s.PrivateGameId == privateGameId);

        // Il validatore esige uno dei due: senza, «GameId == null» leggerebbe le partite a nome libero.
        var gameId = query.GameId
            ?? throw new ArgumentException("A catalog game or a private game is required", nameof(query));
        return sessions.Where(s => s.GameId == gameId);
    }

    /// <summary>
    /// Il gioco privato deve essere del chiamante, anche se il chiamante ha giocato una partita su quello di un
    /// altro: la pagina del gioco privato è del suo padrone. <c>GetPrivateGameQuery</c> risponde 403 per il gioco
    /// di un altro utente; qui diventa un 404, come per un gioco che non esiste (lo stesso di
    /// <c>POST /live-sessions</c>).
    /// </summary>
    private async Task EnsureCallerOwnsPrivateGameAsync(
        Guid privateGameId, Guid userId, CancellationToken cancellationToken)
    {
        try
        {
            await _mediator.Send(new GetPrivateGameQuery(privateGameId, userId), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ForbiddenException)
        {
            throw new NotFoundException("PrivateGame", privateGameId.ToString());
        }
    }

    /// <summary>
    /// L'ordine di posto è l'ordine di turno (<c>turn_order_json</c>): la partita lo scrive aggiungendo i giocatori
    /// nell'ordine in cui si siedono. L'ora d'ingresso non basta: con l'avvio atomico siedono tutti nello stesso
    /// istante, e Postgres tiene il microsecondo. Chi manca dall'ordine di turno viene dopo, per ora d'ingresso.
    /// </summary>
    private static IEnumerable<Seat> InSeatOrder(IReadOnlyList<Seat> seats, string? turnOrderJson)
    {
        var turnOrder = string.IsNullOrEmpty(turnOrderJson)
            ? []
            : JsonSerializer.Deserialize<List<Guid>>(turnOrderJson) ?? [];
        var position = turnOrder
            .Select((playerId, index) => (playerId, index))
            .GroupBy(entry => entry.playerId)
            .ToDictionary(group => group.Key, group => group.First().index);

        return seats
            .OrderBy(seat => position.TryGetValue(seat.PlayerId, out var index) ? index : int.MaxValue)
            .ThenBy(seat => seat.JoinedAt)
            .ThenBy(seat => seat.PlayerId);
    }

    /// <summary>
    /// Il vincitore è il solo giocatore al primo posto. Senza punti nessuno ha un posto (<c>CurrentRank</c> 0), e un
    /// pari merito ne mette due al primo: in entrambi i casi non c'è un vincitore da nominare.
    /// </summary>
    private static Seat? Winner(IReadOnlyList<Seat> seats)
    {
        var first = seats.Where(seat => seat.CurrentRank == 1).Take(2).ToList();
        return first.Count == 1 ? first[0] : null;
    }

    /// <summary>La durata come nel riepilogo delle serate: null senza un inizio, o con una fine che non lo segue.</summary>
    private static int? DurationMinutes(DateTime? startedAt, DateTime completedAt) =>
        startedAt is { } start && completedAt > start
            ? (int)Math.Round((completedAt - start).TotalMinutes)
            : null;

    /// <summary>
    /// Un posto: <see cref="ProfileName"/> ed <see cref="Email"/> sono il nome del profilo e l'indirizzo di un account,
    /// null per un ospite.
    /// </summary>
    private sealed record Seat(
        Guid PlayerId,
        Guid? UserId,
        string SeatLabel,
        string? ProfileName,
        string? Email,
        DateTime JoinedAt,
        int CurrentRank);
}
