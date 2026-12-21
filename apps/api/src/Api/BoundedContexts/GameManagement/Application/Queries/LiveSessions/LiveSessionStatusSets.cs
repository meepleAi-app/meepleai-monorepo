using Api.BoundedContexts.GameManagement.Domain.Enums;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// #5464: gli insiemi di stati di <see cref="LiveSessionStatus"/> con cui le letture proiettate dal database
/// (<c>live_game_sessions.status</c> è un intero) decidono se una partita è «da riprendere». Stanno in un posto solo
/// perché due letture devono dare la stessa risposta: la pagina del gioco («Riprendi», <c>GetGamePlaySummaryQuery</c>)
/// e la libreria («Giocati di recente», <c>GetMyPlayActivityByGameQuery</c>).
/// </summary>
internal static class LiveSessionStatusSets
{
    /// <summary>
    /// Una partita non finita: ogni stato prima di <c>Completed</c>. <c>Setup</c> sta fra <c>Created</c> e
    /// <c>InProgress</c>, ed è anche lui una partita non finita.
    /// </summary>
    public static readonly int[] Unfinished =
    [
        (int)LiveSessionStatus.Created,
        (int)LiveSessionStatus.Setup,
        (int)LiveSessionStatus.InProgress,
        (int)LiveSessionStatus.Paused,
    ];

    /// <summary>Una partita iniziata e non finita: si gioca (<c>InProgress</c>) o è in pausa (<c>Paused</c>).</summary>
    public static readonly int[] Started =
    [
        (int)LiveSessionStatus.InProgress,
        (int)LiveSessionStatus.Paused,
    ];
}
