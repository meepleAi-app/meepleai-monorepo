using Api.BoundedContexts.SessionTracking.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.SessionTracking.Application.Commands;

/// <summary>
/// Handles <see cref="OpenSessionLiveModeCommand"/> (WS1 DEC-1/6). Loads the Session,
/// opens live mode (unless already live — DEC-6 idempotency), and saves. The
/// <c>SessionStartedDomainEvent</c> raised by <c>Session.OpenLiveMode()</c> is
/// collected by <c>ISessionRepository.UpdateAsync</c> and dispatched post-commit
/// (ADR-060), driving the GameNight Published → InProgress promotion.
/// </summary>
internal sealed class OpenSessionLiveModeCommandHandler : ICommandHandler<OpenSessionLiveModeCommand>
{
    private readonly ISessionRepository _sessionRepository;
    private readonly IUnitOfWork _unitOfWork;

    public OpenSessionLiveModeCommandHandler(ISessionRepository sessionRepository, IUnitOfWork unitOfWork)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    }

    public async Task Handle(OpenSessionLiveModeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var session = await _sessionRepository.GetByIdAsync(command.SessionId, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException($"Session {command.SessionId} not found");

        // DEC-6: idempotent — a retry across the multi-SaveChanges use case can reach an
        // already-live session; treat as success, do NOT surface the max-1-live 409.
        if (session.IsLive)
            return;

        session.OpenLiveMode();
        await _sessionRepository.UpdateAsync(session, cancellationToken).ConfigureAwait(false);

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            // #5196: the check above is check-then-act. Two go-lives of the same link can both succeed (the second is
            // handed the first one's live game) and both get here with the session not yet live: the second save
            // loses on xmin. If the session IS live now, a sibling opened it — the same outcome this call wanted, so
            // it is a success, not a conflict for a player whose game is open. Read again from the database: the
            // context does not track by default, so this is not the entity the failed save left modified (#5030).
            var current = await _sessionRepository.GetByIdAsync(command.SessionId, cancellationToken).ConfigureAwait(false);
            if (current is { IsLive: true })
                return;

            throw;
        }
    }
}
