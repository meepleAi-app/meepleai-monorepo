using System.Globalization;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands.ApplyBggPackageCover;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.SharedKernel.Domain.Covers;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Api.Infrastructure.Seeders.Catalog.BggCoverPackage;

/// <summary>
/// #5452 — rimette le copertine BGG del pacchetto locale (ADR-059 §7.6) a ogni avvio dello stack di
/// sviluppo: l'oggetto nel bucket se manca, la chiave sul gioco se è vuota, Card e Hero su <c>Bgg</c> se
/// sono liberi. Legge solo il pacchetto: non contatta BGG.
/// </summary>
/// <remarks>
/// <para>
/// È un livello a sé, non un passo di <see cref="CatalogSeedLayer"/>: <c>make dev-from-snapshot</c> avvia
/// l'API con <c>SKIP_CATALOG_SEED=true</c>, e le copertine mancherebbero proprio dopo un ripristino.
/// </para>
/// <para>
/// Tre lucchetti, perché ADR-059 §7.3 limita queste immagini allo stack locale: il profilo Dev (in
/// Staging e Prod <c>FilterLayers</c> non lo sceglie), l'ambiente <c>Development</c> (per un
/// <c>SEED_PROFILE=Dev</c> impostato per errore), e <see cref="DirectoryVariable"/>, che imposta solo
/// <c>infra/compose.bgg-covers.yml</c>.
/// </para>
/// <para>
/// L'orchestratore non isola i livelli: un'eccezione fermerebbe quelli dopo. Questo cattura tutto tranne
/// la cancellazione, e un gioco che non va non ferma gli altri.
/// </para>
/// </remarks>
internal sealed class BggCoverPackageSeedLayer : ISeedLayer
{
    /// <summary>La cartella del pacchetto vista dal container dell'API.</summary>
    public const string DirectoryVariable = "SEED_BGG_COVERS_DIR";

    private const string Tag = "[BggCoverPackage]";

    public string Name => "BggCoverPackage";

    public SeedProfile MinimumProfile => SeedProfile.Dev;

    public async Task SeedAsync(SeedContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            await SeedPackageAsync(context, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            context.Logger.LogError(ex, "{Tag} seeding the BGG cover package failed — continuing", Tag);
        }
    }

    private static async Task SeedPackageAsync(SeedContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var logger = context.Logger;

        var directory = context.Services.GetService<IConfiguration>()?[DirectoryVariable];
        if (string.IsNullOrWhiteSpace(directory))
        {
            logger.LogInformation("{Tag} {Variable} not set: no BGG cover package, skipping", Tag, DirectoryVariable);
            return;
        }

        var environment = context.Services.GetService<IHostEnvironment>();
        if (environment is null || !environment.IsDevelopment())
        {
            logger.LogWarning(
                "{Tag} the BGG cover package is for the Development environment only (ADR-059 §7.3); " +
                "environment is '{Environment}', skipping",
                Tag, environment?.EnvironmentName ?? "unknown");
            return;
        }

        var manifestPath = Path.Combine(directory, BggCoverPackageReader.ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            logger.LogWarning("{Tag} {Variable} is set but {Manifest} does not exist, skipping",
                Tag, DirectoryVariable, manifestPath);
            return;
        }

        var store = context.Services.GetService<IBggCoverUploadPipeline>();
        if (store is null)
        {
            logger.LogInformation(
                "{Tag} STORAGE_PROVIDER is not s3: there is no bucket for the BGG covers, skipping", Tag);
            return;
        }

        var manifest = BggCoverPackageReader.Parse(
            await File.ReadAllLinesAsync(manifestPath, ct).ConfigureAwait(false));
        foreach (var problem in manifest.Problems)
            logger.LogWarning("{Tag} {Manifest}: {Problem}", Tag, manifestPath, problem);

        // Il filtro di query del catalogo toglie i giochi cancellati; bgg_id è unico fra gli altri.
        var games = await context.DbContext.SharedGames
            .AsNoTracking()
            .Where(g => g.BggId != null)
            .Select(g => new CatalogGame(
                g.Id,
                g.BggId!.Value,
                g.BggCoverR2Key,
                g.CoverAssignments.Select(a => a.Context).ToList()))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var gamesByBggId = games.ToDictionary(g => g.BggId);

        var run = new Run(context, store, directory);
        foreach (var entry in manifest.Entries)
        {
            if (!gamesByBggId.TryGetValue(entry.BggId, out var game))
            {
                run.WithoutGame++;
                continue;
            }

            if (await run.EnsureObjectAsync(entry, ct).ConfigureAwait(false))
                await run.ApplyAsync(game, entry, ct).ConfigureAwait(false);
        }

        if (run.WithoutAdmin > 0)
        {
            logger.LogWarning(
                "{Tag} no system user yet: {Count} games got the object but not the key and assignments",
                Tag, run.WithoutAdmin);
        }

        var packaged = manifest.Entries.Select(e => e.BggId).ToHashSet();
        var uncovered = games.Select(g => g.BggId).Where(id => !packaged.Contains(id)).Order().ToList();
        if (uncovered.Count > 0)
        {
            logger.LogInformation(
                "{Tag} catalog games with a bggId that the package does not cover ({Count}): {BggIds}",
                Tag, uncovered.Count, string.Join(", ", uncovered));
        }

        logger.LogInformation(
            "{Tag} done: {Uploaded} uploaded, {KeysSet} keys set, {Assigned} assignments created, " +
            "{InPlace} already in place, {WithoutGame} package entries without a catalog game, " +
            "{SkippedCount} skipped [{Skipped}]",
            Tag, run.Uploaded, run.KeysSet, run.Assigned, run.InPlace, run.WithoutGame,
            run.Skipped.Count, string.Join(", ", run.Skipped));
    }

    private sealed record CatalogGame(Guid Id, int BggId, string? BggCoverR2Key, List<CoverContext> Contexts);

    /// <summary>Lo stato di un'esecuzione: le dipendenze e i conteggi della riga di riepilogo.</summary>
    private sealed class Run(SeedContext context, IBggCoverUploadPipeline store, string directory)
    {
        public int Uploaded { get; private set; }
        public int KeysSet { get; private set; }
        public int Assigned { get; private set; }
        public int InPlace { get; private set; }
        public int WithoutGame { get; set; }
        public int WithoutAdmin { get; private set; }
        public List<string> Skipped { get; } = [];

        private ILogger Logger => context.Logger;

        /// <summary>
        /// L'oggetto è nel bucket, o ci è appena stato caricato. <see langword="false"/> se il gioco va
        /// saltato: uno storage che non risponde non dice che l'oggetto manca, quindi niente si scrive.
        /// </summary>
        public async Task<bool> EnsureObjectAsync(BggCoverPackageEntry entry, CancellationToken ct)
        {
            bool exists;
            try
            {
                exists = await store.ExistsAsync(entry.BggId, entry.Extension, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Report(entry, "the bucket did not answer", ex);
                return false;
            }

            if (exists)
                return true;

            var file = await BggCoverPackageReader.ReadVerifiedAsync(directory, entry, ct).ConfigureAwait(false);
            if (file.Bytes is null)
                {
                Report(entry, file.Problem ?? "unreadable file", exception: null);
                return false;
            }

            try
            {
                await store.UploadAsync(entry.BggId, file.Bytes, entry.Extension, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Report(entry, "the upload failed", ex);
                return false;
            }

            Uploaded++;
            return true;
        }

        public async Task ApplyAsync(CatalogGame game, BggCoverPackageEntry entry, CancellationToken ct)
        {
            var needsKey = string.IsNullOrWhiteSpace(game.BggCoverR2Key);
            var needsContext = ApplyBggPackageCoverCommand.Contexts.Any(c => !game.Contexts.Contains(c));
            if (!needsKey && !needsContext)
            {
                InPlace++;
                return;
            }

            if (context.SystemUserId == Guid.Empty)
            {
                WithoutAdmin++;
                return;
            }

            try
            {
                var mediator = context.Services.GetRequiredService<IMediator>();
                var result = await mediator
                    .Send(new ApplyBggPackageCoverCommand(game.Id, entry.Key, context.SystemUserId), ct)
                    .ConfigureAwait(false);
                if (result.KeySet)
                    KeysSet++;
                Assigned += result.AssignedContexts.Count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Report(entry, "the catalog write failed", ex);
            }
            finally
            {
                // Lo stesso DbContext serve tutto il livello: un salvataggio fallito lascerebbe nel
                // tracker le modifiche di questo gioco, e il salvataggio del gioco dopo le riproverebbe.
                context.DbContext.ChangeTracker.Clear();
            }
        }

        private void Report(BggCoverPackageEntry entry, string reason, Exception? exception)
        {
            Skipped.Add(entry.BggId.ToString(CultureInfo.InvariantCulture));
            Logger.LogWarning(
                exception,
                "{Tag} bggId {BggId} (manifest line {Line}): {Reason}, nothing written for this game",
                Tag, entry.BggId, entry.Line, reason);
        }
    }
}
