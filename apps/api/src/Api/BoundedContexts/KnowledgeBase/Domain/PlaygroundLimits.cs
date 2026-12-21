namespace Api.BoundedContexts.KnowledgeBase.Domain;

/// <summary>
/// #5387 — lengths of the agent playground, in one place: the chat's message and system message, and the messages of a
/// test scenario.
/// </summary>
/// <remarks>
/// The chat route always declared 4000 characters (<c>[MaxLength(4000)]</c>, which nothing enforced) while its validator,
/// which never ran, said 2000. The user chose 4000 on 2026-12-16. A scenario's user message is what the playground sends
/// to the chat when the scenario runs, so it has the chat's limit: a scenario that saves can always run.
/// <para>
/// #5423: the chat's system message replaces the agent's prompt, so it has an agent prompt's limit (the user chose it
/// on 2026-12-20): a prompt copied from an agent and changed can be tried. A scenario's system message, which the
/// playground sends when the scenario runs, keeps the scenario's shorter limit, and always fits.
/// </para>
/// </remarks>
internal static class PlaygroundLimits
{
    /// <summary>The longest message of the playground chat, and of a scenario's user message.</summary>
    public const int ChatMessageMaxLength = 4000;

    /// <summary>The longest system or assistant message of a test scenario.</summary>
    public const int ScenarioMessageMaxLength = 5000;

    /// <summary>The longest prompt of an agent definition, and so of the system message the chat sends in its place.</summary>
    public const int AgentPromptMaxLength = 10000;
}
