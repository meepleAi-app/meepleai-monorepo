using Api.BoundedContexts.Administration.Domain.Entities;
using Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Quartz;

namespace Api.BoundedContexts.Administration.Infrastructure.Scheduling;

/// <summary>
/// Deletes the contact form messages older than <see cref="ContactMessage.RetentionDays"/> days (#5266),
/// as the privacy notice says. Same shape as <c>AuditLogRetentionJob</c>.
/// </summary>
[DisallowConcurrentExecution]
internal sealed class ContactMessageRetentionJob : IJob
{
    private readonly MeepleAiDbContext _db;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ContactMessageRetentionJob> _logger;

    public ContactMessageRetentionJob(
        MeepleAiDbContext db,
        TimeProvider timeProvider,
        ILogger<ContactMessageRetentionJob> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task Execute(IJobExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var cutoff = _timeProvider.GetUtcNow().UtcDateTime.AddDays(-ContactMessage.RetentionDays);

        try
        {
            var expired = await _db.ContactMessages
                .Where(m => m.ReceivedAt < cutoff)
                // Tracked on purpose: the removal below only reaches the database for a tracked entity
                // (the context defaults to NoTracking, PERF-06).
                .AsTracking()
                .ToListAsync(context.CancellationToken)
                .ConfigureAwait(false);

            if (expired.Count > 0)
            {
                _db.ContactMessages.RemoveRange(expired);
                await _db.SaveChangesAsync(context.CancellationToken).ConfigureAwait(false);
            }

            _logger.LogInformation(
                "Contact message retention: DeletedCount={DeletedCount}, Cutoff={Cutoff}", expired.Count, cutoff);
            context.Result = new { Success = true, DeletedCount = expired.Count, Cutoff = cutoff };
        }
#pragma warning disable CA1031 // Background task: errors must not propagate
        catch (Exception ex)
        {
            _logger.LogError(ex, "Contact message retention failed: Cutoff={Cutoff}", cutoff);
            context.Result = new { Success = false, Error = ex.Message };
        }
#pragma warning restore CA1031
    }
}
