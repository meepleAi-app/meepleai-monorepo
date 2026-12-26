using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.BoundedContexts.UserNotifications.Domain.Repositories;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.UserNotifications.Application.Commands;

/// <summary>
/// Handles <see cref="RevokeDepartingUserSlackTokensCommand"/> (#5515).
/// </summary>
/// <remarks>
/// I token si leggono adesso, perché dopo il commit i collegamenti non ci sono più. La revoca è best-effort come nella
/// disconnessione (<see cref="ISlackTokenRevoker"/>): un errore di Slack si scrive nel log e non tocca la cancellazione,
/// che a quel punto è già avvenuta.
/// </remarks>
internal sealed class RevokeDepartingUserSlackTokensCommandHandler
    : ICommandHandler<RevokeDepartingUserSlackTokensCommand, int>
{
    private readonly ISlackConnectionRepository _connectionRepository;
    private readonly IAfterCommitWork _afterCommit;
    private readonly ILogger<RevokeDepartingUserSlackTokensCommandHandler> _logger;

    public RevokeDepartingUserSlackTokensCommandHandler(
        ISlackConnectionRepository connectionRepository,
        IAfterCommitWork afterCommit,
        ILogger<RevokeDepartingUserSlackTokensCommandHandler> logger)
    {
        _connectionRepository = connectionRepository ?? throw new ArgumentNullException(nameof(connectionRepository));
        _afterCommit = afterCommit ?? throw new ArgumentNullException(nameof(afterCommit));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<int> Handle(RevokeDepartingUserSlackTokensCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = command.UserId;

        var connections = await _connectionRepository
            .GetAllActiveByUserIdAsync(userId, cancellationToken)
            .ConfigureAwait(false);
        var tokens = connections
            .Select(c => c.BotAccessToken)
            .Where(t => !string.IsNullOrEmpty(t))
            .ToList();

        if (tokens.Count == 0)
        {
            return 0;
        }

        await _afterCommit.RunAfterCommitAsync(
            async (services, ct) =>
            {
                var revoker = services.GetRequiredService<ISlackTokenRevoker>();
                foreach (var token in tokens)
                {
                    await revoker.RevokeAsync(token, ct).ConfigureAwait(false);
                }

                _logger.LogInformation(
                    "Account deletion: asked Slack to revoke {Count} bot token(s) of user {UserId}", tokens.Count, userId);
            },
            cancellationToken).ConfigureAwait(false);

        return tokens.Count;
    }
}
