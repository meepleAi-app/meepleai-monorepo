namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.Scheduling;

/// <summary>
/// #5476 D5: the key of the user-id pseudonyms in the LLM logs: the ones <see cref="LlmRequestLogPseudonymizationJob"/>
/// writes over <c>llm_request_logs.user_id</c> after seven days, and the <c>user_id</c> of the OpenRouter JSONL file.
/// The function is <c>LogUserIdPseudonym</c>.
/// </summary>
/// <remarks>
/// The key is a secret: <c>Gdpr__LogPseudonymization__Salt</c> in <c>infra/secrets/gdpr.secret</c>, which compose gives to
/// the api container. The class holds no value. In <see cref="LocalEnvironmentNames"/> an empty one means
/// <see cref="DevelopmentSalt"/>; anywhere else <see cref="LlmRequestLogPseudonymizationKeyPolicy"/> refuses the start
/// when it is empty, shorter than <see cref="MinimumSaltLength"/>, or one of the two keys written in the code
/// (<see cref="DevelopmentSalt"/> and <see cref="RetiredSourceSalt"/>). The policy removes the whitespace at the ends
/// first, so <see cref="Salt"/> never carries it.
/// </remarks>
public sealed class LlmRequestLogPseudonymizationOptions
{
    public const string SectionName = "Gdpr:LogPseudonymization";

    /// <summary>The name of the variable that carries the key, in <c>gdpr.secret</c> and in the error that asks for it.</summary>
    public const string VariableName = "Gdpr__LogPseudonymization__Salt";

    /// <summary>Characters. <c>openssl rand -hex 32</c> gives 64.</summary>
    public const int MinimumSaltLength = 32;

    /// <summary>
    /// The key of Development, Testing and CI when none is configured. It is in the repository, so it is no secret:
    /// a server that uses it is refused.
    /// </summary>
    public const string DevelopmentSalt = "meepleai-log-pseudonym-development-key-never-on-a-server";

    /// <summary>The default of this class until #5476: public in the git history, so it is refused like the development key.</summary>
    internal const string RetiredSourceSalt = "meepleai-gdpr-default-salt-change-in-production";

    /// <summary>Where an empty key means <see cref="DevelopmentSalt"/>. Compared case-insensitively.</summary>
    internal static readonly string[] LocalEnvironmentNames = ["Development", "Testing", "CI"];

    /// <summary>
    /// The HMAC key, as the policy leaves it: without the whitespace at the ends, and the development key in a local
    /// environment that configured none. Changing it changes every pseudonym written after the change.
    /// </summary>
    public string Salt { get; set; } = string.Empty;
}
