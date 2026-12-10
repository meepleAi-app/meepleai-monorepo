using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using ImageMagick;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.SharedGameCatalog.Infrastructure.Services;

/// <summary>
/// #5305 (tappa 1 di #5297): <see cref="ICoverDominantColorExtractor"/> con Magick.NET. Riduce la
/// copertina a 64×64, la quantizza a pochi colori e prende il più frequente fra i pixel opachi.
/// </summary>
/// <remarks>
/// La copertina è un'immagine non fidata: passa da <see cref="CoverImageGuard"/> (formato raster
/// riconosciuto dai magic byte, dimensioni lette dall'intestazione) prima di qualunque decodifica, e
/// il formato riconosciuto è fissato anche per la decodifica, come in <see cref="WebpVariantGenerator"/>.
/// Ogni errore dell'immagine diventa <c>null</c> («nessun colore»): chi chiama ne fa Terracotta.
/// </remarks>
internal sealed class CoverDominantColorExtractor : ICoverDominantColorExtractor
{
    /// <summary>Lato della miniatura su cui si conta: basta per il colore, costa poco.</summary>
    private const uint SampleSide = 64;

    /// <summary>Colori dopo la quantizzazione: pochi gruppi, così il «più frequente» è un'area, non un pixel.</summary>
    private const uint QuantizedColors = 8;

    /// <summary>Un pixel con alfa sotto la metà non conta: lo sfondo trasparente non è il colore della copertina.</summary>
    private const byte MinOpaqueAlpha = 128;

    private readonly ILogger<CoverDominantColorExtractor> _logger;

    public CoverDominantColorExtractor(ILogger<CoverDominantColorExtractor> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<CoverRgb?> ExtractAsync(byte[] image, CancellationToken ct)
    {
        if (image is null || image.Length == 0)
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();

        var format = CoverImageGuard.DetectRasterFormat(image);
        if (format is null)
        {
            _logger.LogInformation(
                "Cover tint: unsupported or non-raster image ({Bytes} bytes), no colour.",
                image.Length);
            return null;
        }

        var readSettings = new MagickReadSettings { Format = format.Value };

        try
        {
            var info = new MagickImageInfo(image, readSettings);
            if (!CoverImageGuard.IsWithinSourceLimits(info.Width, info.Height))
            {
                _logger.LogInformation(
                    "Cover tint: image over the size limit ({Width}x{Height}), no colour.",
                    info.Width, info.Height);
                return null;
            }

            return await Task.Run(() => Dominant(image, readSettings), ct).ConfigureAwait(false);
        }
        catch (MagickException ex)
        {
            _logger.LogInformation(ex,
                "Cover tint: image could not be decoded ({Bytes} bytes), no colour.",
                image.Length);
            return null;
        }
    }

    private static CoverRgb? Dominant(byte[] image, MagickReadSettings readSettings)
    {
        using var magick = new MagickImage(image, readSettings);
        magick.Resize(SampleSide, SampleSide);
        magick.Quantize(new QuantizeSettings
        {
            Colors = QuantizedColors,
            DitherMethod = DitherMethod.No,
        });

        IMagickColor<byte>? best = null;
        uint bestCount = 0;
        foreach (var (color, count) in magick.Histogram())
        {
            if (color.A < MinOpaqueAlpha || count <= bestCount)
            {
                continue;
            }

            best = color;
            bestCount = count;
        }

        return best is null ? null : new CoverRgb(best.R, best.G, best.B);
    }
}
