using Api.SharedKernel.Domain.Validation;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.SharedKernel.Domain.Validation;

/// <summary>
/// #4780 — the name other players see for a user is never an address. With the account's address at hand, a name
/// that contains it goes; a name with the shape of an address goes in any case, the account's or not — the old
/// address a user without a name kept as one after changing it is not the account's any more.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedKernel")]
[Trait("Issue", "4780")]
public sealed class PlayerDisplayNamesTests
{
    private const string Fallback = "Giocatore";

    [Theory]
    [InlineData(null, "marta@example.com", Fallback)]
    [InlineData("   ", "marta@example.com", Fallback)]
    [InlineData("marta@example.com", "marta@example.com", Fallback)]
    [InlineData("  Marta@Example.COM ", "marta@example.com", Fallback)]
    [InlineData("Marta (marta@example.com)", "marta@example.com", Fallback)]
    [InlineData("user@localhost", "user@localhost", Fallback)]
    [InlineData("vecchio@example.com", "nuovo@example.com", Fallback)]
    [InlineData("DJ@Home.TV", "marta@example.com", Fallback)]
    [InlineData("marta@work", "marta@example.com", "marta@work")]
    [InlineData("  Marta Rossi  ", "marta@example.com", "Marta Rossi")]
    public void ForOthers_WithTheAccountsAddress_DropsItAndAnyOtherAddress(string? name, string email, string shown)
    {
        PlayerDisplayNames.ForOthers(name, email, Fallback).Should().Be(shown);
    }

    [Theory]
    [Trait("Issue", "5323")]
    [InlineData(null, "marta.rossi@example.com", Fallback)]
    [InlineData("marta.rossi@example.com", "marta.rossi@example.com", Fallback)]
    [InlineData("marta.rossi", "marta.rossi@example.com", Fallback)]
    [InlineData(" Marta.Rossi ", "marta.rossi@example.com", Fallback)]
    [InlineData("marta.rossipromo", "marta.rossi+promo@example.com", Fallback)]
    [InlineData("marta.rossi+promo", "marta.rossi+promo@example.com", Fallback)]
    [InlineData("anna_b-cnews", "anna_b-c+news@example.com", Fallback)]
    [InlineData("Marta Rossi", "marta.rossi@example.com", "Marta Rossi")]
    [InlineData("marta", "marta.rossi@example.com", "marta")]
    [InlineData("marta.rossi", null, "marta.rossi")]
    public void ForPublic_AlsoDropsThePartOfTheAddressBeforeTheAt(string? name, string? email, string shown)
    {
        // #5323: an accepted invitation stores the part before the «@» as the name; a public page must not show it.
        PlayerDisplayNames.ForPublic(name, email, Fallback).Should().Be(shown);
    }

    [Fact]
    [Trait("Issue", "5323")]
    public void ForPublic_DropsTheInvitedNameCutAtFifty()
    {
        var localPart = new string('a', 60);

        PlayerDisplayNames.ForPublic(new string('a', 50), $"{localPart}@example.com", Fallback).Should().Be(Fallback);
    }

    [Theory]
    [Trait("Issue", "5323")]
    [InlineData("marta.rossi (2)", Fallback)]
    [InlineData("Marta.Rossi (12)", Fallback)]
    [InlineData("marta.rossi (2) ", Fallback)]
    [InlineData("Marta Rossi (2)", "Marta Rossi (2)")]
    [InlineData("marta.rossi (x)", "marta.rossi (x)")]
    [InlineData("marta.rossi ()", "marta.rossi ()")]
    [InlineData("marta.rossi(2)", "marta.rossi(2)")]
    [InlineData("(2)", "(2)")]
    public void ForPublic_SeesThroughTheSuffixThatMakesASeatNameUnique(string name, string shown)
    {
        // #5323: RosterDisplayNames.Unique seats a second «marta.rossi» (same local part, another domain) as
        // «marta.rossi (2)»; on a public page that is still the address without its domain.
        PlayerDisplayNames.ForPublic(name, "marta.rossi@example.com", Fallback).Should().Be(shown);
    }

    [Theory]
    [Trait("Issue", "5323")]
    [InlineData("Luca (luca@example.com)", null, Fallback)]
    [InlineData("Luca luca@example.com", null, Fallback)]
    [InlineData("Luca <luca@example.com>", null, Fallback)]
    [InlineData("Luca, luca@example.com; Anna", null, Fallback)]
    [InlineData("«luca@example.com»", null, Fallback)]
    [InlineData("mailto:luca@example.com", null, Fallback)]
    [InlineData("anna@example.com/luca@example.com", null, Fallback)]
    [InlineData("ospite@casa@example.com", null, Fallback)]
    [InlineData("Marta (vecchio@example.com)", "marta.rossi@example.com", Fallback)]
    [InlineData("Luca @ casa.it", null, "Luca @ casa.it")]
    [InlineData("Luca (@luca.it)", null, "Luca (@luca.it)")]
    [InlineData("Luca (luca@.casa)", null, "Luca (luca@.casa)")]
    [InlineData("marta@work (2)", null, "marta@work (2)")]
    [InlineData("Luca (2)", null, "Luca (2)")]
    public void ForPublic_DropsANameThatHoldsAnAddressAnywhere(string name, string? email, string shown)
    {
        // #5323: a guest has no account to compare with, and the host types the guest's name: on a public page an
        // address inside it goes as much as the whole name being one.
        PlayerDisplayNames.ForPublic(name, email, Fallback).Should().Be(shown);
    }

    public static TheoryData<string, string, string> LocalPartsCutBySeats()
    {
        var sixty = new string('a', 60);
        var withPlus = new string('b', 30) + "+" + new string('c', 30);
        return new TheoryData<string, string, string>
        {
            // The table cut the invited name to 46 to add « (2)», to 45 for « (10)».
            { new string('a', 46) + " (2)", $"{sixty}@example.com", Fallback },
            { new string('a', 45) + " (10)", $"{sixty}@altro.com", Fallback },
            // The cut fell inside a character outside the basic plane: Clamp dropped its first half, one less.
            { new string('a', 45) + " (2)", $"{new string('a', 45)}\U0001F3B2{new string('a', 14)}@example.com", Fallback },
            // The raw part before the «@», chosen as the name, cut at the limit of a seat.
            { withPlus[..50], $"{withPlus}@example.com", Fallback },
            // A short name that is only the start of the part before the «@» is a name of its own.
            { new string('a', 20) + " (2)", $"{sixty}@example.com", new string('a', 20) + " (2)" },
            // A full seat that is not the start of it stays.
            { new string('a', 45) + "b (2)", $"{sixty}@example.com", new string('a', 45) + "b (2)" },
        };
    }

    [Theory]
    [Trait("Issue", "5323")]
    [MemberData(nameof(LocalPartsCutBySeats))]
    public void ForPublic_DropsThePartBeforeTheAtCutToFitASeat(string name, string email, string shown)
    {
        // #5323: RosterDisplayNames.Unique cuts a name to the limit of a seat minus its « (n)», and a seat takes at
        // most PlayerNameLimit.MaxLength characters: what is left is still the part of the address before the «@».
        PlayerDisplayNames.ForPublic(name, email, Fallback).Should().Be(shown);
    }

    [Theory]
    [InlineData("marta@example.com", Fallback)]
    [InlineData("DJ@Home.TV", Fallback)]
    [InlineData("Marta Rossi", "Marta Rossi")]
    [InlineData("marta@work", "marta@work")]
    public void ForOthers_WithoutAnAddress_JudgesByTheShape(string name, string shown)
    {
        PlayerDisplayNames.ForOthers(name, email: null, Fallback).Should().Be(shown);
    }

    [Fact]
    public void ForTheTable_CutsToTheLimitOfASeat()
    {
        PlayerDisplayNames.ForTheTable(new string('m', 128), "marta@example.com", Fallback).Should().HaveLength(50);
    }
}
