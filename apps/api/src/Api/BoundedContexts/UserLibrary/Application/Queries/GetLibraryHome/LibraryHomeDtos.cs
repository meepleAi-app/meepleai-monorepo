using Api.SharedKernel.Domain.Covers;

namespace Api.BoundedContexts.UserLibrary.Application.Queries.GetLibraryHome;

/// <summary>#5464: i giochi della libreria del chiamante, nell'ordine in cui il server li legge.</summary>
internal sealed record LibraryHomeDto(IReadOnlyList<LibraryHomeGameDto> Games);

/// <summary>
/// #5464: un gioco della libreria, come lo mostra la home.
/// </summary>
/// <param name="GameId">L'id del gioco: del catalogo o, se <paramref name="IsPrivate"/>, del gioco privato.</param>
/// <param name="IsPrivate">Vero per un gioco privato del chiamante.</param>
/// <param name="Title">Il titolo.</param>
/// <param name="Tint">La tinta: quella effettiva del gioco del catalogo, la tinta della casa per un gioco privato.</param>
/// <param name="CoverUrl">La copertina della card per il chiamante; <c>null</c> se il gioco non ne ha.</param>
/// <param name="MinPlayers">Giocatori minimi.</param>
/// <param name="MaxPlayers">Giocatori massimi.</param>
/// <param name="RulesReady">Il pallino verde: le regole sono pronte, come lo dice la fascia della pagina del gioco.</param>
/// <param name="LastCompletedAt">La fine dell'ultima partita completata; <c>null</c> se non ce n'è.</param>
/// <param name="InProgress">Il chiamante ha una partita non finita su questo gioco.</param>
internal sealed record LibraryHomeGameDto(
    Guid GameId,
    bool IsPrivate,
    string Title,
    GameTint Tint,
    string? CoverUrl,
    int? MinPlayers,
    int? MaxPlayers,
    bool RulesReady,
    DateTime? LastCompletedAt,
    bool InProgress);
