using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.BoundedContexts.UserNotifications.Domain.Repositories;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.UserNotifications.Application.Commands;

/// <summary>
/// Handler for DisconnectSlackCommand.
/// Disconnects the Slack connection, revokes the token (best-effort, <see cref="ISlackTokenRevoker"/>), and saves.
/// </summary>
internal class DisconnectSlackCommandHandler : ICommandHandler<DisconnectSlackCommand, bool>
{
    private readonly ISlackConnectionRepository _connectionRepository;
    private readonly ISlackTokenRevoker _tokenRevoker;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<DisconnectSlackCommandHandler> _logger;

    public DisconnectSlackCommandHandler(
        ISlackConnectionRepository connectionRepository,
        ISlackTokenRevoker tokenRevoker,
        IUnitOfWork unitOfWork,
        ILogger<DisconnectSlackCommandHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(connectionRepository);
        _connectionRepository = connectionRepository;
        ArgumentNullException.ThrowIfNull(tokenRevoker);
        _tokenRevoker = tokenRevoker;
        ArgumentNullException.ThrowIfNull(unitOfWork);
        _unitOfWork = unitOfWork;
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public async Task<bool> Handle(DisconnectSlackCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var connection = await _connectionRepository.GetActiveByUserIdAsync(command.UserId, cancellationToken)
            .ConfigureAwait(false);

        if (connection == null)
        {
            _logger.LogWarning("No active Slack connection found for user {UserId}", command.UserId);
            return false;
        }

        // Best-effort token revocation
        await _tokenRevoker.RevokeAsync(connection.BotAccessToken, cancellationToken).ConfigureAwait(false);

        connection.Disconnect(DateTime.UtcNow);
        await _connectionRepository.UpdateAsync(connection, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Disconnected Slack for user {UserId}", command.UserId);
        return true;
    }
}
