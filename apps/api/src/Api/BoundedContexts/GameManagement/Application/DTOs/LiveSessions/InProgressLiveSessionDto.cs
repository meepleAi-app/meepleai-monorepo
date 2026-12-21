using Api.SharedKernel.Domain.Covers;

namespace Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;

/// <summary>
/// #5464: la partita che l'utente sta giocando, per la barra in cima a ogni pagina («In corso da 45 min · 3
/// giocatori», «In pausa da 2 ore», «Riprendi»). Una partita iniziata e non finita, creata da lui.
/// <see cref="Status"/> è il nome dello stato (<c>InProgress</c> o <c>Paused</c>); <see cref="PausedAt"/> è l'ora in cui
/// è stata messa in pausa, null se si sta giocando; <see cref="PlayerCount"/> sono i giocatori seduti, senza chi guarda
/// e senza chi è stato tolto dalla partita (la regola di <see cref="ActiveSessionDto.PlayerCount"/>).
/// </summary>
internal sealed record InProgressLiveSessionDto(
    Guid Id,
    string Status,
    DateTime StartedAt,
    DateTime? PausedAt,
    int PlayerCount,
    InProgressGameDto Game);

/// <summary>
/// #5464: il gioco della partita in corso, per titolo, tinta e copertina. <see cref="Id"/> è null se la partita non ha
/// un gioco che si possa leggere: è a nome libero, o il gioco è stato cancellato, o è un gioco privato di un altro. Lì
/// <see cref="Title"/> è il nome che la partita porta con sé, la tinta è <see cref="GameTint.Terracotta"/> e
/// <see cref="CoverUrl"/> è null. <see cref="IsPrivate"/> dice se la partita era su un gioco privato. La tinta arriva
/// come nome e il client non calcola niente.
/// </summary>
internal sealed record InProgressGameDto(
    Guid? Id,
    bool IsPrivate,
    string Title,
    GameTint Tint,
    string? CoverUrl);
