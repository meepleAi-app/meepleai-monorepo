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
/// <see cref="Status"/> è il nome dello stato (<c>LiveSessionStatus</c>).
/// </summary>
internal record ActiveSessionDto(
    Guid Id,
    string Status,
    DateTime? StartedAt
);

/// <summary>
/// #5315: una partita completata. <see cref="PlayerNames"/> sono i giocatori in ordine di posto, senza chi
/// guardava; <see cref="WinnerName"/> è il solo giocatore al primo posto, null se nessuno ha punti o se il primo
/// posto è condiviso. <see cref="DurationMinutes"/> è null per una partita senza ora d'inizio.
/// </summary>
internal record CompletedSessionDto(
    Guid Id,
    DateTime CompletedAt,
    int? DurationMinutes,
    IReadOnlyList<string> PlayerNames,
    string? WinnerName
);
