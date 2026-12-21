using System.Text;
using Api.BoundedContexts.SharedGameCatalog.Domain.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.BoundedContexts.SharedGameCatalog.Infrastructure.Services;
using Api.SharedKernel.Domain.Covers;
using Api.Tests.Constants;
using FluentAssertions;
using ImageMagick;
using ImageMagick.Drawing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Infrastructure.Services;

/// <summary>
/// #5305: il colore dominante di una copertina, da cui si sceglie la tinta del gioco. Le immagini
/// sono generate qui, mai lette da un host esterno.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
public class CoverDominantColorExtractorTests
{
    private static CoverDominantColorExtractor CreateSut() =>
        new(NullLogger<CoverDominantColorExtractor>.Instance);

    [Fact]
    public async Task A_solid_cover_gives_its_colour()
    {
        var bytes = Solid("#6fa35b", 200, 300, MagickFormat.Png);

        var rgb = await CreateSut().ExtractAsync(bytes, CancellationToken.None);

        rgb.Should().NotBeNull();
        ShouldBeNear(rgb!.Value, CoverRgb.FromHex("#6fa35b"));
        GameTintPicker.Pick(rgb).Should().Be(GameTint.Bosco);
    }

    [Theory]
    // Una scatola nera con una fascia gialla su un quinto dell'altezza, e la speculare. Le due insieme
    // escludono «il primo colore dell'istogramma»: l'ordine dell'istogramma non dipende da chi è di più.
    [InlineData("#101010", "#f4e400", GameTint.Grafite)]
    [InlineData("#f4e400", "#101010", GameTint.Sabbia)]
    public async Task The_most_frequent_colour_wins(string background, string band, GameTint expected)
    {
        using var image = new MagickImage(new MagickColor(background), 200, 300);
        new Drawables().FillColor(new MagickColor(band)).Rectangle(0, 0, 199, 59).Draw(image);
        var bytes = image.ToByteArray(MagickFormat.Jpeg);

        var rgb = await CreateSut().ExtractAsync(bytes, CancellationToken.None);

        rgb.Should().NotBeNull();
        GameTintPicker.Pick(rgb).Should().Be(expected);
    }

    [Fact]
    public async Task Transparent_pixels_are_not_a_colour()
    {
        // Sfondo trasparente su due terzi, un rosso pieno sul resto: il colore è il rosso.
        using var image = new MagickImage(MagickColors.Transparent, 200, 300);
        new Drawables().FillColor(new MagickColor("#c0182a")).Rectangle(0, 0, 199, 99).Draw(image);
        var bytes = image.ToByteArray(MagickFormat.Png);

        var rgb = await CreateSut().ExtractAsync(bytes, CancellationToken.None);

        rgb.Should().NotBeNull();
        ShouldBeNear(rgb!.Value, CoverRgb.FromHex("#c0182a"));
    }

    [Fact]
    public async Task A_fully_transparent_image_has_no_colour()
    {
        using var image = new MagickImage(MagickColors.Transparent, 64, 64);
        var bytes = image.ToByteArray(MagickFormat.Png);

        var rgb = await CreateSut().ExtractAsync(bytes, CancellationToken.None);

        rgb.Should().BeNull();
    }

    [Theory]
    [InlineData("%PDF-1.7\n%âãÏÓ\n1 0 obj\n<< >>\nendobj\n")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"><rect width=\"10\" height=\"10\" fill=\"red\"/></svg>")]
    [InlineData("tiny")]
    public async Task Anything_that_is_not_a_raster_image_has_no_colour(string content)
    {
        var rgb = await CreateSut().ExtractAsync(Encoding.UTF8.GetBytes(content), CancellationToken.None);

        rgb.Should().BeNull();
    }

    [Fact]
    public async Task A_truncated_image_has_no_colour()
    {
        var bytes = Solid("#6fa35b", 200, 300, MagickFormat.Png);
        var truncated = bytes.AsSpan(0, 40).ToArray();

        var rgb = await CreateSut().ExtractAsync(truncated, CancellationToken.None);

        rgb.Should().BeNull();
    }

    [Fact]
    public async Task An_image_over_the_dimension_cap_is_not_decoded()
    {
        // 20 001 × 1: oltre il lato massimo del guard condiviso con WebpVariantGenerator.
        var bytes = Solid("#6fa35b", CoverImageGuard.MaxSourceDimension + 1, 1, MagickFormat.Png);

        var rgb = await CreateSut().ExtractAsync(bytes, CancellationToken.None);

        rgb.Should().BeNull();
    }

    private static byte[] Solid(string hex, int width, int height, MagickFormat format)
    {
        using var image = new MagickImage(new MagickColor(hex), (uint)width, (uint)height);
        return image.ToByteArray(format);
    }

    private static void ShouldBeNear(CoverRgb actual, CoverRgb expected)
    {
        Math.Abs(actual.R - expected.R).Should().BeLessThanOrEqualTo(6, "il rosso deve restare vicino");
        Math.Abs(actual.G - expected.G).Should().BeLessThanOrEqualTo(6, "il verde deve restare vicino");
        Math.Abs(actual.B - expected.B).Should().BeLessThanOrEqualTo(6, "il blu deve restare vicino");
    }
}
