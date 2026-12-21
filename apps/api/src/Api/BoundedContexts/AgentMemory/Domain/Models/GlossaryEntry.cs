using Api.BoundedContexts.AgentMemory.Domain.Enums;
using Api.BoundedContexts.AgentMemory.Domain.Exceptions;

namespace Api.BoundedContexts.AgentMemory.Domain.Models;

/// <summary>
/// Represents a game glossary term added to a game's memory.
/// </summary>
internal sealed class GlossaryEntry
{
    private GlossaryEntry() { } // Required for JSON deserialization

    public string Term { get; private set; } = string.Empty;
    public string Definition { get; private set; } = string.Empty;
    public string Language { get; private set; } = "en";
    public GlossaryEntrySource Source { get; private set; }
    public DateTime AddedAt { get; private set; }

    public static GlossaryEntry Create(
        string term,
        string definition,
        string language,
        GlossaryEntrySource source)
    {
        if (string.IsNullOrWhiteSpace(term))
            throw new ArgumentException("Term cannot be empty.", nameof(term));

        if (string.IsNullOrWhiteSpace(definition))
            throw new ArgumentException("Definition cannot be empty.", nameof(definition));

        if (string.IsNullOrWhiteSpace(language))
            throw new ArgumentException("Language cannot be empty.", nameof(language));

        // #5421: measured as stored, after the trim.
        var entry = new GlossaryEntry
        {
            Term = term.Trim(),
            Definition = definition.Trim(),
            Language = language.ToLowerInvariant(),
            Source = source,
            AddedAt = DateTime.UtcNow
        };
        EnsureFits(entry.Term.Length, GameMemoryLimits.MaxTermLength, "A glossary term");
        EnsureFits(entry.Definition.Length, GameMemoryLimits.MaxDefinitionLength, "A glossary definition");
        EnsureFits(entry.Language.Length, GameMemoryLimits.MaxLanguageLength, "The language of a glossary entry");
        return entry;
    }

    private static void EnsureFits(int length, int maxLength, string what)
    {
        if (length > maxLength)
        {
            throw new GameMemoryLimitExceededException($"{what} cannot exceed {maxLength} characters.");
        }
    }

    /// <summary>
    /// Restores from persistence with the original AddedAt timestamp. #5421: checks no limit, so a row stored above
    /// <see cref="GameMemoryLimits"/> still loads.
    /// </summary>
    internal static GlossaryEntry Restore(
        string term,
        string definition,
        string language,
        GlossaryEntrySource source,
        DateTime addedAt)
    {
        return new GlossaryEntry
        {
            Term = term,
            Definition = definition,
            Language = language,
            Source = source,
            AddedAt = addedAt
        };
    }
}
