using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.BoundedContexts.UserNotifications.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Api.BoundedContexts.UserNotifications.Infrastructure.Slack;

/// <summary>
/// <see cref="ISlackTokenRevoker"/> con <c>auth.revoke</c>. #5515: spostato qui da <c>DisconnectSlackCommandHandler</c>,
/// com'era, perché lo usa anche la cancellazione di un account.
/// </summary>
internal sealed class SlackTokenRevoker : ISlackTokenRevoker
{
#pragma warning disable S1075 // URIs should not be hardcoded - Slack API base URL
    private const string SlackAuthRevokeUrl = "https://slack.com/api/auth.revoke";
#pragma warning restore S1075

    /// <summary>Il client HTTP con nome che la revoca usa.</summary>
    internal const string HttpClientName = "SlackOAuth";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SlackNotificationConfiguration _config;
    private readonly ILogger<SlackTokenRevoker> _logger;

    public SlackTokenRevoker(
        IHttpClientFactory httpClientFactory,
        IOptions<SlackNotificationConfiguration> config,
        ILogger<SlackTokenRevoker> logger)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        _httpClientFactory = httpClientFactory;
        ArgumentNullException.ThrowIfNull(config);
        _config = config.Value;
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public async Task RevokeAsync(string botAccessToken, CancellationToken cancellationToken)
    {
        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            var content = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["token"] = botAccessToken,
                ["client_id"] = _config.ClientId,
                ["client_secret"] = _config.ClientSecret
            });

            await client.PostAsync(SlackAuthRevokeUrl, content, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // best-effort: see ISlackTokenRevoker
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogWarning(ex, "Best-effort Slack token revocation failed");
        }
    }
}
