using Api.BoundedContexts.GameManagement.Application.Mappers;
using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Handles query to get game session state.
/// Issue #2403: GameSessionState Entity
/// </summary>
internal class GetGameStateQueryHandler : IQueryHandler<GetGameStateQuery, GameSessionStateDto?>
{
    private readonly IGameSessionStateRepository _stateRepository;
    private readonly IGameSessionRepository _sessionRepository;

    public GetGameStateQueryHandler(
        IGameSessionStateRepository stateRepository,
        IGameSessionRepository sessionRepository)
    {
        _stateRepository = stateRepository ?? throw new ArgumentNullException(nameof(stateRepository));
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
    }

    public async Task<GameSessionStateDto?> Handle(GetGameStateQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // #5236: someone else's session (or one with no owner) is not found FOR THIS CALLER, and its
        // state is not even read.
        if (!await _sessionRepository.IsCreatorAsync(query.GameSessionId, query.RequesterId, cancellationToken)
                .ConfigureAwait(false))
        {
            return null;
        }

        var state = await _stateRepository.GetBySessionIdAsync(query.GameSessionId, cancellationToken)
            .ConfigureAwait(false);

        return state?.ToDto();
    }
}
