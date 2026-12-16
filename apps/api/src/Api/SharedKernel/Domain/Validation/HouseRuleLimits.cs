namespace Api.SharedKernel.Domain.Validation;

/// <summary>
/// #5386 — how much house-rule text a game's memory holds, per owner. Every rule goes into the prompt of the live session
/// assistant, on every round of a turn, so the total is a cost the owner sets; the count keeps the list readable. The
/// domain enforces them (<c>GameMemory</c>, <c>HouseRule</c>), the validators give the 422 for a single rule, and the
/// assistant's prompt is budgeted with the same numbers, for the rows stored before the cap.
/// </summary>
/// <remarks>
/// Lengths are <see cref="string.Length"/>, UTF-16 code units, as in <see cref="PlayerNameLimit"/>. The user decided on
/// these values on 2026-12-16.
/// </remarks>
internal static class HouseRuleLimits
{
    /// <summary>The longest single rule.</summary>
    public const int MaxLength = 2000;

    /// <summary>The most rules a game's memory holds.</summary>
    public const int MaxCount = 20;

    /// <summary>The most characters all the rules of a game's memory hold together.</summary>
    public const int MaxTotalLength = 6000;

    /// <summary>
    /// <paramref name="text"/> cut to <paramref name="maxLength"/>, with an ellipsis in the last place when it was cut, and
    /// without leaving half of a character outside the basic plane.
    /// </summary>
    public static string Clamp(string text, int maxLength = MaxLength)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 2);
        if (text.Length <= maxLength)
            return text;

        var cut = text[..(maxLength - 1)];
        if (char.IsHighSurrogate(cut[^1]))
            cut = cut[..^1];

        return string.Concat(cut.TrimEnd(), "…");
    }
}
