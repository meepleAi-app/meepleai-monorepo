using System.Text.Json;
using Api.BoundedContexts.GameManagement.Application.Commands;
using Api.BoundedContexts.GameManagement.Application.Mappers;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Infrastructure;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Commands;

/// <summary>
/// Handles initialization of game session state from template.
/// Issue #2403: GameSessionState Entity
/// </summary>
internal class InitializeGameStateCommandHandler : ICommandHandler<InitializeGameStateCommand, GameSessionStateDto>
{
    private readonly IGameSessionStateRepository _stateRepository;
    private readonly IGameSessionRepository _sessionRepository;
    private readonly MeepleAiDbContext _dbContext;
    private readonly IUnitOfWork _unitOfWork;

    public InitializeGameStateCommandHandler(
        IGameSessionStateRepository stateRepository,
        IGameSessionRepository sessionRepository,
        MeepleAiDbContext dbContext,
        IUnitOfWork unitOfWork)
    {
        _stateRepository = stateRepository ?? throw new ArgumentNullException(nameof(stateRepository));
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    }

    public async Task<GameSessionStateDto> Handle(InitializeGameStateCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // #5236: the session must exist (404) and be the caller's (403): until this fix anyone
        // authenticated could initialize the state of someone else's session.
        await _sessionRepository.EnsureCreatorAsync(command.GameSessionId, command.RequesterId, cancellationToken)
            .ConfigureAwait(false);

        // Validate template exists
        var templateExists = await _dbContext.GameStateTemplates
            .AnyAsync(t => t.Id == command.TemplateId, cancellationToken)
            .ConfigureAwait(false);

        if (!templateExists)
            throw new NotFoundException("GameStateTemplate", command.TemplateId.ToString());

        // Check if state already exists for this session
        var existingState = await _stateRepository.GetBySessionIdAsync(command.GameSessionId, cancellationToken)
            .ConfigureAwait(false);

        if (existingState != null)
            throw new ConflictException($"GameSession {command.GameSessionId} already has state initialized");

        // Get initial state from command or use empty object
        var initialState = command.InitialState ?? JsonDocument.Parse("{}");

        // Create state
        var state = GameSessionState.Create(
            id: Guid.NewGuid(),
            gameSessionId: command.GameSessionId,
            templateId: command.TemplateId,
            initialState: initialState,
            createdBy: command.RequesterId.ToString()
        );

        // Persist
        await _stateRepository.AddAsync(state, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return state.ToDto();
    }
}
