using System.Text.Json;
using Api.SharedKernel.Domain.Entities;

namespace Api.BoundedContexts.KnowledgeBase.Domain.Entities;

/// <summary>
/// Aggregate root for playground test scenarios.
/// Stores pre-defined and user-created test scenarios for agent testing.
/// Issue #4396: PlaygroundTestScenario Entity + CRUD
/// </summary>
public sealed class PlaygroundTestScenario : AggregateRoot<Guid>
{
    private string _messagesJson = "[]";
    private string _tagsJson = "[]";

    public string Name { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public ScenarioCategory Category { get; private set; }
    public string? ExpectedOutcome { get; private set; }
    public Guid? AgentDefinitionId { get; private set; }
    /// <summary>
    /// The admin who created the scenario. NULL when that account was deleted (#5515): the scenario is shared
    /// admin configuration and stays. A new scenario still requires its author (<see cref="Create"/>).
    /// </summary>
    public Guid? CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public bool IsActive { get; private set; }

    public IReadOnlyList<ScenarioMessage> Messages
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_messagesJson))
                return Array.Empty<ScenarioMessage>();
            return JsonSerializer.Deserialize<List<ScenarioMessage>>(_messagesJson)
                ?? new List<ScenarioMessage>();
        }
    }

    public IReadOnlyList<string> Tags
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_tagsJson))
                return Array.Empty<string>();
            return JsonSerializer.Deserialize<List<string>>(_tagsJson)
                ?? new List<string>();
        }
    }

#pragma warning disable CS8618
    private PlaygroundTestScenario() : base() { }
#pragma warning restore CS8618

    private PlaygroundTestScenario(
        Guid id,
        string name,
        string description,
        ScenarioCategory category,
        List<ScenarioMessage> messages,
        Guid createdBy,
        string? expectedOutcome,
        Guid? agentDefinitionId,
        List<string>? tags) : base(id)
    {
        Name = name.Trim();
        Description = description.Trim();
        Category = category;
        _messagesJson = JsonSerializer.Serialize(messages);
        CreatedBy = createdBy;
        ExpectedOutcome = expectedOutcome?.Trim();
        AgentDefinitionId = agentDefinitionId;
        _tagsJson = JsonSerializer.Serialize(tags ?? new List<string>());
        CreatedAt = DateTime.UtcNow;
        IsActive = true;
    }

    public static PlaygroundTestScenario Create(
        string name,
        string description,
        ScenarioCategory category,
        List<ScenarioMessage> messages,
        Guid createdBy,
        string? expectedOutcome = null,
        Guid? agentDefinitionId = null,
        List<string>? tags = null)
    {
        EnsureContent(name, description, category);
        EnsureTags(tags);
        if (createdBy == Guid.Empty)
            throw new ArgumentException("CreatedBy is required", nameof(createdBy));

        return new PlaygroundTestScenario(
            Guid.NewGuid(), name, description, category,
            CheckedMessages(messages), createdBy, expectedOutcome, agentDefinitionId, tags);
    }

    public void Update(
        string name,
        string description,
        ScenarioCategory category,
        List<ScenarioMessage> messages,
        string? expectedOutcome,
        List<string>? tags)
    {
        // #5387: the same rules as Create. Update checked only the name: an empty message list, a role outside the
        // three, an undefined category or an empty description could be saved by a direct request.
        EnsureContent(name, description, category);
        EnsureTags(tags);
        var checkedMessages = CheckedMessages(messages);

        Name = name.Trim();
        Description = description.Trim();
        Category = category;
        _messagesJson = JsonSerializer.Serialize(checkedMessages);
        ExpectedOutcome = expectedOutcome?.Trim();
        _tagsJson = JsonSerializer.Serialize(tags ?? new List<string>());
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>The roles a scenario message can have, lowercase.</summary>
    public static readonly IReadOnlyList<string> AllowedRoles = ["user", "assistant", "system"];

    private static void EnsureContent(string name, string description, ScenarioCategory category)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Scenario name cannot be empty", nameof(name));
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("Scenario description cannot be empty", nameof(description));
        if (!Enum.IsDefined(category))
            throw new ArgumentException($"Scenario category {(int)category} is not defined", nameof(category));
    }

    /// <summary>#5387: a null tag was stored, and the list that returned it failed the frontend's schema whole.</summary>
    private static void EnsureTags(List<string>? tags)
    {
        if (tags is not null && tags.Exists(t => t is null))
            throw new ArgumentException("A tag cannot be null", nameof(tags));
    }

    /// <summary>
    /// #5387: at least one message, none null, each with one of <see cref="AllowedRoles"/> (stored lowercase) and some
    /// content, and one of them a user message. Rows stored before are not read through here: EF builds them without
    /// this check.
    /// </summary>
    private static List<ScenarioMessage> CheckedMessages(List<ScenarioMessage>? messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count == 0)
            throw new ArgumentException("At least one message is required", nameof(messages));

        var checkedMessages = new List<ScenarioMessage>(messages.Count);
        foreach (var message in messages)
        {
            if (message is null)
                throw new ArgumentException("A scenario message cannot be null", nameof(messages));

            var role = message.Role?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!AllowedRoles.Contains(role, StringComparer.Ordinal))
                throw new ArgumentException("A scenario message role must be user, assistant or system", nameof(messages));
            if (string.IsNullOrWhiteSpace(message.Content))
                throw new ArgumentException("A scenario message cannot be empty", nameof(messages));

            checkedMessages.Add(message with { Role = role });
        }

        if (!checkedMessages.Exists(m => string.Equals(m.Role, "user", StringComparison.Ordinal)))
            throw new ArgumentException("A scenario needs a user message, the one the playground sends when it runs", nameof(messages));

        return checkedMessages;
    }

    public void Deactivate()
    {
        IsActive = false;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Activate()
    {
        IsActive = true;
        UpdatedAt = DateTime.UtcNow;
    }

    public void BindToAgent(Guid agentDefinitionId)
    {
        AgentDefinitionId = agentDefinitionId;
        UpdatedAt = DateTime.UtcNow;
    }

    public void UnbindFromAgent()
    {
        AgentDefinitionId = null;
        UpdatedAt = DateTime.UtcNow;
    }
}

/// <summary>
/// Category of test scenario.
/// </summary>
public enum ScenarioCategory
{
    Greeting = 0,
    RulesQuery = 1,
    Recommendation = 2,
    MultiTurn = 3,
    EdgeCase = 4,
    StressTest = 5,
    RagValidation = 6,
    Custom = 7
}

/// <summary>
/// Value object representing a single message in a test scenario.
/// </summary>
public sealed record ScenarioMessage
{
    public string Role { get; init; } = "user";
    public string Content { get; init; } = string.Empty;
    public int? DelayMs { get; init; }
}
