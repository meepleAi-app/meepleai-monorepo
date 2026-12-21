using Api.BoundedContexts.SessionTracking.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;

namespace Api.BoundedContexts.SessionTracking.Application.Commands;

/// <summary>Handles <see cref="LinkGuestParticipantCommand"/> (#5368).</summary>
public class LinkGuestParticipantCommandHandler : IRequestHandler<LinkGuestParticipantCommand, bool>
{
    private readonly ISessionRepository _sessionRepository;
    private readonly IUnitOfWork _unitOfWork;

    public LinkGuestParticipantCommandHandler(ISessionRepository sessionRepository, IUnitOfWork unitOfWork)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    }

    public async Task<bool> Handle(LinkGuestParticipantCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var session = await _sessionRepository.GetByIdAsync(request.SessionId, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException($"Session {request.SessionId} not found");

        // Same guard as AddParticipantCommandHandler: the caller acts for the session's owner.
        if (session.UserId != request.RequestedBy &&
            !session.Participants.Any(p => p.UserId == request.RequestedBy))
        {
            throw new ForbiddenException(
                $"User {request.RequestedBy} is not authorized to link participants of session {request.SessionId}.");
        }

        if (!session.LinkGuestParticipant(request.GuestDisplayName, request.UserId, request.DisplayName))
            return false;

        await _sessionRepository.UpdateAsync(session, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}
