using System.Globalization;
using System.Runtime.InteropServices;

namespace Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;

/// <summary>
/// #5305: un colore sRGB a 8 bit per canale, il colore dominante di una copertina.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct CoverRgb(byte R, byte G, byte B)
{
    /// <summary>Da <c>#rrggbb</c>; qualunque altra forma è un errore del chiamante.</summary>
    public static CoverRgb FromHex(string hex)
    {
        if (hex is null || hex.Length != 7 || hex[0] != '#')
        {
            throw new ArgumentException($"Expected a colour as #rrggbb, got '{hex}'.", nameof(hex));
        }

        if (!byte.TryParse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)
            || !byte.TryParse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)
            || !byte.TryParse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            throw new ArgumentException($"Expected a colour as #rrggbb, got '{hex}'.", nameof(hex));
        }

        return new CoverRgb(r, g, b);
    }
}
