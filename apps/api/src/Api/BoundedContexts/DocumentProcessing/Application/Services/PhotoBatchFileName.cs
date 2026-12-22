namespace Api.BoundedContexts.DocumentProcessing.Application.Services;

/// <summary>
/// #5515: il nome con cui si salvano le pagine di un lotto di foto, nella cartella del gioco
/// (<c>photo-batches/{gameId}/</c>). Lo scrive <c>UploadPhotoBatchCommandHandler</c> e lo rilegge
/// <c>DeleteDepartingUserPhotoBatchesCommandHandler</c>.
/// </summary>
/// <remarks>
/// Lo storage mette davanti al nome un id che nessuno salva (#5543): per ritrovare i file di un lotto resta solo questo
/// nome. Chi lo cambia lo cambia per entrambi.
/// </remarks>
internal static class PhotoBatchFileName
{
    /// <summary>Il nome della pagina <paramref name="index"/>, contata da 0.</summary>
    public static string Page(Guid batchId, int index) => $"{PagePrefix(batchId)}{index:D3}.jpg";

    /// <summary>L'inizio comune ai nomi di tutte le pagine del lotto.</summary>
    public static string PagePrefix(Guid batchId) => $"photo-batch-{batchId}-page-";
}
