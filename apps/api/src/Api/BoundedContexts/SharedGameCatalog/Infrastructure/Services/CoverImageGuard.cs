using ImageMagick;

namespace Api.BoundedContexts.SharedGameCatalog.Infrastructure.Services;

/// <summary>
/// #3495 M1, estratto per #5305: le difese che ogni decodifica di una copertina non fidata deve
/// attraversare prima di allocare i pixel. Le condividono <see cref="WebpVariantGenerator"/> e
/// <see cref="CoverDominantColorExtractor"/>.
/// </summary>
/// <remarks>
/// I <c>ResourceLimits</c> globali di Magick.NET restano volutamente non impostati: valgono per
/// tutto il processo e romperebbero le foto degli utenti (<c>GamebookPhotoStorageService</c>), che
/// decodificano immagini più grandi. Il limite si applica per decodifica, leggendo solo l'intestazione.
/// </remarks>
internal static class CoverImageGuard
{
    /// <summary>Lato massimo della sorgente, controllato sull'intestazione.</summary>
    internal const int MaxSourceDimension = 20_000;

    /// <summary>Pixel massimi della sorgente (64 megapixel), controllati sull'intestazione.</summary>
    internal const long MaxSourcePixels = 64_000_000L;

    /// <summary>
    /// Riconosce il formato dai magic byte, limitandolo a un elenco di formati raster
    /// (PNG/JPEG/GIF/BMP/TIFF/WebP). Restituisce <c>null</c> per tutto il resto (SVG e ogni coder
    /// con delegati: MSL, HTTPS, EPHEMERAL…), che il chiamante deve rifiutare prima di Magick:
    /// chiude la superficie XXE / SSRF / RCE di quei coder.
    /// </summary>
    internal static MagickFormat? DetectRasterFormat(byte[] bytes)
    {
        if (bytes.Length < 12)
        {
            return null;
        }

        // PNG: 89 50 4E 47
        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            return MagickFormat.Png;
        }

        // JPEG: FF D8 FF
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return MagickFormat.Jpeg;
        }

        // GIF: "GIF8"
        if (bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x38)
        {
            return MagickFormat.Gif;
        }

        // BMP: "BM"
        if (bytes[0] == 0x42 && bytes[1] == 0x4D)
        {
            return MagickFormat.Bmp;
        }

        // TIFF: "II*\0" (little-endian) or "MM\0*" (big-endian)
        if ((bytes[0] == 0x49 && bytes[1] == 0x49 && bytes[2] == 0x2A && bytes[3] == 0x00) ||
            (bytes[0] == 0x4D && bytes[1] == 0x4D && bytes[2] == 0x00 && bytes[3] == 0x2A))
        {
            return MagickFormat.Tiff;
        }

        // WebP: "RIFF"????"WEBP"
        if (bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
        {
            return MagickFormat.WebP;
        }

        return null;
    }

    /// <summary>
    /// Vero se le dimensioni lette dall'intestazione stanno nei limiti: difesa dalle bombe di
    /// decompressione, prima di qualunque allocazione dei pixel.
    /// </summary>
    internal static bool IsWithinSourceLimits(uint width, uint height) =>
        width <= MaxSourceDimension
        && height <= MaxSourceDimension
        && (long)width * height <= MaxSourcePixels;
}
