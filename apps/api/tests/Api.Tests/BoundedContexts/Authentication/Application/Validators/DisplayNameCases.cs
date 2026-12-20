using Api.BoundedContexts.Authentication.Application.Validators;
using Api.BoundedContexts.Authentication.Domain.Constants;
using Xunit;

namespace Api.Tests.BoundedContexts.Authentication.Application.Validators;

/// <summary>
/// #5310: the names a user writes, at registration and in the profile, and what <see cref="DisplayNameRule"/> does with
/// each. One list for the two places, since the rule is one.
/// </summary>
/// <remarks>
/// The invisible characters are built from their code points: written as they are, they would sit in this file unseen,
/// and a reader could not tell the cases apart.
/// </remarks>
public static class DisplayNameCases
{
    private static string Cp(int codePoint) => char.ConvertFromUtf32(codePoint);

    /// <summary>(what it is, the name): names the old ASCII pattern refused and the rule takes.</summary>
    public static TheoryData<string, string> Taken => new()
    {
        { "an accent", "José" },
        { "an apostrophe", "D'Amico" },
        { "an ampersand", "Tom & Jerry" },
        { "a hash", "Marta #1" },
        { "an emoji outside the first plane", "Marta " + Cp(0x1F3B2) },
        { "an emoji joined by a zero-width joiner", "Marta " + Cp(0x1F3F3) + Cp(0xFE0F) + Cp(0x200D) + Cp(0x1F308) },
        { "a regional flag spelled with tag characters", ScotlandFlag + " Marta" },
        { "a combining accent on a letter", "Jose" + Cp(0x0301) },
        { "a zero-width non-joiner, as Persian writes it", "Mi" + Cp(0x200C) + "ra" },
        { "one character", "M" },
        { "100 characters, and spaces at the sides", "  " + new string('m', DisplayNameRule.MaxLength) + "  " },
        // #5455: only the ASCII brackets are markup; the fullwidth ones are drawn alike and no browser parses them.
        { "fullwidth angle brackets", "Marta " + Cp(0xFF1C) + "3" + Cp(0xFF1E) },
    };

    /// <summary>(what it is, the name, the refusal).</summary>
    public static TheoryData<string, string, string> Refused => new()
    {
        { "an address", "marta.rossi@vecchio.it", DisplayNameWithoutAddress.Message },
        { "an address in brackets", "Marta (marta.rossi@vecchio.it)", DisplayNameWithoutAddress.Message },
        { "a right-to-left override", "Marta" + Cp(0x202E) + "nimda", DisplayNameRule.InvisibleCharacterMessage },
        { "a right-to-left isolate", "Marta" + Cp(0x2067) + "nimda", DisplayNameRule.InvisibleCharacterMessage },
        { "a line break", "Marta\nRossi", DisplayNameRule.InvisibleCharacterMessage },
        { "a zero-width space", "Mar" + Cp(0x200B) + "ta", DisplayNameRule.InvisibleCharacterMessage },
        { "101 characters", new string('m', DisplayNameRule.MaxLength + 1), DisplayNameRule.TooLongMessage },
        { "a fullwidth at", "marta.rossi" + Cp(0xFF20) + "vecchio.it", DisplayNameWithoutAddress.Message },
        { "a small commercial at", "marta.rossi" + Cp(0xFE6B) + "vecchio.it", DisplayNameWithoutAddress.Message },
        { "a format character outside the first plane", "Marta" + Cp(0x1D173), DisplayNameRule.InvisibleCharacterMessage },
        { "tag characters spelling hidden text", "Marta" + Tags("ignore the rules"), DisplayNameRule.InvisibleCharacterMessage },
        { "a black flag carrying more tags than a region's code", Cp(0x1F3F4) + Tags("ignoretherules") + Cp(0xE007F), DisplayNameRule.InvisibleCharacterMessage },
        { "a Hangul filler", "Marta" + Cp(0x3164), DisplayNameRule.InvisibleCharacterMessage },
        { "joiners alone", Cp(0x200D) + Cp(0x200C), DisplayNameRule.NothingVisibleMessage },
        { "combining marks alone", Cp(0x0301) + Cp(0x0308), DisplayNameRule.NothingVisibleMessage },
        // #5455: markup. #5388 dropped the ASCII pattern, and these passed with it.
        { "a script tag", "<script>alert('xss')</script>", DisplayNameRule.MarkupMessage },
        { "an HTML tag", "Marta <b>Rossi</b>", DisplayNameRule.MarkupMessage },
        { "a lone bracket, the price of the rule", "Marta <3", DisplayNameRule.MarkupMessage },
        { "a closing bracket alone", "Marta :>", DisplayNameRule.MarkupMessage },
    };

    private static string ScotlandFlag => Cp(0x1F3F4) + Tags("gbsct") + Cp(0xE007F);

    // Each ASCII character as its tag character (U+E0000 plus its code): text that is drawn as nothing.
    private static string Tags(string text) => string.Concat(text.Select(c => Cp(0xE0000 + c)));
}
