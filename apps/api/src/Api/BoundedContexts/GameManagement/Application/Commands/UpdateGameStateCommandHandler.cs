using Api.BoundedContexts.GameManagement.Application.Commands;
using Api.BoundedContexts.GameManagement.Application.Mappers;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;

namespace Api.BoundedContexts.GameManagement.Application.Commands;

/// <summary>
/// Handles update of game session state.
/// Issue #2403: GameSessionState Entity
/// </summary>
internal class UpdateGameStateCommandHandler : ICommandHandler<UpdateGameStateCommand, GameSessionStateDto>
{
    private readonly IGameSessionStateRepository _stateRepository;
    private readonly IGameSessionRepository _sessionRepository;
    private readonly IUnitOfWork _unitOfWork;

    public UpdateGameStateCommandHandler(
        IGameSessionStateRepository stateRepository,
        IGameSessionRepository sessionRepository,
        IUnitOfWork unitOfWork)
    {
        _stateRepository = stateRepository ?? throw new ArgumentNullException(nameof(stateRepository));
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    }

    public async Task<GameSessionStateDto> Handle(UpdateGameStateCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // #5236: only the session creator changes its state (403), before the state is read.
        await _sessionRepository.EnsureCreatorAsync(command.GameSessionId, command.RequesterId, cancellationToken)
            .ConfigureAwait(false);

        var state = await _stateRepository.GetBySessionIdAsync(command.GameSessionId, cancellationToken)
            .ConfigureAwait(false);

        if (state == null)
            throw new NotFoundException("GameSessionState", command.GameSessionId.ToString());

        // Update state (domain method handles versioning)
        state.UpdateState(command.NewState, command.RequesterId.ToString());

        // Persist
        await _stateRepository.UpdateAsync(state, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return state.ToDto();
    }
}
