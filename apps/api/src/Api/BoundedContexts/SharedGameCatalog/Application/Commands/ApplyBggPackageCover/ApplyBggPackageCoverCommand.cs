using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Covers;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Commands.ApplyBggPackageCover;

/// <summary>
/// #5452 — registra su un gioco la copertina BGG che il seed di sviluppo ha appena messo nel bucket
/// dal pacchetto locale (ADR-059 §7.6): la chiave, se il gioco non ne ha una, e un'assegnazione
/// <c>Bgg</c> per ognuno dei <see cref="Contexts"/> che non ne ha già una. Non sovrascrive niente.
/// </summary>
/// <param name="GameId">Il gioco del catalogo.</param>
/// <param name="BggCoverKey">La chiave dell'oggetto nel bucket, <c>bgg-covers/{bggId}/cover{ext}</c>.</param>
/// <param name="AdminId">L'utente di sistema che firma le assegnazioni.</param>
internal sealed record ApplyBggPackageCoverCommand(Guid GameId, string BggCoverKey, Guid AdminId)
    : ICommand<ApplyBggPackageCoverResult>
{
    /// <summary>
    /// I contesti che il pacchetto assegna, per decisione dell'owner del 2026-11-05 confermata il
    /// 2026-12-20. Social resta fuori: è l'anteprima condivisa fuori dall'app.
    /// </summary>
    public static IReadOnlyList<CoverContext> Contexts { get; } = [CoverContext.Card, CoverContext.Hero];
}

/// <summary>Che cosa il comando ha scritto: niente, se il gioco era già a posto.</summary>
/// <param name="KeySet">La chiave BGG era vuota ed è stata impostata.</param>
/// <param name="AssignedContexts">I contesti che erano liberi e ora sono assegnati a <c>Bgg</c>.</param>
internal sealed record ApplyBggPackageCoverResult(bool KeySet, IReadOnlyList<CoverContext> AssignedContexts);
