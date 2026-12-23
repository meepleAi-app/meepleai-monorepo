namespace Api.Services.LlmClients;

/// <summary>
/// #5476 D1: the routing preferences that every generation request of this API to OpenRouter carries. <c>zdr</c> limits
/// routing to zero-data-retention endpoints, and <c>data_collection: deny</c> to providers that do not collect user data
/// (openrouter.ai/docs/guides/routing/provider-selection).
/// </summary>
/// <remarks>
/// What the request cannot do on its own (openrouter.ai/docs/guides/features/zdr, read on 2026-12-23):
/// <list type="bullet">
/// <item><c>zdr</c> also admits Safety Retention endpoints, which may keep prompts and answers to detect abuse, unless the
/// account's privacy settings, or a guardrail, say "ZDR only". No request field excludes them: that setting is on the
/// account, outside the repository.</item>
/// <item>The request field is an OR with the account setting. It keeps zero retention on for these requests if the
/// account setting is switched off, and it cannot loosen a stricter account setting.</item>
/// </list>
/// The Python orchestration service calls OpenRouter on its own and does not carry these preferences.
/// </remarks>
internal static class OpenRouterDataPolicy
{
    public static void Apply(IDictionary<string, object> payload) =>
        payload["provider"] = new { zdr = true, data_collection = "deny" };
}
