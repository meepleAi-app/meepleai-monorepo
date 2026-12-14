using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.Channels;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Api.Infrastructure.BackgroundServices;

/// <summary>
/// Background service that consumes <see cref="KbReindexChannel"/> and runs the
/// per-PDF reindex work asynchronously. It mirrored the invitation game-suggestion processor, removed with that
/// feature (#5174).
///
/// Issue #941 / ADR-057.
/// </summary>
internal sealed class KbReindexProcessorService : BackgroundService
{
    /// <summary>
    /// What <c>KbReindexJob.FailureReason</c> carries when the worker itself fails (#4660). The job status is served to
    /// whoever started the re-index, who may be a plain user: the exception goes to the log, not to them.
    /// </summary>
    internal const string WorkerFailureText = "KB reindex failed";

    /// <summary>
    /// What <c>KbReindexJob.FailureReason</c> carries when one PDF fails (#4660). Its id is no one else's to hide: the
    /// job rebuilds a private game's PDFs for its owner, or a catalog game's public ones for the staff (#5332).
    /// </summary>
    internal static string PdfFailureText(Guid pdfId) => $"PDF {pdfId} could not be re-indexed";

    /// <summary>What a job queued or running before this process started carries when it is closed (#5332).</summary>
    internal const string InterruptedFailureText = "KB reindex interrupted by a restart: queue it again";

    /// <summary>
    /// #5332: the waits between the attempts to mark a failed job failed. A job left queued or running holds the one
    /// active reindex of its game until a restart, so one database blip must not leave it so.
    /// </summary>
    internal static readonly IReadOnlyList<TimeSpan> MarkFailedRetryDelays =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)];

    private readonly KbReindexChannel _channel;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<KbReindexProcessorService> _logger;
    private readonly DateTime _startedAt;

    public KbReindexProcessorService(
        KbReindexChannel channel,
        IServiceScopeFactory scopeFactory,
        ILogger<KbReindexProcessorService> logger)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        // Before any request this process can serve: a job created later is this process's own.
        _startedAt = DateTime.UtcNow;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("KbReindexProcessorService started");

        await FailJobsInterruptedByARestartAsync(stoppingToken).ConfigureAwait(false);

        await foreach (var request in _channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
#pragma warning disable CA1031 // BACKGROUND SERVICE: generic catch keeps the loop alive on per-job failures.
            try
            {
                await ProcessJobAsync(request, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(
                    ex,
                    "KbReindex job {JobId} for game {GameId} failed at the worker boundary",
                    request.JobId, request.GameId);
                await TryMarkJobFailedAsync(request.JobId, WorkerFailureText, stoppingToken).ConfigureAwait(false);
            }
#pragma warning restore CA1031
        }

        _logger.LogInformation("KbReindexProcessorService stopped");
    }

    private async Task ProcessJobAsync(KbReindexJobRequest request, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var jobRepository = scope.ServiceProvider.GetRequiredService<IKbReindexJobRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        // Load the job + its PDF list. The job row already exists (created by the
        // POST handler under the same UoW that wrote the channel event).
        var job = await jobRepository.GetByIdAsync(request.JobId, ct).ConfigureAwait(false);
        if (job is null)
        {
            _logger.LogWarning(
                "KbReindex job {JobId} not found in DB — channel/DB divergence; skipping",
                request.JobId);
            return;
        }

        if (job.TotalPdfs == 0)
        {
            // Edge case: enqueued for a game with no indexable PDFs. Mark done immediately.
            job.MarkCompleted();
            await jobRepository.UpdateAsync(job, ct).ConfigureAwait(false);
            await unitOfWork.SaveChangesAsync(ct).ConfigureAwait(false);
            _logger.LogInformation("KbReindex job {JobId} completed (0 PDFs)", request.JobId);
            return;
        }

        job.MarkRunning();
        await jobRepository.UpdateAsync(job, ct).ConfigureAwait(false);
        await unitOfWork.SaveChangesAsync(ct).ConfigureAwait(false);

        // #5332: the PDFs the command counted, and no one else's private upload.
        var pdfIds = await KbReindexScope.Pdfs(db, request.GameId)
            .AsNoTracking()
            .Select(p => p.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        _logger.LogInformation(
            "KbReindex job {JobId}: re-indexing {Count} PDFs for game {GameId}",
            request.JobId, pdfIds.Count, request.GameId);

        foreach (var pdfId in pdfIds)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                // #5162: a scope of its own for every PDF. IndexPdfCommandHandler leaves the text chunks and the
                // embeddings of its PDF tracked: in the job's scope they piled up, and the transaction of every
                // later PDF photographed them all for the rewind of a retry (its cost grows with the tracker) and
                // attached them again on a retry, only for the handler to detach them.
                var pdfScope = _scopeFactory.CreateAsyncScope();
                await using (pdfScope.ConfigureAwait(false))
                {
                    await pdfScope.ServiceProvider.GetRequiredService<IMediator>()
                        .Send(new IndexPdfCommand(pdfId.ToString()), ct)
                        .ConfigureAwait(false);
                }

                job.IncrementProcessed();
                await jobRepository.UpdateAsync(job, ct).ConfigureAwait(false);
                await unitOfWork.SaveChangesAsync(ct).ConfigureAwait(false);
            }
#pragma warning disable CA1031
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(
                    ex,
                    "KbReindex job {JobId}: PDF {PdfId} failed",
                    request.JobId, pdfId);
                // Mark the whole job failed on first PDF error. Per-PDF partial-failure
                // breakdown is deferred per the matured #941 spec.
                job.MarkFailed(PdfFailureText(pdfId));
                await jobRepository.UpdateAsync(job, ct).ConfigureAwait(false);
                await unitOfWork.SaveChangesAsync(ct).ConfigureAwait(false);
                return;
            }
#pragma warning restore CA1031
        }

        job.MarkCompleted();
        await jobRepository.UpdateAsync(job, ct).ConfigureAwait(false);
        await unitOfWork.SaveChangesAsync(ct).ConfigureAwait(false);
        _logger.LogInformation(
            "KbReindex job {JobId} completed ({Count} PDFs)",
            request.JobId, pdfIds.Count);
    }

    /// <summary>
    /// #5332: the work queue lives in memory, so a job still queued or running from a process before this one has no
    /// one left to run it. Kept active it refused every reindex of its game, for good: it is closed as failed. One API
    /// process at a time (ADR-087), so no live job of another process is taken for a lost one.
    /// </summary>
    private async Task FailJobsInterruptedByARestartAsync(CancellationToken ct)
    {
#pragma warning disable CA1031 // BACKGROUND SERVICE: a failed cleanup must not stop the worker.
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var jobRepository = scope.ServiceProvider.GetRequiredService<IKbReindexJobRepository>();
            var interrupted = await jobRepository
                .FailInterruptedAsync(_startedAt, InterruptedFailureText, ct)
                .ConfigureAwait(false);
            if (interrupted == 0) return;
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct).ConfigureAwait(false);
            _logger.LogWarning(
                "KbReindex: closed {Count} job(s) a previous process left queued or running", interrupted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "KbReindex: could not close the jobs a previous process left queued or running");
        }
#pragma warning restore CA1031
    }

    private async Task TryMarkJobFailedAsync(Guid jobId, string reason, CancellationToken ct)
    {
        for (var attempt = 0; attempt <= MarkFailedRetryDelays.Count; attempt++)
        {
            if (attempt > 0)
            {
                try
                {
                    await Task.Delay(MarkFailedRetryDelays[attempt - 1], ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var jobRepository = scope.ServiceProvider.GetRequiredService<IKbReindexJobRepository>();
                var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var job = await jobRepository.GetByIdAsync(jobId, ct).ConfigureAwait(false);
                if (job is null) return;
                if (job.Status is "completed" or "failed") return;
                job.MarkFailed(reason);
                await jobRepository.UpdateAsync(job, ct).ConfigureAwait(false);
                await unitOfWork.SaveChangesAsync(ct).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031
            catch (Exception ex)
            {
                if (attempt < MarkFailedRetryDelays.Count)
                    _logger.LogWarning(ex, "Failed to mark KbReindex job {JobId} as failed; trying again", jobId);
                else
                    _logger.LogError(ex, "Failed to mark KbReindex job {JobId} as failed; a restart closes it", jobId);
            }
#pragma warning restore CA1031
        }
    }
}
