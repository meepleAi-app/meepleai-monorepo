using System.Text.RegularExpressions;
using Api.BoundedContexts.SharedGameCatalog.Domain.Services;
using Api.SharedKernel.Domain.Covers;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// #5305 (tappa 1 di #5297): i colori delle tinte del gioco stanno in un solo posto, il CSS del frontend
/// (<c>apps/web/src/styles/design-tokens-canonical.css</c>, blocchi <c>[data-tint="…"]</c>). Il server
/// sceglie la tinta per tono confrontando il colore della copertina con i fondi delle fasce, quindi ne
/// tiene una copia (<see cref="GameTintPicker.HueTints"/>). Questo test la lega al CSS: un fondo cambiato
/// da una parte sola, o una tinta aggiunta o rinominata solo nell'enum, lo fa fallire con il nome.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Architecture")]
[Trait("Issue", "5305")]
public sealed partial class GameTintCssMirrorTests
{
    private const string CssFile = "apps/web/src/styles/design-tokens-canonical.css";

    [Fact]
    public void The_enum_names_are_the_css_tints()
    {
        var css = ReadCssTints();

        css.Keys.Should().BeEquivalentTo(Enum.GetNames<GameTint>(),
            "ogni tinta dell'enum deve avere il suo blocco [data-tint] nel CSS, e viceversa");
    }

    [Fact]
    public void The_band_colours_used_to_pick_by_hue_are_the_css_ones()
    {
        var css = ReadCssTints();

        GameTintPicker.HueTints.Should().NotBeEmpty();
        foreach (var (tint, bandHex) in GameTintPicker.HueTints)
        {
            css.Should().ContainKey(tint.ToString());
            css[tint.ToString()].Should().BeEquivalentTo(bandHex,
                $"il fondo di {tint} usato per scegliere la tinta deve essere quello del CSS");
        }
    }

    private static Dictionary<string, string> ReadCssTints()
    {
        var path = Path.Combine(LocateRepoRoot(), CssFile.Replace('/', Path.DirectorySeparatorChar));
        var source = File.ReadAllText(path);

        var tints = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match block in TintBlockRegex().Matches(source))
        {
            var background = BackgroundRegex().Match(block.Groups["body"].Value);
            background.Success.Should().BeTrue($"il blocco di {block.Groups["name"].Value} deve dichiarare --tint-bg");
            tints[block.Groups["name"].Value] = background.Groups["hex"].Value.ToLowerInvariant();
        }

        tints.Should().NotBeEmpty($"{CssFile} deve contenere i blocchi [data-tint]");
        return tints;
    }

    /// <summary>Risale fino alla radice riconoscendola dal file CSS, non da <c>.git</c>, che in un worktree è un file.</summary>
    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, CssFile.Replace('/', Path.DirectorySeparatorChar))))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the test binary must live inside the meepleai-monorepo repo");
        return dir!.FullName;
    }

    [GeneratedRegex(@"\[data-tint=[""'](?<name>[A-Za-z]+)[""']\]\s*\{(?<body>[^}]*)\}", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TintBlockRegex();

    [GeneratedRegex(@"--tint-bg\s*:\s*(?<hex>#[0-9a-fA-F]{6})\s*;", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BackgroundRegex();
}
