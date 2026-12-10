using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Services;

/// <summary>
/// #5305: le chiavi delle copertine di un gioco del catalogo che servono a sapere quale copertina mostra
/// la sua card. Una proiezione leggera di <c>shared_games</c> e della sua assegnazione per
/// <c>CoverContext.Card</c>, senza caricare l'entità.
/// </summary>
internal sealed record CardCoverKeys(
    string? PdfCoverR2Key,
    string? BggCoverR2Key,
    string? WikidataCoverR2Key,
    string? ManualCoverR2Key,
    CoverAssignmentSource? CardAssignmentSource,
    string? CardCropR2Key);
