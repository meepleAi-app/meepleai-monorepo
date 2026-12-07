#pragma warning disable MA0002 // Dictionary without StringComparer
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Api.BoundedContexts.KnowledgeBase.Application.Commands;

/// <summary>
/// Handles confirmation and application of state changes from ledger parsing.
/// Issue #2405 - Ledger Mode state tracking
/// </summary>
internal sealed class ConfirmStateChangeCommandHandler
    : IRequestHandler<ConfirmStateChangeCommand, MediatR.Unit>
{
    private readonly IGameSessionStateRepository _sessionStateRepository;
    private readonly IGameSessionRepository _sessionRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<ConfirmStateChangeCommandHandler> _logger;

    public ConfirmStateChangeCommandHandler(
        IGameSessionStateRepository sessionStateRepository,
        IGameSessionRepository sessionRepository,
        IUnitOfWork unitOfWork,
        ILogger<ConfirmStateChangeCommandHandler> logger)
    {
        _sessionStateRepository = sessionStateRepository;
        _sessionRepository = sessionRepository;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    public async Task<MediatR.Unit> Handle(
        ConfirmStateChangeCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        _logger.LogInformation(
            "Confirming state change for session {SessionId} with {ChangeCount} changes",
            command.SessionId,
            command.StateChanges.Count);

        // #5236: only the session creator confirms changes to its state (403), before it is read.
        await _sessionRepository.EnsureCreatorAsync(command.SessionId, command.UserId, cancellationToken)
            .ConfigureAwait(false);

        // Get current session state
        var sessionState = await _sessionStateRepository
            .GetBySessionIdAsync(command.SessionId, cancellationToken)
            .ConfigureAwait(false);

        if (sessionState == null)
        {
            throw new NotFoundException("GameSessionState", command.SessionId.ToString());
        }

        // Get current state as dictionary
        var currentStateDict = ParseJsonToDictionary(sessionState.CurrentState);

        // Apply state changes.
        // #5254: the request body binds every value as a JsonElement. Normalised the same way as the
        // stored state, a changed "turn" is an int that GetCurrentTurn can read.
        foreach (var (key, value) in command.StateChanges)
        {
            currentStateDict[key] = value is JsonElement element ? ParseJsonValue(element) : value;
            _logger.LogDebug("Applied change: {Key} = {Value}", key, value);
        }

        // Convert back to JsonDocument
        var json = JsonSerializer.Serialize(currentStateDict);
        var newState = JsonDocument.Parse(json);

        // Update session state
        sessionState.UpdateState(newState, command.UserId.ToString());

        // Create snapshot if description provided
        if (!string.IsNullOrWhiteSpace(command.Description))
        {
            var currentTurn = GetCurrentTurn(currentStateDict);
            sessionState.CreateSnapshot(
                turnNumber: currentTurn,
                description: command.Description,
                createdBy: command.UserId.ToString());

            _logger.LogDebug(
                "Created snapshot for turn {Turn}: {Description}",
                currentTurn,
                command.Description);
        }

        // Persist changes with concurrency check.
        // #5254: the state is read AsNoTracking, so without UpdateAsync SaveChanges found nothing to
        // write and the route answered 204 for a change that was never saved.
        try
        {
            await _sessionStateRepository.UpdateAsync(sessionState, cancellationToken).ConfigureAwait(false);
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _logger.LogWarning(ex,
                "Concurrency conflict for session {SessionId}. State was modified by another user.",
                command.SessionId);

            // #3159: propagate the DbUpdateConcurrencyException so the middleware
            // (ApiExceptionHandlerMiddleware.HandleConcurrencyConflictAsync) maps it to HTTP 409 with
            // header X-Warning-Code: concurrent-edit, enabling the FE "reload & retry" prompt.
            // Wrapping it as InvalidOperationException made the middleware return 500.
            throw;
        }

        _logger.LogInformation(
            "State change confirmed for session {SessionId}, new version: {Version}",
            command.SessionId,
            sessionState.Version);

        return MediatR.Unit.Value;
    }

    /// <summary>
    /// Parses JsonDocument to Dictionary
    /// </summary>
    private static Dictionary<string, object?> ParseJsonToDictionary(JsonDocument jsonDoc)
    {
        var dict = new Dictionary<string, object?>();

        if (jsonDoc.RootElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in jsonDoc.RootElement.EnumerateObject())
            {
                dict[property.Name] = ParseJsonValue(property.Value);
            }
        }

        return dict;
    }

    /// <summary>
    /// Parses JsonElement to object
    /// </summary>
    private static object? ParseJsonValue(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            // #5254: the cast matters. `cond ? i : element.GetDouble()` has type double, so every
            // integer came back boxed as a double, GetCurrentTurn never saw an int, and every
            // snapshot landed on turn 1 — the second one was a duplicate.
            JsonValueKind.Number => element.TryGetInt32(out var i) ? (object)i : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null,
            // #5254: objects and arrays stay JSON. GetRawText() turned them into strings, so
            // {"players":[...]} came back as {"players":"[...]"} — harmless while nothing was saved,
            // a corruption of every nested state once the confirm started to persist.
            _ => element.Clone()
        };
    }

    /// <summary>
    /// Gets current turn number from state
    /// </summary>
    private static int GetCurrentTurn(Dictionary<string, object?> state)
    {
        if (state.TryGetValue("turn", out var turnValue) && turnValue is int turn)
        {
            return turn;
        }
        return 1; // Default to turn 1 if not found
    }
}
