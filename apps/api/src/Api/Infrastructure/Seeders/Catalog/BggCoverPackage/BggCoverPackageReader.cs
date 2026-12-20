using System.Globalization;
using System.Security.Cryptography;
using Api.SharedKernel.Domain.Covers;

namespace Api.Infrastructure.Seeders.Catalog.BggCoverPackage;

/// <summary>Una riga valida di <c>manifest.csv</c>: la copertina di un gioco, con dimensione e sha256 attesi.</summary>
/// <param name="BggId">Il gioco, per BggId: è così che il seed lo trova nel catalogo.</param>
/// <param name="Key">La chiave dell'oggetto, che è anche il percorso del file dentro il pacchetto.</param>
/// <param name="Extension">L'estensione normalizzata, con il punto.</param>
/// <param name="Bytes">La dimensione attesa del file.</param>
/// <param name="Sha256">Lo sha256 atteso, esadecimale minuscolo.</param>
/// <param name="Line">La riga del manifest, per i messaggi.</param>
internal sealed record BggCoverPackageEntry(int BggId, string Key, string Extension, long Bytes, string Sha256, int Line);

/// <summary>Il manifest letto: le righe valide e, per le altre, che cosa non va.</summary>
internal sealed record BggCoverPackageManifest(IReadOnlyList<BggCoverPackageEntry> Entries, IReadOnlyList<string> Problems);

/// <summary>Il contenuto di un file del pacchetto, oppure il motivo per cui non si usa.</summary>
internal sealed record BggCoverPackageFile(byte[]? Bytes, string? Problem);

/// <summary>
/// #5452 — legge il pacchetto locale delle copertine BGG (ADR-059 §7), che sta fuori dal repository:
/// <c>manifest.csv</c> più una cartella <c>bgg-covers/{bggId}/cover{ext}</c>.
/// </summary>
/// <remarks>
/// Una riga vale solo se la sua chiave è esattamente <see cref="CoverKeyBuilder.ForBgg"/> del suo BggId:
/// la chiave che il resolver legge, e nessun'altra. Così una riga non può nemmeno indicare un file fuori
/// dalla cartella del pacchetto.
/// </remarks>
internal static class BggCoverPackageReader
{
    public const string ManifestFileName = "manifest.csv";

    /// <summary>Lo stesso tetto del downloader admin che ha prodotto il pacchetto.</summary>
    internal const long MaxCoverBytes = 10L * 1024 * 1024;

    private const string ExpectedHeader = "bgg_id,shared_game_id,title,key,bytes,sha256";
    private const int FieldCount = 6;

    /// <summary>
    /// Legge le righe del manifest. Il titolo può contenere virgole e non serve, quindi i campi si leggono
    /// dai due estremi: <c>bgg_id</c> dall'inizio, <c>key</c>, <c>bytes</c> e <c>sha256</c> dalla fine.
    /// <c>shared_game_id</c> si ignora: gli id cambiano fra un database e l'altro, il BggId no.
    /// </summary>
    public static BggCoverPackageManifest Parse(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var entries = new List<BggCoverPackageEntry>();
        var problems = new List<string>();
        var seen = new HashSet<int>();
        var headerSeen = false;
        var lineNumber = 0;

        foreach (var raw in lines)
        {
            lineNumber++;
            var line = raw.Trim();
            if (line.Length == 0)
                continue;

            if (!headerSeen)
            {
                if (!string.Equals(line, ExpectedHeader, StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"line {lineNumber}: unexpected header '{line}', expected '{ExpectedHeader}'");
                    return new BggCoverPackageManifest(entries, problems);
                }

                headerSeen = true;
                continue;
            }

            var entry = ParseRow(line, lineNumber, out var problem);
            if (entry is null)
            {
                problems.Add(problem!);
            }
            else if (!seen.Add(entry.BggId))
            {
                problems.Add($"line {lineNumber}: bgg_id {entry.BggId} is already listed, row ignored");
            }
            else
            {
                entries.Add(entry);
            }
        }

        if (!headerSeen)
            problems.Add($"the manifest has no header, expected '{ExpectedHeader}'");

        return new BggCoverPackageManifest(entries, problems);
    }

    /// <summary>
    /// Legge il file di una riga e lo restituisce solo se dimensione e sha256 coincidono con il manifest.
    /// </summary>
    public static async Task<BggCoverPackageFile> ReadVerifiedAsync(
        string packageDirectory,
        BggCoverPackageEntry entry,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentNullException.ThrowIfNull(entry);

        var path = Path.Combine(packageDirectory, entry.Key.Replace('/', Path.DirectorySeparatorChar));
        var info = new FileInfo(path);
        if (!info.Exists)
            return new BggCoverPackageFile(null, $"file missing: {path}");

        if (info.Length != entry.Bytes)
            return new BggCoverPackageFile(null, $"size {info.Length} differs from the manifest ({entry.Bytes})");

        var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(sha256, entry.Sha256, StringComparison.Ordinal))
            return new BggCoverPackageFile(null, $"sha256 {sha256} differs from the manifest ({entry.Sha256})");

        return new BggCoverPackageFile(bytes, null);
    }

    private static BggCoverPackageEntry? ParseRow(string line, int lineNumber, out string? problem)
    {
        var fields = line.Split(',');
        if (fields.Length < FieldCount)
            return Fail($"line {lineNumber}: expected {FieldCount} fields, found {fields.Length}", out problem);

        var bggIdText = fields[0].Trim();
        if (!int.TryParse(bggIdText, NumberStyles.None, CultureInfo.InvariantCulture, out var bggId) || bggId <= 0)
            return Fail($"line {lineNumber}: bgg_id '{bggIdText}' is not a positive integer", out problem);

        var key = fields[^3].Trim();
        var bytesText = fields[^2].Trim();
        var sha256 = fields[^1].Trim().ToLowerInvariant();

        if (!long.TryParse(bytesText, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes)
            || bytes <= 0
            || bytes > MaxCoverBytes)
        {
            return Fail($"line {lineNumber}: bytes '{bytesText}' is not between 1 and {MaxCoverBytes}", out problem);
        }

        if (sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigit))
            return Fail($"line {lineNumber}: sha256 '{fields[^1].Trim()}' is not 64 hexadecimal digits", out problem);

        var extension = Path.GetExtension(key);
        var canonical = CoverKeyBuilder.ForBgg(bggId, extension).DbKey;
        if (!string.Equals(key, canonical, StringComparison.Ordinal))
        {
            return Fail(
                $"line {lineNumber}: key '{key}' is not the BGG cover key of bgg_id {bggId} ('{canonical}')",
                out problem);
        }

        problem = null;
        return new BggCoverPackageEntry(
            bggId, key, CoverKeyBuilder.NormalizeBggExtension(extension), bytes, sha256, lineNumber);
    }

    private static BggCoverPackageEntry? Fail(string message, out string? problem)
    {
        problem = message;
        return null;
    }
}
