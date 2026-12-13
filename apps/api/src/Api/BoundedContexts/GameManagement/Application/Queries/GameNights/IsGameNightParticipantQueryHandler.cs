using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries.GameNights;

/// <summary>Answers <see cref="IsGameNightParticipantQuery"/> with <see cref="GameNightParticipation"/>.</summary>
internal sealed class IsGameNightParticipantQueryHandler : IQueryHandler<IsGameNightParticipantQuery, bool>
{
    private readonly IGameNightEventRepository _repository;

    public IsGameNightParticipantQueryHandler(IGameNightEventRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    public async Task<bool> Handle(IsGameNightParticipantQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var night = await _repository.GetByIdAsync(query.GameNightId, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException("GameNightEvent", query.GameNightId.ToString());

        return await GameNightParticipation
            .IsParticipantAsync(night, query.UserId, _repository, cancellationToken)
            .ConfigureAwait(false);
    }
}
