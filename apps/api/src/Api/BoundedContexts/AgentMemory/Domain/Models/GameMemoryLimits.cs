namespace Api.BoundedContexts.AgentMemory.Domain.Models;

/// <summary>
/// #5421 — how many notes and glossary entries a game's memory holds, per owner, and how long each may be. They share the
/// row of the house rules (<c>HouseRuleLimits</c>, #5386), and the live session assistant reads and deserializes the whole
/// row on every turn and every tool call: without a cap, the owner sets what each read costs the server. The domain
/// enforces them (<c>GameMemory</c>, <c>MemoryNote</c>, <c>GlossaryEntry</c>), the validators give the 422 for a single
/// note or entry.
/// </summary>
/// <remarks>
/// Lengths are <see cref="string.Length"/>, UTF-16 code units, as in <c>HouseRuleLimits</c>. The user decided on these
/// values on 2026-12-20. A row stored above them still loads (<c>Restore</c> checks nothing): only new additions are
/// refused.
/// </remarks>
internal static class GameMemoryLimits
{
    /// <summary>The most notes a game's memory holds.</summary>
    public const int MaxNotes = 20;

    /// <summary>The longest single note.</summary>
    public const int MaxNoteLength = 5000;

    /// <summary>The most glossary entries a game's memory holds, all languages together.</summary>
    public const int MaxGlossaryEntries = 100;

    /// <summary>The longest glossary term, as stored (trimmed).</summary>
    public const int MaxTermLength = 200;

    /// <summary>The longest glossary definition, as stored (trimmed).</summary>
    public const int MaxDefinitionLength = 2000;

    /// <summary>
    /// The longest language code. A term already in the glossary is a new entry under another language, so an unbounded
    /// code would also multiply the entries of one term.
    /// </summary>
    public const int MaxLanguageLength = 16;
}
