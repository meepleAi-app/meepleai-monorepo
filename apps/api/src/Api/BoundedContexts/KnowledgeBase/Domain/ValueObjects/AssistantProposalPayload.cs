#pragma warning disable MA0048 // File name must match type name - the three jsonb documents of a proposal
namespace Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;

/// <summary>Ciò che la proposta scriverebbe. Per <c>AdvanceTurn</c> tutti i campi sono nulli.</summary>
public sealed record AssistantProposalPayload(Guid? PlayerId, string? PlayerName, string? Dimension, int? Round, int? Points);

/// <summary>
/// Lo stato della partita su cui la proposta è nata: il valore della cella per <c>Score</c>, l'indice di
/// turno per <c>AdvanceTurn</c>. Se alla conferma è cambiato, la proposta è superata.
/// </summary>
/// <remarks>
/// #4728: una cella che non esiste vale zero in <c>CellValue</c>, per la verifica e per la scrittura.
/// <c>CellWasEmpty</c> dice se per <c>Score</c> la cella non esisteva: annullare la conferma deve
/// toglierla, non scriverci 0. È nullo per <c>AdvanceTurn</c> e per le proposte salvate prima che esistesse.
/// </remarks>
public sealed record AssistantProposalExpectation(int? CellValue, int? TurnIndex, bool? CellWasEmpty = null);

/// <summary>L'incremento che l'host ha confermato, quando ha corretto quello proposto.</summary>
public sealed record AssistantProposalConfirmation(int Points);
