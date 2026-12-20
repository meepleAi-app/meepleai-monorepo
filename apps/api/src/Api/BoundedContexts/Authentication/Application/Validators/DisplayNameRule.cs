using System.Globalization;
using System.Text;

namespace Api.BoundedContexts.Authentication.Application.Validators;

/// <summary>
/// #5310: what a display name a user writes, at registration or in the profile, must not hold. Only what does harm: an
/// «@» (<see cref="Domain.Constants.DisplayNameWithoutAddress"/>), a character nobody sees, a name made of those alone,
/// the brackets of a tag (#5455), and more than <see cref="MaxLength"/> characters once the spaces at the sides are
/// gone, which is what the handlers store.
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

    public const string NothingVisibleMessage = "Display name must contain at least one visible character";

    public const string MarkupMessage = "Display name must not contain '<' or '>'";

    // The two joiners are format characters (Cf) that a name rightly holds: the zero-width joiner builds an emoji out of
    // several (the rainbow flag is a white flag, a joiner and a rainbow), and both shape the letters of scripts such as
    // Persian and the Indic ones.
    private const int ZeroWidthNonJoiner = 0x200C;
    private const int ZeroWidthJoiner = 0x200D;

    // Letters and symbols that are drawn as nothing: the Hangul fillers and the blank Braille pattern. Not Cc nor Cf,
    // and the usual way to write a name that looks empty.
    private static readonly HashSet<int> BlankCharacters = [0x115F, 0x1160, 0x3164, 0xFFA0, 0x2800];

    // The flag of a region (England, Scotland, Wales): a black flag, the region's code spelled in tag characters, and
    // the cancel tag. It is the only use of tag characters in an emoji; anywhere else they spell text nobody sees, which
    // a model reading the name would still read.
    private const int BlackFlag = 0x1F3F4;
    private const int CancelTag = 0xE007F;
    private const int MinRegionTags = 3;
    private const int MaxRegionTags = 6;

    /// <summary>Whether <paramref name="displayName"/>, without the spaces at its sides, fits <see cref="MaxLength"/>.</summary>
    public static bool FitsLength(string? displayName) =>
        displayName is null || displayName.Trim().Length <= MaxLength;

    /// <summary>
    /// Whether <paramref name="displayName"/> holds no character nobody sees: a control character (Cc: a line break, a
    /// tab), a format character (Cf: a bidi override that reverses the text shown after the name, a zero-width space,
    /// a tag), a blank filler. The two joiners pass, and so do the tags of a region's flag.
    /// </summary>
    /// <remarks>
    /// By code point (<see cref="Rune"/>), not by UTF-16 unit and not with <c>\p{C}</c>: both read the two halves of a
    /// surrogate pair as characters of their own, category Cs, so they would refuse every emoji outside the first plane,
    /// or let through every format character outside it.
    /// </remarks>
    public static bool HasNoInvisibleCharacter(string? displayName)
    {
        if (displayName is null)
        {
            return true;
        }

        var runes = displayName.EnumerateRunes().ToArray();
        var i = 0;
        while (i < runes.Length)
        {
            var flag = RegionFlagLength(runes, i);
            if (flag > 0)
            {
                i += flag;
                continue;
            }

            if (IsInvisible(runes[i]))
            {
                return false;
            }

            i++;
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="displayName"/> has a character someone sees: not a space, a joiner, a combining mark on
    /// nothing, a format character or a blank filler. A name of joiners alone is not a space, so the frontend's
    /// «empty» and <c>NotEmpty</c> would take it.
    /// </summary>
    public static bool HasAVisibleCharacter(string? displayName) =>
        displayName is null || displayName.EnumerateRunes().Any(IsVisible);

    /// <summary>
    /// #5455: whether <paramref name="displayName"/> holds no <c>&lt;</c> nor <c>&gt;</c>, the brackets of a tag. The
    /// name reaches other users' pages and the emails, and an escape forgotten on one of those is enough for a tag in
    /// it to run. A lone «&lt;3» is refused too: the price of a rule that reads characters, not tags. The fullwidth
    /// brackets pass, since no parser reads them as markup.
    /// </summary>
    public static bool HasNoMarkup(string? displayName) =>
        displayName is null || displayName.IndexOfAny(MarkupBrackets) < 0;

    private static readonly char[] MarkupBrackets = ['<', '>'];

    private static int RegionFlagLength(Rune[] runes, int start)
    {
        if (runes[start].Value != BlackFlag)
        {
            return 0;
        }

        var end = start + 1;
        while (end < runes.Length && IsRegionTag(runes[end]))
        {
            end++;
        }

        var tags = end - start - 1;
        return tags is >= MinRegionTags and <= MaxRegionTags && end < runes.Length && runes[end].Value == CancelTag
            ? end - start + 1
            : 0;
    }

    // The tags of a lowercase letter or a digit: what a region's code is spelled with.
    private static bool IsRegionTag(Rune rune) =>
        rune.Value is (>= 0xE0061 and <= 0xE007A) or (>= 0xE0030 and <= 0xE0039);

    private static bool IsInvisible(Rune rune) =>
        rune.Value is not (ZeroWidthNonJoiner or ZeroWidthJoiner)
        && (BlankCharacters.Contains(rune.Value)
            || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format);

    private static bool IsVisible(Rune rune) =>
        !Rune.IsWhiteSpace(rune)
        && !BlankCharacters.Contains(rune.Value)
        && Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark);
}
