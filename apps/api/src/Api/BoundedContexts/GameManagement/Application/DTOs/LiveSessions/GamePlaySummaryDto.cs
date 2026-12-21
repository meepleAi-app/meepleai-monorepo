namespace Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;

/// <summary>
/// #5315: le partite di un gioco (catalogo o privato) per la pagina del gioco, viste dall'utente: la partita in
/// corso, per «Riprendi», e l'ultima completata, per «Ultima partita». Ciascuna è null se non c'è.
/// </summary>
internal record GamePlaySummaryDto(
    ActiveSessionDto? Active,
    CompletedSessionDto? LastCompleted
);

/// <summary>
/// #5315: una partita non ancora completata (<c>Created</c>, <c>Setup</c>, <c>InProgress</c> o <c>Paused</c>).
/// <see cref="Status"/> è il nome dello stato (<c>LiveSessionStatus</c>); <see cref="PlayerCount"/> sono i giocatori
/// seduti, senza chi guarda e senza chi è stato tolto dalla partita (la regola di
/// <see cref="CompletedSessionDto.Players"/>).
/// </summary>
internal record ActiveSessionDto(
    Guid Id,
    string Status,
    DateTime? StartedAt,
    int PlayerCount
);

/// <summary>
/// #5315: una partita completata. <see cref="Players"/> sono i giocatori in ordine di posto, senza chi guardava e
/// senza chi era stato tolto dalla partita. <see cref="DurationMinutes"/> è null per una partita senza ora d'inizio.
/// </summary>
internal record CompletedSessionDto(
    Guid Id,
    DateTime CompletedAt,
    int? DurationMinutes,
    IReadOnlyList<CompletedSessionPlayerDto> Players
);

/// <summary>
/// #5315: un giocatore di una partita completata. <see cref="UserId"/> è il suo account, null per un ospite: la
/// pagina del gioco dice «Tu» confrontando l'id, non il nome, che due giocatori possono avere uguale.
/// <see cref="DisplayName"/> è, per un account, il nome del suo profilo come lo vedono gli altri giocatori, al più 50
/// caratteri (l'etichetta del posto se il profilo non ne ha uno usabile: vuoto, o con l'indirizzo email dell'account o
/// la forma di un indirizzo); per un ospite l'etichetta del posto.
/// <see cref="IsWinner"/> è vero solo per il solo giocatore al primo posto: nessuno vince se nessuno ha punti o se il
/// primo posto è condiviso.
/// </summary>
internal record CompletedSessionPlayerDto(
    Guid? UserId,
    string DisplayName,
    bool IsWinner
);
