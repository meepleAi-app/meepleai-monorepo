using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;

namespace Api.BoundedContexts.SharedGameCatalog.Infrastructure.Services;

/// <summary>
/// #5305: il colore dominante di una copertina, da cui <c>GameTintPicker</c> sceglie la tinta.
/// </summary>
internal interface ICoverDominantColorExtractor
{
    /// <summary>
    /// Il colore più frequente dell'immagine, ignorando i pixel trasparenti. <c>null</c> se i byte
    /// non sono un'immagine raster ammessa, se superano i limiti di <see cref="CoverImageGuard"/>, se
    /// la decodifica fallisce o se l'immagine è tutta trasparente. Non lancia per un'immagine cattiva:
    /// il chiamante la tratta come «nessuna copertina».
    /// </summary>
    Task<CoverRgb?> ExtractAsync(byte[] image, CancellationToken ct);
}
