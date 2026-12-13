using Api.BoundedContexts.KnowledgeBase.Application.Channels;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Persistence;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.KnowledgeBase.Application.Commands;

/// <summary>
/// Handler for <see cref="ReindexGameKbCommand"/>.
///
/// Async implementation (Issue #941 / ADR-057):
///   0. #5332: only who may rebuild the game's KB (<see cref="KbReindexScope.MayReindexAsync"/>): its owner for a
///      private game, the staff for a catalog game. Anyone else gets 403 and nothing is queued.
///   1. Verify at least one indexable PDF exists for the game (early no-op if zero): <see cref="KbReindexScope.Pdfs"/>
///   2. Enforce concurrency invariant: at most one active job per game (#5332; it was per (GameId, UserId))
///   3. Create a <see cref="KbReindexJob"/> row in the DB (queued)
///   4. Write a <see cref="KbReindexJobRequest"/> to <see cref="KbReindexChannel"/>
///   5. Return 202-equivalent <see cref="KbJobResponse"/> with status="queued"
///
/// The actual reindex work happens in <c>KbReindexProcessorService</c>.
/// Callers poll <c>GET /games/{id}/kb/reindex/{jobId}/status</c>.
/// </summary>
internal sealed class ReindexGameKbCommandHandler : ICommandHandler<ReindexGameKbCommand, KbJobResponse>
{
    private readonly MeepleAiDbContext _db;
    private readonly IKbReindexJobRepository _jobRepository;
    private readonly KbReindexChannel _channel;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<ReindexGameKbCommandHandler> _logger;

    public ReindexGameKbCommandHandler(
        MeepleAiDbContext db,
        IKbReindexJobRepository jobRepository,
        KbReindexChannel channel,
        IUnitOfWork unitOfWork,
        ILogger<ReindexGameKbCommandHandler> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _jobRepository = jobRepository ?? throw new ArgumentNullException(nameof(jobRepository));
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<KbJobResponse> Handle(ReindexGameKbCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // #5332: a write, guarded by its own rule. B6 (#3309) used the READ gate of the RAG, which lets in everyone on a
        // game with public RAG and anyone who declares they own the game. A plain 403: RAG_OWNERSHIP_REQUIRED would invite
        // the caller to declare ownership, which is how anyone got in.
        if (!await KbReindexScope.MayReindexAsync(
                _db, command.GameId, command.UserId, command.UserRole, cancellationToken).ConfigureAwait(false))
        {
            throw new AccessDeniedException(
                $"User {command.UserId} may not reindex the knowledge base of game {command.GameId}");
        }

        // 1. Count indexable PDFs: the ones the worker rebuilds, and no one else's private upload (#5332).
        var pdfCount = await KbReindexScope.Pdfs(_db, command.GameId)
            .AsNoTracking()
            .CountAsync(cancellationToken)
            .ConfigureAwait(false);

        if (pdfCount == 0)
        {
            // No work to do — short-circuit with a synthetic completed job.
            var noop = KbReindexJob.Create(command.GameId, command.UserId, totalPdfs: 0);
            noop.MarkCompleted();
            await _jobRepository.AddAsync(noop, cancellationToken).ConfigureAwait(false);
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            _logger.LogInformation(
                "ReindexGameKb: No indexable PDFs for game {GameId} — no-op job {JobId}",
                command.GameId, noop.Id);

            return new KbJobResponse(noop.Id, "completed", 0);
        }

        // 2. Concurrency invariant (#5332): one active job per game, whoever queued it. Per (game, user), N users queued N
        // rebuilds of the same game. The job may be someone else's, whose status route is theirs: no id here.
        var existing = await _jobRepository
            .GetActiveByGameAsync(command.GameId, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            throw new ConflictException("A reindex of this game is already queued or running");
        }

        // 3. Create the job row in `queued` state.
        var job = KbReindexJob.Create(command.GameId, command.UserId, pdfCount);
        await _jobRepository.AddAsync(job, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // 4. Hand off to the background worker. Not with the request's token: the row is committed, and a client gone
        // now (a closed tab, a proxy timeout) left a queued job no one would run, holding the game's one active reindex
        // until a restart (#5332). The channel is unbounded and never completed, so TryWrite takes it.
        if (!_channel.Writer.TryWrite(new KbReindexJobRequest(job.Id, command.GameId, command.UserId)))
        {
            throw new InvalidOperationException($"The reindex queue refused job {job.Id}");
        }

        _logger.LogInformation(
            "ReindexGameKb: Enqueued job {JobId} for game {GameId} ({Count} PDFs, user {UserId})",
            job.Id, command.GameId, pdfCount, command.UserId);

        // 5. Return 202-equivalent.
        return new KbJobResponse(job.Id, "queued", pdfCount);
    }
}
