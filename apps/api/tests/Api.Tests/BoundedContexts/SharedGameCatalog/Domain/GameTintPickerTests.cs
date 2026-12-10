using Api.BoundedContexts.SharedGameCatalog.Domain.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.SharedKernel.Domain.Covers;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Domain;

/// <summary>
/// #5305 (tappa 1 di #5297): la tinta del gioco dal colore dominante della copertina.
/// I casi con nome vengono dal mockup approvato, `2026-12-09-ui-si-parte-dal-gioco/tinte.html`,
/// e dalla spec («un colore molto chiaro o molto saturo e caldo va su Sabbia; quasi grigio su
/// Grafite; senza copertina, Terracotta»).
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
public class GameTintPickerTests
{
    [Theory]
    [InlineData("#6fa35b", GameTint.Bosco)]      // verde prato
    [InlineData("#f4e400", GameTint.Sabbia)]     // giallo limone: per solo tono andrebbe su Terracotta
    [InlineData("#ff2d95", GameTint.Bordeaux)]   // rosa fluo
    [InlineData("#9cc9e8", GameTint.Notte)]      // azzurro pastello, L=79: chiaro, ma non abbastanza per Sabbia
    [InlineData("#3c3c3c", GameTint.Grafite)]    // scatola nera
    [InlineData("#ffffff", GameTint.Sabbia)]     // bianco: croma nulla, ma la regola del chiaro viene prima
    [InlineData("#000000", GameTint.Grafite)]
    [InlineData("#ff8c00", GameTint.Terracotta)] // arancio saturo: caldo, ma non giallo
    [InlineData("#5fb3b0", GameTint.Petrolio)]   // acqua
    [InlineData("#7a4fb0", GameTint.Viola)]
    [InlineData("#2f6fd0", GameTint.Notte)]
    public void Pick_maps_the_mockup_cases(string hex, GameTint expected)
    {
        GameTintPicker.Pick(CoverRgb.FromHex(hex)).Should().Be(expected);
    }

    [Fact]
    public void Pick_without_a_cover_is_the_house_tint()
    {
        GameTintPicker.Pick(null).Should().Be(GameTint.Terracotta);
    }

    [Fact]
    public void Pick_light_rule_splits_at_L_85()
    {
        // Due grigi neutri: L* 84,2 resta grigio (Grafite), L* 86,3 è «molto chiaro» (Sabbia).
        var below = CoverRgb.FromHex("#d2d2d2");
        var above = CoverRgb.FromHex("#d8d8d8");
        GameTintPicker.ToLch(below).L.Should().BeLessThan(85);
        GameTintPicker.ToLch(above).L.Should().BeGreaterThanOrEqualTo(85);
        GameTintPicker.Pick(below).Should().Be(GameTint.Grafite);
        GameTintPicker.Pick(above).Should().Be(GameTint.Sabbia);
    }

    [Fact]
    public void Pick_grey_rule_splits_at_chroma_10()
    {
        // Due verdi scuri spenti: croma 5,0 (grigio, Grafite) e 12,8 (verde, segue il tono).
        var grey = CoverRgb.FromHex("#4a5552");
        var tinted = CoverRgb.FromHex("#3f5a50");
        GameTintPicker.ToLch(grey).C.Should().BeLessThan(10);
        GameTintPicker.ToLch(tinted).C.Should().BeGreaterThanOrEqualTo(10);
        GameTintPicker.Pick(grey).Should().Be(GameTint.Grafite);
        GameTintPicker.Pick(tinted).Should().Be(GameTint.Bosco);
    }

    [Fact]
    public void Pick_yellow_rule_needs_chroma()
    {
        // Un giallo spento (C 29) segue il tono e va su Bosco; uno saturo (C 80) va su Sabbia.
        var dull = CoverRgb.FromHex("#8a8350");
        GameTintPicker.ToLch(dull).C.Should().BeLessThan(50);
        GameTintPicker.Pick(dull).Should().Be(GameTint.Bosco);
        GameTintPicker.Pick(CoverRgb.FromHex("#e0c000")).Should().Be(GameTint.Sabbia);
    }

    [Fact]
    public void ToLch_matches_reference_values()
    {
        // Valori di riferimento (sRGB D65 → CIELAB): il fondo di Bosco e il bianco.
        var bosco = GameTintPicker.ToLch(CoverRgb.FromHex("#2f5a3f"));
        bosco.L.Should().BeApproximately(34.55, 0.05);
        bosco.C.Should().BeApproximately(24.52, 0.05);
        bosco.H.Should().BeApproximately(153.2, 0.1);

        var white = GameTintPicker.ToLch(CoverRgb.FromHex("#ffffff"));
        white.L.Should().BeApproximately(100.0, 0.1);
        white.C.Should().BeLessThan(0.5);
    }

    [Theory]
    [InlineData("#zzzzzz")]
    [InlineData("2f5a3f")]
    [InlineData("#2f5a3")]
    public void FromHex_rejects_malformed_input(string hex)
    {
        var act = () => CoverRgb.FromHex(hex);
        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(GameTint.Viola, GameTint.Bosco, GameTint.Viola)]   // la scelta dell'admin vince
    [InlineData(null, GameTint.Bosco, GameTint.Bosco)]             // automatica: quella calcolata
    [InlineData(null, null, GameTint.Terracotta)]                  // mai calcolata: la tinta della casa
    public void Effective_is_override_then_auto_then_house(GameTint? chosen, GameTint? computed, GameTint expected)
    {
        GameTintPicker.Effective(chosen, computed).Should().Be(expected);
    }
}
