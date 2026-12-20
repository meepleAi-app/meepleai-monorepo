using Api.BoundedContexts.AgentMemory.Domain.Enums;
using Api.BoundedContexts.AgentMemory.Domain.Exceptions;
using Api.BoundedContexts.AgentMemory.Domain.Models;
using Api.BoundedContexts.GameManagement.Domain.Models;
using Api.SharedKernel.Domain.Entities;
using Api.SharedKernel.Domain.Validation;

namespace Api.BoundedContexts.AgentMemory.Domain.Entities;

/// <summary>
/// Aggregate root storing per-game, per-owner memory: house rules, setup checklists, notes, and glossary entries.
/// </summary>
internal sealed class GameMemory : AggregateRoot<Guid>
{
    public Guid GameId { get; private set; }
    public Guid OwnerId { get; private set; }

    private readonly List<HouseRule> _houseRules = new();
    public IReadOnlyList<HouseRule> HouseRules => _houseRules.AsReadOnly();

    public SetupChecklistData? CustomSetup { get; private set; }

    private readonly List<MemoryNote> _notes = new();
    public IReadOnlyList<MemoryNote> Notes => _notes.AsReadOnly();

    private readonly List<GlossaryEntry> _glossaryEntries = new();
    public IReadOnlyList<GlossaryEntry> GlossaryEntries => _glossaryEntries.AsReadOnly();

    public DateTime CreatedAt { get; private set; }

    /// <summary>EF Core constructor.</summary>
    private GameMemory() { }

    public static GameMemory Create(Guid gameId, Guid ownerId)
    {
        if (gameId == Guid.Empty) throw new ArgumentException("GameId cannot be empty.", nameof(gameId));
        if (ownerId == Guid.Empty) throw new ArgumentException("OwnerId cannot be empty.", nameof(ownerId));

        return new GameMemory
        {
            Id = Guid.NewGuid(),
            GameId = gameId,
            OwnerId = ownerId,
            CreatedAt = DateTime.UtcNow
        };
    }

    /// <summary>
    /// Adds a house rule. #5386: within <see cref="HouseRuleLimits"/>, the count and the total, since every rule goes
    /// into the live assistant's prompt.
    /// </summary>
    public void AddHouseRule(string description, HouseRuleSource source)
    {
        var rule = HouseRule.Create(description, source);
        if (_houseRules.Count >= HouseRuleLimits.MaxCount)
        {
            throw new HouseRuleLimitExceededException(
                $"A game's memory cannot hold more than {HouseRuleLimits.MaxCount} house rules.");
        }

        if (TotalLength() + rule.Description.Length > HouseRuleLimits.MaxTotalLength)
        {
            throw new HouseRuleLimitExceededException(
                $"The house rules of a game cannot exceed {HouseRuleLimits.MaxTotalLength} characters in total.");
        }

        _houseRules.Add(rule);
    }

    /// <summary>
    /// Updates the description of an existing house rule (#1464). Throws when the rule is unknown.
    /// </summary>
    /// <remarks>
    /// #5386: the total may not pass <see cref="HouseRuleLimits.MaxTotalLength"/> by growing: an edit that does not grow
    /// it passes the total check, so a memory stored above the cap can be brought back within it. The edited rule must
    /// still fit <see cref="HouseRuleLimits.MaxLength"/>: a rule stored longer than that can only be edited down to it.
    /// </remarks>
    public void UpdateHouseRule(Guid ruleId, string newDescription)
    {
        if (ruleId == Guid.Empty) throw new ArgumentException("RuleId cannot be empty.", nameof(ruleId));
        var rule = _houseRules.FirstOrDefault(r => r.Id == ruleId)
            ?? throw new InvalidOperationException($"House rule {ruleId} not found.");

        var growth = (newDescription?.Length ?? 0) - rule.Description.Length;
        if (growth > 0 && TotalLength() + growth > HouseRuleLimits.MaxTotalLength)
        {
            throw new HouseRuleLimitExceededException(
                $"The house rules of a game cannot exceed {HouseRuleLimits.MaxTotalLength} characters in total.");
        }

        rule.UpdateDescription(newDescription!);
    }

    private int TotalLength() => _houseRules.Sum(r => r.Description.Length);

    /// <summary>
    /// Removes an existing house rule by id (#1464). No-op if the rule is unknown
    /// (idempotent delete); the caller decides whether to map that to a 404 at the endpoint.
    /// Returns true when a rule was actually removed.
    /// </summary>
    public bool RemoveHouseRule(Guid ruleId)
    {
        if (ruleId == Guid.Empty) throw new ArgumentException("RuleId cannot be empty.", nameof(ruleId));
        var rule = _houseRules.FirstOrDefault(r => r.Id == ruleId);
        if (rule is null) return false;
        return _houseRules.Remove(rule);
    }

    public void SetCustomSetup(SetupChecklistData setup)
    {
        CustomSetup = setup ?? throw new ArgumentNullException(nameof(setup));
    }

    /// <summary>
    /// Adds a note. #5421: within <see cref="GameMemoryLimits"/>, since the live assistant reads the whole row on every turn
    /// and every tool call. A memory stored above the cap still loads; it takes no new note.
    /// </summary>
    public void AddNote(string content, Guid? addedByUserId)
    {
        var note = MemoryNote.Create(content, addedByUserId);
        if (_notes.Count >= GameMemoryLimits.MaxNotes)
        {
            throw new GameMemoryLimitExceededException(
                $"A game's memory cannot hold more than {GameMemoryLimits.MaxNotes} notes.");
        }

        _notes.Add(note);
    }

    /// <summary>
    /// Adds a glossary entry for the game. Throws if a term with the same name already exists for the same language.
    /// </summary>
    /// <remarks>
    /// #5421: within <see cref="GameMemoryLimits"/>, every language together. A duplicate is still a duplicate when the
    /// glossary is full: the handler answers it with a 409, which says the term is there already. The entry is compared as
    /// it is stored, trimmed: untrimmed, « Meeple » was a second «Meeple».
    /// </remarks>
    public void AddGlossaryEntry(string term, string definition, string language, GlossaryEntrySource source)
    {
        var entry = GlossaryEntry.Create(term, definition, language, source);
        if (_glossaryEntries.Any(e =>
            string.Equals(e.Term, entry.Term, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(e.Language, entry.Language, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                $"Glossary term '{entry.Term}' already exists for language '{entry.Language}'.");
        }

        if (_glossaryEntries.Count >= GameMemoryLimits.MaxGlossaryEntries)
        {
            throw new GameMemoryLimitExceededException(
                $"A game's memory cannot hold more than {GameMemoryLimits.MaxGlossaryEntries} glossary entries.");
        }

        _glossaryEntries.Add(entry);
    }
}
