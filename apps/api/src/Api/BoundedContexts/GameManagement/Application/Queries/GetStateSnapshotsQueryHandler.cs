using Api.BoundedContexts.GameManagement.Application.Mappers;
using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Handles query to get all snapshots for a game session state.
/// Issue #2403: GameSessionState Entity (list snapshots for history)
/// </summary>
internal class GetStateSnapshotsQueryHandler : IQueryHandler<GetStateSnapshotsQuery, List<GameStateSnapshotDto>?>
{
    private readonly IGameSessionStateRepository _stateRepository;
    private readonly IGameSessionRepository _sessionRepository;

    public GetStateSnapshotsQueryHandler(
        IGameSessionStateRepository stateRepository,
        IGameSessionRepository sessionRepository)
    {
        _stateRepository = stateRepository ?? throw new ArgumentNullException(nameof(stateRepository));
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
    }

    public async Task<List<GameStateSnapshotDto>?> Handle(GetStateSnapshotsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // #5236: not found for this caller, like an unknown session.
        if (!await _sessionRepository.IsCreatorAsync(query.GameSessionId, query.RequesterId, cancellationToken)
                .ConfigureAwait(false))
        {
            return null;
        }

        var state = await _stateRepository.GetBySessionIdAsync(query.GameSessionId, cancellationToken)
            .ConfigureAwait(false);

        return state?.Snapshots.Select(s => s.ToDto()).ToList();
    }
}
