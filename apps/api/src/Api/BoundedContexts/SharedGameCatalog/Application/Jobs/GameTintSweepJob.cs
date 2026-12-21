using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Quartz;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Jobs;

/// <summary>
/// #5305 (tappa 1 di #5297): calcola e ricalcola la tinta dei giochi del catalogo, un lotto a ogni giro.
/// Il lavoro sta in <see cref="IGameTintSweep"/>; qui solo lo scope e il lotto.
/// </summary>
/// <remarks>
/// Idempotente: un gioco già calcolato con le stesse copertine non si rilegge, quindi due esecuzioni
/// sovrapposte su istanze diverse scrivono lo stesso valore. Non serve un lease distribuito;
/// <c>[DisallowConcurrentExecution]</c> basta dentro il processo.
/// </remarks>
[DisallowConcurrentExecution]
public sealed class GameTintSweepJob : IJob
{
    /// <summary>
    /// Giochi per giro. Ogni gioco è una lettura dallo storage e una miniatura 64×64: con un giro ogni
    /// <see cref="IntervalMinutes"/> minuti, il primo passaggio su un catalogo di qualche migliaio di giochi
    /// finisce in qualche ora, e dopo il giro legge solo le chiavi.
    /// </summary>
    public const int BatchSize = 25;

    public const int IntervalMinutes = 2;

    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<GameTintSweepJob> _logger;

    public GameTintSweepJob(IServiceProvider serviceProvider, ILogger<GameTintSweepJob> logger)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task Execute(IJobExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        using var scope = _serviceProvider.CreateScope();
        var sweep = scope.ServiceProvider.GetRequiredService<IGameTintSweep>();
        var updated = await sweep.RunBatchAsync(BatchSize, context.CancellationToken).ConfigureAwait(false);
        _logger.LogDebug("GameTintSweepJob: {Updated} game(s) updated.", updated);
    }
}
