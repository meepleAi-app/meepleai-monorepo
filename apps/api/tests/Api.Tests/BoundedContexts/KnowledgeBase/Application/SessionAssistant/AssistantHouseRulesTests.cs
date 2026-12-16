using System.Text.Encodings.Web;
using System.Text.Json;
using Api.BoundedContexts.KnowledgeBase.Application.SessionAssistant;
using Api.SharedKernel.Domain.Validation;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.SessionAssistant;

/// <summary>
/// #5386 — the house rules as they reach the live assistant's prompt, within the limits of the domain cap. Within the cap
/// they arrive as written; only a memory stored before the cap is cut.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5386")]
public sealed class AssistantHouseRulesTests
{
    private static string Cp(int codePoint) => char.ConvertFromUtf32(codePoint);

    [Fact]
    public void AtTheCap_EveryRuleArrivesAsWritten()
    {
        // Twenty rules, six thousand characters: the most the domain lets a memory hold.
        var rules = Enumerable.Range(0, HouseRuleLimits.MaxCount)
            .Select(i => $"Regola {i:00}: " + new string('x', (HouseRuleLimits.MaxTotalLength / HouseRuleLimits.MaxCount) - 11))
            .ToList();
        rules.Sum(r => r.Length).Should().Be(HouseRuleLimits.MaxTotalLength);

        var budgeted = AssistantHouseRules.ForModel(rules);

        budgeted.Rules.Should().Equal(rules);
        budgeted.Cut.Should().BeFalse();
    }

    [Fact]
    public void ALineBreakInARule_Stays()
    {
        var budgeted = AssistantHouseRules.ForModel(["Si pesca una carta in più.\nVale anche al primo turno."]);

        budgeted.Rules.Should().Equal("Si pesca una carta in più.\nVale anche al primo turno.");
        budgeted.Cut.Should().BeFalse();
    }

    [Fact]
    public void MoreRulesThanTheCap_TheFirstTwentyArrive()
    {
        var rules = Enumerable.Range(0, 25).Select(i => $"Regola {i}").ToList();

        var budgeted = AssistantHouseRules.ForModel(rules);

        budgeted.Rules.Should().Equal(rules.Take(HouseRuleLimits.MaxCount));
        budgeted.Cut.Should().BeTrue();
    }

    [Fact]
    public void MoreTextThanTheTotal_TheRulesThatFitArrive_InStoredOrder()
    {
        var rules = Enumerable.Range(0, 4).Select(i => new string((char)('a' + i), HouseRuleLimits.MaxLength)).ToList();

        var budgeted = AssistantHouseRules.ForModel(rules);

        budgeted.Rules.Should().Equal(rules.Take(3));
        budgeted.Rules.Sum(r => r.Length).Should().BeLessThanOrEqualTo(HouseRuleLimits.MaxTotalLength);
        budgeted.Cut.Should().BeTrue();
    }

    [Fact]
    public void ARuleLongerThanARuleMayBe_IsCut_WithAnEllipsis()
    {
        var budgeted = AssistantHouseRules.ForModel([new string('a', HouseRuleLimits.MaxLength + 500)]);

        budgeted.Rules.Should().ContainSingle().Which.Should()
            .HaveLength(HouseRuleLimits.MaxLength).And.EndWith("…");
        budgeted.Cut.Should().BeTrue();
    }

    [Fact]
    public void InvisibleCharacters_AreDropped_TheyWouldReachTheModelAsSixCharacterEscapes()
    {
        // The prompt carries the rules as a JSON list, and the writer spells a control or private-use character as
        // \uXXXX. A rule of such characters would cost six times its counted length.
        var invisible = string.Concat(Enumerable.Repeat(Cp(0x01) + Cp(0xE000) + Cp(0x200B), 600));
        var rule = "Vale" + Cp(0xA0) + "doppio" + invisible;

        var budgeted = AssistantHouseRules.ForModel([rule]);

        budgeted.Rules.Should().Equal("Vale doppio");
        var json = JsonSerializer.Serialize(budgeted.Rules, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        json.Should().Be("[\"Vale doppio\"]");
    }

    [Fact]
    public void EmojiAreContent_AndStay_SoTheJsonIsBoundedAtSixTimesTheCap()
    {
        // Outside the basic plane a character counts two and the JSON writer spells it in twelve: three rules of a
        // thousand dice are at the cap, arrive as written, and the list is at most six times the total long.
        var dice = string.Concat(Enumerable.Repeat(Cp(0x1F3B2), 1000));
        var rules = new[] { dice, dice, dice };

        var budgeted = AssistantHouseRules.ForModel(rules);

        budgeted.Rules.Should().Equal(rules);
        budgeted.Cut.Should().BeFalse();
        var json = JsonSerializer.Serialize(budgeted.Rules, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        json.Length.Should().BeLessThanOrEqualTo((6 * HouseRuleLimits.MaxTotalLength) + 16);
    }

    [Fact]
    public void ARuleOfOnlyInvisibleCharacters_SaysNothing_AndIsLeftOut()
    {
        var budgeted = AssistantHouseRules.ForModel([Cp(0x200B) + Cp(0x01), "Regola vera"]);

        budgeted.Rules.Should().Equal("Regola vera");
    }
}
