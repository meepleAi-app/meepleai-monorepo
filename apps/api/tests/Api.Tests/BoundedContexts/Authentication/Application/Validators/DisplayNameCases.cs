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
        { "a regional flag spelled with tag characters", Cp(0x1F3F4) + Cp(0xE0067) + Cp(0xE0062) + Cp(0xE0073) + Cp(0xE0063) + Cp(0xE0074) + Cp(0xE007F) + " Marta" },
        { "a zero-width non-joiner, as Persian writes it", "Mi" + Cp(0x200C) + "ra" },
        { "one character", "M" },
        { "100 characters, and spaces at the sides", "  " + new string('m', DisplayNameRule.MaxLength) + "  " },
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
    };
}
