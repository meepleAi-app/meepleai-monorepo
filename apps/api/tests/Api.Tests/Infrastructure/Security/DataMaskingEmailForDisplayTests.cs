using Api.Infrastructure.Security;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Infrastructure.Security;

/// <summary>
/// #5374: the address shown to another user — in the results of <c>/users/search</c> and in the list of regulars —
/// hides the domain too. <see cref="DataMasking.MaskEmail"/> kept it whole (<c>j***n@example.com</c>), and a company
/// domain names the organisation; in bulk, through the name search, it listed which organisations have accounts.
/// The display mask keeps the first character of the address and of the domain, and the last label of the domain.
/// <see cref="DataMasking.MaskEmail"/>, which the logs use, is unchanged.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("Issue", "5374")]
public sealed class DataMaskingEmailForDisplayTests
{
    [Theory]
    [InlineData("john.doe@example.com", "j***@e***.com")]
    [InlineData("carla.bianchi@example.com", "c***@e***.com")]
    [InlineData("Marta@Acme.co.uk", "M***@A***.uk")]
    [InlineData("a@b.it", "a***@b***.it")]
    [InlineData("root@localhost", "r***@l***")]
    public void AnAddress_KeepsTheFirstCharacters_AndTheLastLabel(string email, string expected)
    {
        DataMasking.MaskEmailForDisplay(email).Should().Be(expected);
    }

    [Theory]
    [InlineData("carla.bianchi@example.com", "example")]
    [InlineData("mario@acme-industries.it", "acme")]
    [InlineData("luca@mail.grandeazienda.co.uk", "grandeazienda")]
    public void TheDomain_IsNotShown(string email, string organisation)
    {
        DataMasking.MaskEmailForDisplay(email).Should().NotContainEquivalentOf(organisation);
    }

    [Theory]
    [InlineData(null, "***@***")]
    [InlineData("", "***@***")]
    [InlineData("not-an-address", "***@***")]
    [InlineData("@example.com", "***@e***.com")]
    [InlineData("john@", "j***@***")]
    [InlineData("john@.com", "j***@***.com")]
    [InlineData("john@example.", "j***@e***")]
    public void AMalformedAddress_IsMaskedWithoutThrowing(string? email, string expected)
    {
        // The private mask this one replaces read the first character of the domain without looking: «john@» threw.
        DataMasking.MaskEmailForDisplay(email).Should().Be(expected);
    }

    [Fact]
    public void TheLastAt_SeparatesTheDomain()
    {
        DataMasking.MaskEmailForDisplay("\"a@b\"@example.com").Should().Be("\"***@e***.com");
    }

    [Fact]
    public void AFirstCharacterOutsideTheBasicPlane_IsKeptWhole()
    {
        // Half a surrogate pair is not a character: the client would receive a broken string.
        DataMasking.MaskEmailForDisplay("😀marta@example.com").Should().Be("😀***@e***.com");
        DataMasking.MaskEmailForDisplay("marta@😀example.com").Should().Be("m***@😀***.com");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("@")]
    [InlineData("@@")]
    [InlineData(".@.")]
    [InlineData("john@")]
    [InlineData("@.")]
    public void TheResult_IsNeverEmpty(string? email)
    {
        // The client schema requires a non-empty address: an empty one fails the parse of the whole list.
        DataMasking.MaskEmailForDisplay(email).Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void TheLogMask_IsUnchanged()
    {
        DataMasking.MaskEmail("john.doe@example.com").Should().Be("j***e@example.com");
    }
}
