using Api.BoundedContexts.Authentication.Application.Commands.UserProfile;
using Api.Tests.Constants;
using FluentAssertions;
using FluentValidation.TestHelper;
using Xunit;

namespace Api.Tests.BoundedContexts.Authentication.Application.Validators;

/// <summary>
/// #5385 — now that the interests reach the column, the validator bounds what gets there: known values, each once
/// ignoring case (the onboarding sends lowercase ids, the list is written in PascalCase), and no more than there are.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5385")]
public sealed class SaveUserInterestsCommandValidatorTests
{
    private readonly SaveUserInterestsCommandValidator _validator = new();

    [Fact]
    public void EveryInterestTheOnboardingOffers_IsAccepted()
    {
        // InterestsStep.tsx sends the ids it offers, lowercase, from a Set: all nine at most.
        var all = new List<string> { "strategy", "party", "cooperative", "family", "thematic", "abstract", "card", "dice", "miniatures" };

        _validator.TestValidate(Save(all)).ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void NoInterest_IsAccepted()
    {
        _validator.TestValidate(Save([])).ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData("strategy", "strategy")]
    [InlineData("strategy", "Strategy")]
    [InlineData("DICE", "dice")]
    public void TheSameInterestTwice_IsRefused(string first, string second)
    {
        _validator.TestValidate(Save([first, second, "party"]))
            .ShouldHaveValidationErrorFor(x => x.Interests)
            .WithErrorMessage("Each interest can be chosen once");
    }

    [Fact]
    public void MoreInterestsThanThereAre_GetTheCapError_Alone()
    {
        var thousands = Enumerable.Range(0, 5000).Select(i => $"unknown-{i}").ToList();

        var result = _validator.TestValidate(Save(thousands));

        result.Errors.Should().ContainSingle("a long list is refused as a whole, its items are not walked")
            .Which.ErrorMessage.Should().Be($"At most {SaveUserInterestsCommandValidator.MaxInterests} interests");
    }

    [Fact]
    public void OneMoreThanTheCap_IsRefusedAsAWhole_AndTheCapIsTheItemsCheck()
    {
        // At the boundary: every allowed interest plus one more. The cap and the per-item rule read the same bound, so
        // the list gets the cap's error alone, and a list of the cap's length gets its items checked.
        var full = SaveUserInterestsCommandValidator.AllowedInterests.ToList();
        var oneMore = full.Append("speedrun").ToList();
        var fullWithAnUnknown = full.Skip(1).Append("speedrun").ToList();

        _validator.TestValidate(Save(oneMore)).Errors.Should().ContainSingle()
            .Which.PropertyName.Should().Be(nameof(SaveUserInterestsCommand.Interests));
        _validator.TestValidate(Save(fullWithAnUnknown)).ShouldHaveValidationErrorFor($"Interests[{full.Count - 1}]");
    }

    [Fact]
    public void AnUnknownInterest_IsRefused()
    {
        _validator.TestValidate(Save(["strategy", "speedrun"]))
            .ShouldHaveValidationErrorFor("Interests[1]");
    }

    [Fact]
    public void ANullItem_IsRefused_NotAnException()
    {
        _validator.Invoking(v => v.TestValidate(Save(["strategy", null!, null!])))
            .Should().NotThrow()
            .Which.ShouldHaveValidationErrorFor("Interests[1]");
    }

    [Fact]
    public void NoList_IsRefused()
    {
        _validator.TestValidate(Save(null!)).ShouldHaveValidationErrorFor(x => x.Interests);
    }

    private static SaveUserInterestsCommand Save(List<string> interests) => new(Guid.NewGuid(), interests);
}
