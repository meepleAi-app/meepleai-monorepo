using System.Globalization;
using System.Text;
using Api.SharedKernel.Domain.Validation;

namespace Api.BoundedContexts.KnowledgeBase.Application.SessionAssistant;

/// <summary>
/// #5386: the house rules as they reach the model, within the same limits as the domain cap
/// (<see cref="HouseRuleLimits"/>). Within the cap they arrive as written; only a memory stored before the cap is cut, in
/// stored order: each rule to its maximum length, and no rule past the count or the total.
/// </summary>
/// <remarks>
/// The rules go into the prompt as a JSON list, and the JSON writer spells an invisible character as <c>\uXXXX</c>: six
/// characters for one that says nothing. So those are dropped, and every white space but the line break becomes a plain
/// space. A line break or a quote costs two characters. A character outside the basic plane (an emoji, a styled letter)
/// is content and stays: the writer spells it as two <c>\uXXXX</c>, twelve characters for the two it counts. So what
/// reaches the model is bounded at six times the limits, not at their value: bounded, where it was not before.
/// </remarks>
internal static class AssistantHouseRules
{
    /// <summary>The rules for the model, and whether any of them was cut or left out.</summary>
    internal sealed record Budgeted(IReadOnlyList<string> Rules, bool Cut);

    public static Budgeted ForModel(IReadOnlyList<string> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var kept = new List<string>(Math.Min(rules.Count, HouseRuleLimits.MaxCount));
        var total = 0;
        var cut = false;
        foreach (var rule in rules)
        {
            var text = Readable(rule ?? string.Empty);
            if (text.Length == 0)
                continue;

            var bounded = HouseRuleLimits.Clamp(text);
            if (kept.Count == HouseRuleLimits.MaxCount || total + bounded.Length > HouseRuleLimits.MaxTotalLength)
            {
                cut = true;
                break;
            }

            cut |= bounded.Length != text.Length;
            kept.Add(bounded);
            total += bounded.Length;
        }

        return new Budgeted(kept, cut);
    }

    private static string Readable(string rule)
    {
        var text = new StringBuilder(rule.Length);
        foreach (var rune in rule.EnumerateRunes())
        {
            if (rune.Value == '\n')
            {
                text.Append('\n');
            }
            else if (Rune.IsWhiteSpace(rune))
            {
                text.Append(' ');
            }
            else if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format
                     or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.Surrogate))
            {
                text.Append(rune.ToString());
            }
        }

        return text.ToString().Trim();
    }
}
