using Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// #5464: la partita che <see cref="UserId"/> sta giocando, per la barra in cima a ogni pagina; null se non ne ha una.
/// Conta una partita <b>iniziata</b> e non finita (<see cref="LiveSessionStatusSets.Started"/>, con un'ora d'inizio)
/// creata da lui (<see cref="LiveSessionParticipation.CreatedBy"/>, decisione del 2026-12-13): <c>Created</c> e
/// <c>Setup</c> non hanno un inizio da mostrare, e restano al «Riprendi» della pagina del gioco.
/// </summary>
internal sealed record GetInProgressLiveSessionQuery(Guid UserId) : IQuery<InProgressLiveSessionDto?>;
