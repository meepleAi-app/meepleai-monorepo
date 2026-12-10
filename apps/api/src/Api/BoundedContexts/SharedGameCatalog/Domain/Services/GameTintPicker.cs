using System.Runtime.InteropServices;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.SharedKernel.Domain.Covers;

namespace Api.BoundedContexts.SharedGameCatalog.Domain.Services;

/// <summary>
/// #5305 (tappa 1 di #5297): sceglie la tinta del gioco dal colore dominante della copertina.
/// </summary>
/// <remarks>
/// <para>
/// Le regole, in quest'ordine (spec 2026-12-09, § «Come si sceglie la tinta», e mockup
/// <c>tinte.html</c>):
/// </para>
/// <list type="number">
///   <item>nessuna copertina → Terracotta, la tinta della casa;</item>
///   <item>colore molto chiaro (L* ≥ 85) → Sabbia. Viene prima del grigio: un bianco ha croma nulla;</item>
///   <item>giallo saturo (tono 75°–115°, croma ≥ 50) → Sabbia: nessuna tinta scura lo rende;</item>
///   <item>quasi grigio (croma &lt; 10) → Grafite;</item>
///   <item>altrimenti la tinta scura più vicina per tono LCh.</item>
/// </list>
/// <para>
/// La distanza Lab (ΔE) è stata scartata: manda l'azzurro pastello del mockup su Sabbia, mentre il
/// mockup lo vuole su Notte. I toni di riferimento sono quelli dei fondi delle fasce, gli stessi
/// valori del CSS (<c>design-tokens-canonical.css</c>); un test architetturale li confronta.
/// </para>
/// </remarks>
public static class GameTintPicker
{
    /// <summary>Un colore in CIE LCh(ab): luminosità 0–100, croma, tono in gradi 0–360.</summary>
    [StructLayout(LayoutKind.Auto)]
    public readonly record struct Lch(double L, double C, double H);

    internal const double LightThreshold = 85;
    internal const double GreyChromaThreshold = 10;
    internal const double YellowChromaThreshold = 50;
    internal const double YellowHueFrom = 75;
    internal const double YellowHueTo = 115;

    /// <summary>
    /// I fondi delle fasce delle tinte scure fra cui si sceglie per tono. Sabbia e Grafite si
    /// scelgono per regola, non per tono.
    /// </summary>
    internal static readonly IReadOnlyList<(GameTint Tint, string BandHex)> HueTints =
    [
        (GameTint.Bosco, "#2f5a3f"),
        (GameTint.Notte, "#1f3a5f"),
        (GameTint.Petrolio, "#0f5e63"),
        (GameTint.Bordeaux, "#6b1f2f"),
        (GameTint.Viola, "#4b2a6b"),
        (GameTint.Terracotta, "#9a3f1c"),
    ];

    private static readonly IReadOnlyList<(GameTint Tint, double Hue)> HueReferences =
        HueTints.Select(t => (t.Tint, ToLch(CoverRgb.FromHex(t.BandHex)).H)).ToArray();

    public static GameTint Pick(CoverRgb? dominant)
    {
        if (dominant is not { } rgb)
        {
            return GameTint.Terracotta;
        }

        var lch = ToLch(rgb);

        if (lch.L >= LightThreshold)
        {
            return GameTint.Sabbia;
        }

        if (lch.H >= YellowHueFrom && lch.H <= YellowHueTo && lch.C >= YellowChromaThreshold)
        {
            return GameTint.Sabbia;
        }

        if (lch.C < GreyChromaThreshold)
        {
            return GameTint.Grafite;
        }

        var nearest = GameTint.Terracotta;
        var best = double.MaxValue;
        foreach (var (tint, hue) in HueReferences)
        {
            var distance = HueDistance(hue, lch.H);
            if (distance < best)
            {
                best = distance;
                nearest = tint;
            }
        }

        return nearest;
    }

    /// <summary>
    /// La tinta che si mostra: quella scelta da un admin, altrimenti quella calcolata dalla copertina,
    /// altrimenti (mai calcolata) la tinta della casa.
    /// </summary>
    public static GameTint Effective(GameTint? tintOverride, GameTint? tintAuto) =>
        tintOverride ?? tintAuto ?? GameTint.Terracotta;

    /// <summary>sRGB (D65) → CIE XYZ → CIELAB → LCh(ab).</summary>
    public static Lch ToLch(CoverRgb rgb)
    {
        var r = Linearize(rgb.R / 255.0);
        var g = Linearize(rgb.G / 255.0);
        var b = Linearize(rgb.B / 255.0);

        // Matrice sRGB → XYZ (D65), normalizzata sul bianco di riferimento D65.
        var x = (r * 0.4124564 + g * 0.3575761 + b * 0.1804375) / 0.95047;
        var y = r * 0.2126729 + g * 0.7151522 + b * 0.0721750;
        var z = (r * 0.0193339 + g * 0.1191920 + b * 0.9503041) / 1.08883;

        var fx = LabF(x);
        var fy = LabF(y);
        var fz = LabF(z);

        var l = 116 * fy - 16;
        var a = 500 * (fx - fy);
        var bb = 200 * (fy - fz);

        var c = Math.Sqrt(a * a + bb * bb);
        var h = (Math.Atan2(bb, a) * 180 / Math.PI + 360) % 360;
        return new Lch(l, c, h);
    }

    private static double Linearize(double channel) =>
        channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);

    private static double LabF(double t) =>
        t > 216.0 / 24389.0 ? Math.Cbrt(t) : (24389.0 / 27.0 * t + 16) / 116;

    private static double HueDistance(double a, double b)
    {
        var d = Math.Abs(a - b) % 360;
        return Math.Min(d, 360 - d);
    }
}
