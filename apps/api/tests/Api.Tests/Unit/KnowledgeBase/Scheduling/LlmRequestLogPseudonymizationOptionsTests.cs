using Api.BoundedContexts.KnowledgeBase.Infrastructure.Scheduling;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Unit.KnowledgeBase.Scheduling;

/// <summary>
/// Unit tests for LlmRequestLogPseudonymizationOptions.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
public class LlmRequestLogPseudonymizationOptionsTests
{
    /// <summary>
    /// #5476 D5: the class carries no key. The value comes from configuration, and the development key is given only
    /// in the local environments, by <see cref="LlmRequestLogPseudonymizationKeyPolicy"/>.
    /// </summary>
    [Fact]
    public void Defaults_SaltIsEmpty()
    {
        var options = new LlmRequestLogPseudonymizationOptions();

        options.Salt.Should().BeEmpty();
    }

    [Fact]
    public void SectionName_IsCorrect()
    {
        LlmRequestLogPseudonymizationOptions.SectionName.Should().Be("Gdpr:LogPseudonymization");
    }

    [Fact]
    public void Salt_CanBeOverridden()
    {
        var options = new LlmRequestLogPseudonymizationOptions { Salt = "custom-salt" };

        options.Salt.Should().Be("custom-salt");
    }
}
