namespace Api.Services.LlmClients;

/// <summary>
/// #5476 D1: the routing preferences that every generation request to OpenRouter carries. <c>zdr</c> limits routing to
/// endpoints with zero data retention, and <c>data_collection: deny</c> to endpoints that do not keep the data for
/// themselves (openrouter.ai/docs/guides/routing/provider-selection). OpenRouter refuses a request that no endpoint
/// can take under both, instead of sending it to one that would keep the data. The account has zero retention on as
/// well: the request asks anyway, so the guarantee does not rest on a setting outside the repository.
/// </summary>
internal static class OpenRouterDataPolicy
{
    public static void Apply(IDictionary<string, object> payload) =>
        payload["provider"] = new { zdr = true, data_collection = "deny" };
}
