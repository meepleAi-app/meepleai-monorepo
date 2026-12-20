using System.Security.Cryptography;
using Api.Infrastructure.Seeders.Catalog.BggCoverPackage;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Infrastructure.Seeders.Catalog.BggCoverPackage;

/// <summary>
/// #5452: la lettura del pacchetto delle copertine BGG che sta fuori dal repository. Il manifest è un
/// CSV scritto a mano o da uno script: ogni riga sbagliata va detta, e nessuna riga deve poter indicare
/// un file fuori dalla cartella del pacchetto.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5452")]
public sealed class BggCoverPackageReaderTests : IDisposable
{
    private const string Header = "bgg_id,shared_game_id,title,key,bytes,sha256";
    private const string GameId = "27ad8e66-1f03-0c33-7796-b7a8c6772599";
    private static readonly string Sha = new('a', 64);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bgg-pkg-reader-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void AValidRow_GivesAnEntry_WithTheKeyAndTheExtension()
    {
        var manifest = BggCoverPackageReader.Parse(
            [Header, $"13,{GameId},Catan,bgg-covers/13/cover.png,380147,{Sha.ToUpperInvariant()}"]);

        manifest.Problems.Should().BeEmpty();
        manifest.Entries.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            BggId = 13,
            Key = "bgg-covers/13/cover.png",
            Extension = ".png",
            Bytes = 380147L,
            Sha256 = Sha,
        }, "lo sha256 si confronta in minuscolo");
    }

    [Fact]
    public void ATitleWithCommas_DoesNotShiftTheFields()
    {
        var manifest = BggCoverPackageReader.Parse(
            [Header, $"74,{GameId},Apples, Oranges, and Pears,bgg-covers/74/cover.jpg,55005,{Sha}"]);

        manifest.Problems.Should().BeEmpty();
        manifest.Entries.Should().ContainSingle().Which.Key.Should().Be("bgg-covers/74/cover.jpg");
    }

    [Fact]
    public void BlankLinesAndWindowsLineEndings_AreTolerated()
    {
        var manifest = BggCoverPackageReader.Parse(
            [Header + "\r", $"13,{GameId},Catan,bgg-covers/13/cover.png,10,{Sha}\r", "", "   "]);

        manifest.Problems.Should().BeEmpty();
        manifest.Entries.Should().ContainSingle();
    }

    [Fact]
    public void AnUnexpectedHeader_GivesNoEntries_AndSaysWhy()
    {
        var manifest = BggCoverPackageReader.Parse(
            ["bgg_id,key", $"13,{GameId},Catan,bgg-covers/13/cover.png,10,{Sha}"]);

        manifest.Entries.Should().BeEmpty();
        manifest.Problems.Should().ContainSingle().Which.Should().Contain("header");
    }

    [Theory]
    [InlineData("13,x,Catan,bgg-covers/13/cover.png,10", "line 2")]                      // campi mancanti
    [InlineData("abc,x,Catan,bgg-covers/13/cover.png,10,SHA", "line 2")]                 // bgg_id non numerico
    [InlineData("0,x,Catan,bgg-covers/0/cover.png,10,SHA", "line 2")]                    // bgg_id non positivo
    [InlineData("13,x,Catan,bgg-covers/13/cover.png,0,SHA", "line 2")]                   // dimensione nulla
    [InlineData("13,x,Catan,bgg-covers/13/cover.png,20000000,SHA", "line 2")]            // oltre il tetto
    [InlineData("13,x,Catan,bgg-covers/13/cover.png,10,not-a-sha", "line 2")]            // sha256 malformato
    public void AnInvalidRow_IsReported_WithItsLineNumber(string row, string expected)
    {
        var manifest = BggCoverPackageReader.Parse([Header, row.Replace("SHA", Sha, StringComparison.Ordinal)]);

        manifest.Entries.Should().BeEmpty();
        manifest.Problems.Should().ContainSingle().Which.Should().Contain(expected);
    }

    [Theory]
    [InlineData("13", "bgg-covers/14/cover.png")]           // la chiave di un altro gioco
    [InlineData("13", "bgg-covers/13/../../../secret.png")] // fuori dalla cartella del pacchetto
    [InlineData("13", "bgg-covers/13/cover.bmp")]           // estensione che la pipeline non scrive
    [InlineData("13", "covers/13/cover.png")]               // prefisso di un'altra fonte
    public void AKeyThatIsNotTheCanonicalBggKey_IsRejected(string bggId, string key)
    {
        var manifest = BggCoverPackageReader.Parse([Header, $"{bggId},{GameId},Catan,{key},10,{Sha}"]);

        manifest.Entries.Should().BeEmpty("la chiave deve essere quella che il resolver legge, e nessun'altra");
        manifest.Problems.Should().ContainSingle().Which.Should().Contain("line 2").And.Contain(key);
    }

    [Fact]
    public void ADuplicateBggId_KeepsTheFirstRow_AndReportsTheSecond()
    {
        var manifest = BggCoverPackageReader.Parse(
        [
            Header,
            $"13,{GameId},Catan,bgg-covers/13/cover.png,10,{Sha}",
            $"13,{GameId},Catan,bgg-covers/13/cover.jpg,10,{Sha}",
        ]);

        manifest.Entries.Should().ContainSingle().Which.Extension.Should().Be(".png");
        manifest.Problems.Should().ContainSingle().Which.Should().Contain("line 3").And.Contain("13");
    }

    [Fact]
    public async Task AFileThatMatchesTheManifest_IsReturned()
    {
        var bytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        var entry = WriteFile(13, ".png", bytes);

        var read = await BggCoverPackageReader.ReadVerifiedAsync(_dir, entry, Ct);

        read.Problem.Should().BeNull();
        read.Bytes.Should().Equal(bytes);
    }

    [Fact]
    public async Task AFileWithADifferentHash_IsNotReturned()
    {
        var entry = WriteFile(13, ".png", [1, 2, 3]) with { Sha256 = new string('b', 64) };

        var read = await BggCoverPackageReader.ReadVerifiedAsync(_dir, entry, Ct);

        read.Bytes.Should().BeNull();
        read.Problem.Should().Contain("sha256");
    }

    [Fact]
    public async Task AFileWithADifferentSize_IsNotReturned()
    {
        var entry = WriteFile(13, ".png", [1, 2, 3]) with { Bytes = 4 };

        var read = await BggCoverPackageReader.ReadVerifiedAsync(_dir, entry, Ct);

        read.Bytes.Should().BeNull();
        read.Problem.Should().Contain("size");
    }

    [Fact]
    public async Task AMissingFile_IsNotReturned()
    {
        Directory.CreateDirectory(_dir);
        var entry = new BggCoverPackageEntry(13, "bgg-covers/13/cover.png", ".png", 3, Sha, Line: 2);

        var read = await BggCoverPackageReader.ReadVerifiedAsync(_dir, entry, Ct);

        read.Bytes.Should().BeNull();
        read.Problem.Should().Contain("missing");
    }

    private BggCoverPackageEntry WriteFile(int bggId, string extension, byte[] bytes)
    {
        var key = $"bgg-covers/{bggId}/cover{extension}";
        var path = Path.Combine(_dir, "bgg-covers", bggId.ToString(System.Globalization.CultureInfo.InvariantCulture), "cover" + extension);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        return new BggCoverPackageEntry(bggId, key, extension, bytes.Length, sha, Line: 2);
    }
}
