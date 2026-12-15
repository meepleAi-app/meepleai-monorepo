using System.Globalization;

namespace Api.BoundedContexts.Authentication.Application.Validators;

/// <summary>
/// #5310: what a display name a user writes, at registration or in the profile, must not hold. Only what does harm: an
/// «@» (<see cref="Domain.Constants.DisplayNameWithoutAddress"/>), a control or format character, and more than
/// <see cref="MaxLength"/> characters once the spaces at the sides are gone, which is what the handlers store.
/// </summary>
/// <remarks>
/// It replaces the pattern <c>^[a-zA-Z0-9\s\-_\.]+$</c>, which refused «José», «D'Amico», «Tom &amp; Jerry» and every
/// emoji: names OAuth and the admin forms already write, and that a user would have had to change to save anything
/// else in the profile, since the frontend sends the name back with every save.
/// </remarks>
internal static class DisplayNameRule
{
    public const int MaxLength = 100;

    public const string TooLongMessage = "Display name must not exceed 100 characters";

    public const string InvisibleCharacterMessage =
        "Display name must not contain control or formatting characters";

    // The two joiners are format characters (Cf) that a name rightly holds: the zero-width joiner builds an emoji out of
    // several (the rainbow flag is a white flag, a joiner and a rainbow), and both shape the letters of scripts such as
    // Persian and the Indic ones.
    private const char ZeroWidthNonJoiner = '\u200C';
    private const char ZeroWidthJoiner = '\u200D';

    /// <summary>Whether <paramref name="displayName"/>, without the spaces at its sides, fits <see cref="MaxLength"/>.</summary>
    public static bool FitsLength(string? displayName) =>
        displayName is null || displayName.Trim().Length <= MaxLength;

    /// <summary>
    /// Whether <paramref name="displayName"/> holds no control character (Cc: a line break, a tab) and no format
    /// character (Cf: a bidi override that reverses the text shown after the name, a zero-width space, a soft hyphen),
    /// except the two joiners.
    /// </summary>
    /// <remarks>
    /// One UTF-16 unit at a time, and not <c>\p{C}</c>: that class takes the two halves of a surrogate pair too, so it
    /// would refuse every emoji outside the first plane. Read this way, the format characters outside it (the tags that
    /// spell the flag of a region, such as Scotland's) are surrogate halves and pass, as the emoji they belong to.
    /// </remarks>
    public static bool HasNoInvisibleCharacter(string? displayName) =>
        displayName is null || !displayName.Any(IsInvisible);

    private static bool IsInvisible(char c) =>
        c is not (ZeroWidthNonJoiner or ZeroWidthJoiner)
        && char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format;
}
