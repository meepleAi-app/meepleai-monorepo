using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// #5464: per ogni gioco su cui <see cref="UserId"/> ha creato almeno una partita live, quando ha finito l'ultima e
/// se ne ha una non finita: la libreria ci ordina e filtra «Giocati di recente». Le partite sono quelle create
/// dall'utente (<see cref="LiveSessionParticipation.CreatedBy"/>, decisione del 2026-12-13), come per
/// <see cref="GetGamePlaySummaryQuery"/>, di cui ogni riga dice quel che dice «Ultima partita» e «Riprendi».
/// </summary>
internal sealed record GetMyPlayActivityByGameQuery(Guid UserId) : IQuery<IReadOnlyList<GamePlayActivityDto>>;

/// <summary>
/// #5464: l'attività di gioco di un gioco. Esattamente uno fra <see cref="GameId"/> (catalogo) e
/// <see cref="PrivateGameId"/> (gioco privato) è valorizzato: le partite a nome libero non hanno un gioco e non
/// compaiono. <see cref="LastCompletedAt"/> è la fine della partita completata più recente (null se non ce n'è);
/// <see cref="HasUnfinished"/> dice se c'è una partita non finita (<see cref="LiveSessionStatusSets.Unfinished"/>).
/// </summary>
internal sealed record GamePlayActivityDto(
    Guid? GameId,
    Guid? PrivateGameId,
    DateTime? LastCompletedAt,
    bool HasUnfinished);
