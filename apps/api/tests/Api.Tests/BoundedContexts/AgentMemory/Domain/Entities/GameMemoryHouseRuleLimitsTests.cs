using System.Reflection;
using Api.BoundedContexts.AgentMemory.Domain.Entities;
using Api.BoundedContexts.AgentMemory.Domain.Enums;
using Api.BoundedContexts.AgentMemory.Domain.Exceptions;
using Api.BoundedContexts.AgentMemory.Domain.Models;
using Api.SharedKernel.Domain.Validation;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.AgentMemory.Domain.Entities;

/// <summary>
/// #5386 — a game's house rules, per owner, within <see cref="HouseRuleLimits"/>: 20 rules, 6000 characters in total,
/// 2000 per rule. Every rule goes into the live assistant's prompt on every round of a turn, so the total is a cost the
/// owner sets. The domain is where every writer passes; the validators only see one rule.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "AgentMemory")]
[Trait("Issue", "5386")]
public sealed class GameMemoryHouseRuleLimitsTests
{
    [Fact]
    public void TheTwentiethRuleFits_TheTwentyFirstIsRefused_AndTheMemoryStaysAsItWas()
    {
        var memory = NewMemory();
        for (var i = 0; i < HouseRuleLimits.MaxCount; i++)
            memory.AddHouseRule($"Regola {i}", HouseRuleSource.UserAdded);

        var act = () => memory.AddHouseRule("Una di troppo", HouseRuleSource.UserAdded);

        act.Should().Throw<HouseRuleLimitExceededException>();
        memory.HouseRules.Should().HaveCount(HouseRuleLimits.MaxCount);
    }

    [Fact]
    public void RulesUpToTheTotalFit_OneCharacterMoreIsRefused()
    {
        var memory = NewMemory();
        memory.AddHouseRule(new string('a', HouseRuleLimits.MaxLength), HouseRuleSource.UserAdded);
        memory.AddHouseRule(new string('b', HouseRuleLimits.MaxLength), HouseRuleSource.UserAdded);
        memory.AddHouseRule(new string('c', HouseRuleLimits.MaxLength - 1), HouseRuleSource.UserAdded);
        memory.AddHouseRule("d", HouseRuleSource.UserAdded);

        var act = () => memory.AddHouseRule("e", HouseRuleSource.UserAdded);

        act.Should().Throw<HouseRuleLimitExceededException>();
        memory.HouseRules.Sum(r => r.Description.Length).Should().Be(HouseRuleLimits.MaxTotalLength);
    }

    [Fact]
    public void ARuleLongerThanARuleMayBe_IsRefused_OnAddAndOnUpdate()
    {
        var memory = NewMemory();
        var tooLong = new string('a', HouseRuleLimits.MaxLength + 1);
        memory.AddHouseRule("Si pesca una carta in più.", HouseRuleSource.UserAdded);
        var ruleId = memory.HouseRules[0].Id;

        memory.Invoking(m => m.AddHouseRule(tooLong, HouseRuleSource.UserAdded))
            .Should().Throw<HouseRuleLimitExceededException>();
        memory.Invoking(m => m.UpdateHouseRule(ruleId, tooLong))
            .Should().Throw<HouseRuleLimitExceededException>();
        memory.HouseRules.Should().ContainSingle().Which.Description.Should().Be("Si pesca una carta in più.");
    }

    [Fact]
    public void AnUpdateThatWouldPassTheTotal_IsRefused()
    {
        var memory = NewMemory();
        memory.AddHouseRule(new string('a', HouseRuleLimits.MaxLength), HouseRuleSource.UserAdded);
        memory.AddHouseRule(new string('b', HouseRuleLimits.MaxLength), HouseRuleSource.UserAdded);
        memory.AddHouseRule(new string('c', HouseRuleLimits.MaxLength - 10), HouseRuleSource.UserAdded);
        memory.AddHouseRule("corta", HouseRuleSource.UserAdded);
        var shortRule = memory.HouseRules[3].Id;

        // 5995 characters: «corta» can grow by five, not by six.
        memory.Invoking(m => m.UpdateHouseRule(shortRule, new string('d', 11)))
            .Should().Throw<HouseRuleLimitExceededException>();
        memory.UpdateHouseRule(shortRule, new string('d', 10));

        memory.HouseRules.Sum(r => r.Description.Length).Should().Be(HouseRuleLimits.MaxTotalLength);
    }

    [Fact]
    public void AMemoryStoredAboveTheCap_StillLoads_AndAnEditThatDoesNotGrowItGoesThrough()
    {
        // Stored before the cap: thirty rules of 400 characters, 12000 in all. The rows load as they are.
        var memory = RestoredMemory(Enumerable.Range(0, 30).Select(i => new string((char)('a' + (i % 26)), 400)));
        memory.HouseRules.Should().HaveCount(30);
        var first = memory.HouseRules[0].Id;

        memory.UpdateHouseRule(first, new string('z', 400));
        memory.UpdateHouseRule(first, "Più corta");
        memory.RemoveHouseRule(memory.HouseRules[1].Id).Should().BeTrue();

        memory.Invoking(m => m.UpdateHouseRule(first, "Più corta e ora un po' più lunga"))
            .Should().Throw<HouseRuleLimitExceededException>("the total is still above the cap, and this edit grows it");
        memory.Invoking(m => m.AddHouseRule("Nuova", HouseRuleSource.UserAdded))
            .Should().Throw<HouseRuleLimitExceededException>();
    }

    [Fact]
    public void ARuleStoredLongerThanARuleMayBe_CanOnlyBeEditedDownToTheLimit()
    {
        // The total check lets an edit through when it does not grow the total; the rule's own limit still holds.
        var memory = RestoredMemory([new string('a', HouseRuleLimits.MaxLength + 600)]);
        var rule = memory.HouseRules[0].Id;

        memory.Invoking(m => m.UpdateHouseRule(rule, new string('b', HouseRuleLimits.MaxLength + 100)))
            .Should().Throw<HouseRuleLimitExceededException>("shorter, but still longer than a rule may be");
        memory.UpdateHouseRule(rule, new string('c', HouseRuleLimits.MaxLength));

        memory.HouseRules[0].Description.Should().HaveLength(HouseRuleLimits.MaxLength);
    }

    [Fact]
    public void TheRefusal_IsNotAnInvalidOperationException()
    {
        // UpdateHouseRuleCommandHandler reads an InvalidOperationException as «rule not found» (404).
        var memory = NewMemory();
        memory.AddHouseRule("Regola", HouseRuleSource.UserAdded);

        memory.Invoking(m => m.UpdateHouseRule(memory.HouseRules[0].Id, new string('a', HouseRuleLimits.MaxLength + 1)))
            .Should().Throw<HouseRuleLimitExceededException>()
            .Which.Should().NotBeAssignableTo<InvalidOperationException>();
    }

    private static GameMemory NewMemory() => GameMemory.Create(Guid.NewGuid(), Guid.NewGuid());

    /// <summary>A memory as the repository rebuilds it: through <c>HouseRule.Restore</c>, which checks no limit.</summary>
    private static GameMemory RestoredMemory(IEnumerable<string> descriptions)
    {
        var memory = NewMemory();
        var rules = (List<HouseRule>)typeof(GameMemory)
            .GetField("_houseRules", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(memory)!;
        rules.AddRange(descriptions.Select(d => HouseRule.Restore(Guid.NewGuid(), d, DateTime.UtcNow, HouseRuleSource.UserAdded)));
        return memory;
    }
}
