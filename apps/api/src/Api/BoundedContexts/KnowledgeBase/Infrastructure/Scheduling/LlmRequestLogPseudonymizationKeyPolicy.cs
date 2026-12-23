using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.Scheduling;

/// <summary>
/// #5476 D5: what the key of the log pseudonyms may be in each environment.
/// <list type="bullet">
/// <item>Everywhere, the whitespace at the ends of the key is removed first: the CR of a file saved with CRLF, a space
/// after the value. The policy and the HMAC then see the same key, whichever way the file reached the process.</item>
/// <item>In Development, Testing and CI an empty key becomes
/// <see cref="LlmRequestLogPseudonymizationOptions.DevelopmentSalt"/>, so a checkout, a test host and CI run without a
/// secret.</item>
/// <item>Anywhere else, Integration included because it reads the staging data, the key must be set, at least
/// <see cref="LlmRequestLogPseudonymizationOptions.MinimumSaltLength"/> characters long, and not one of the two keys
/// written in the code. Otherwise the options fail validation, and <c>ValidateOnStart</c> turns that into a refused
/// start. Any other value passes, a key copied from a test or an example included: the policy cannot tell it from a
/// secret, so the template and the operations manual ask to generate it.</item>
/// </list>
/// </summary>
/// <param name="environment">
/// <c>null</c> (a container with no host, as in a test) counts as a server, like <c>PublicBaseUrlProvider</c> does.
/// </param>
internal sealed class LlmRequestLogPseudonymizationKeyPolicy(IHostEnvironment? environment)
    : IPostConfigureOptions<LlmRequestLogPseudonymizationOptions>, IValidateOptions<LlmRequestLogPseudonymizationOptions>
{
    private readonly bool _isLocal = environment is not null
        && LlmRequestLogPseudonymizationOptions.LocalEnvironmentNames.Any(environment.IsEnvironment);

    public void PostConfigure(string? name, LlmRequestLogPseudonymizationOptions options)
    {
        options.Salt = string.IsNullOrWhiteSpace(options.Salt) ? string.Empty : options.Salt.Trim();
        if (_isLocal && options.Salt.Length == 0)
        {
            options.Salt = LlmRequestLogPseudonymizationOptions.DevelopmentSalt;
        }
    }

    public ValidateOptionsResult Validate(string? name, LlmRequestLogPseudonymizationOptions options)
    {
        if (_isLocal)
        {
            return ValidateOptionsResult.Success;
        }

        // PostConfigure has already removed the whitespace at the ends. The messages never repeat the value: a startup
        // error ends up in the logs.
        var salt = options.Salt;
        if (string.IsNullOrWhiteSpace(salt))
        {
            return Fail("is not set");
        }

        if (salt.Length < LlmRequestLogPseudonymizationOptions.MinimumSaltLength)
        {
            return Fail($"is shorter than {LlmRequestLogPseudonymizationOptions.MinimumSaltLength} characters, whitespace at the ends not counted");
        }

        if (string.Equals(salt, LlmRequestLogPseudonymizationOptions.DevelopmentSalt, StringComparison.Ordinal)
            || string.Equals(salt, LlmRequestLogPseudonymizationOptions.RetiredSourceSalt, StringComparison.Ordinal))
        {
            return Fail("is one of the two keys written in the code");
        }

        return ValidateOptionsResult.Success;
    }

    private static ValidateOptionsResult Fail(string why) => ValidateOptionsResult.Fail(
        $"{LlmRequestLogPseudonymizationOptions.VariableName} {why}. Outside Development, Testing and CI the key of the " +
        "log pseudonyms must be a secret: write it in infra/secrets/gdpr.secret (infra/secrets/prod/gdpr.secret in " +
        "production), generated with `openssl rand -hex 32`.");
}
