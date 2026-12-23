using Api.BoundedContexts.KnowledgeBase.Infrastructure.Scheduling;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Api.Tests.Unit.KnowledgeBase.Scheduling;

/// <summary>
/// #5476 D5: outside Development, Testing and CI the key of the log pseudonyms must be a secret that the repository
/// does not hold. An empty, short or repository value refuses the start; in the three local environments an empty
/// value means the development key, so a checkout, a test host and CI run without one.
/// </summary>
/// <remarks>
/// Each input breaks one rule only: the long values are longer than <see cref="LlmRequestLogPseudonymizationOptions.MinimumSaltLength"/>,
/// the short one is not in the repository, and every rejected value is tried in a non-local environment.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5476")]
public sealed class LlmRequestLogPseudonymizationKeyPolicyTests
{
    private const string ServerKey = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    public static TheoryData<string> LocalEnvironments => new() { "Development", "Testing", "CI", "development" };

    /// <summary><see cref="NoHost"/> stands for a container with no <see cref="IHostEnvironment"/>, which counts as a server.</summary>
    public static TheoryData<string> ServerEnvironments => new() { "Integration", "Staging", "Production", NoHost };

    private const string NoHost = "(no host)";

    [Theory]
    [MemberData(nameof(LocalEnvironments))]
    public void LocalEnvironment_WithNoKey_UsesTheDevelopmentKey(string environment)
    {
        var options = PostConfigured(environment, salt: "");

        options.Salt.Should().Be(LlmRequestLogPseudonymizationOptions.DevelopmentSalt);
        Validate(environment, options).Succeeded.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(LocalEnvironments))]
    public void LocalEnvironment_KeepsAKeyItWasGiven(string environment)
    {
        PostConfigured(environment, salt: ServerKey).Salt.Should().Be(ServerKey);
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_AcceptsALongKeyThatIsNotInTheRepository(string environment)
    {
        var options = PostConfigured(environment, salt: ServerKey);

        options.Salt.Should().Be(ServerKey);
        Validate(environment, options).Succeeded.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_WithNoKey_IsRefused_AndNotGivenTheDevelopmentKey(string environment)
    {
        var options = PostConfigured(environment, salt: "");

        options.Salt.Should().BeEmpty("the development key is a fallback of the local environments only");
        Validate(environment, options).Failed.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_WithAWhitespaceKey_IsRefused(string environment)
    {
        Validate(environment, PostConfigured(environment, salt: "    ")).Failed.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_WithAShortKey_IsRefused(string environment)
    {
        var shortKey = ServerKey[..(LlmRequestLogPseudonymizationOptions.MinimumSaltLength - 1)];

        Validate(environment, PostConfigured(environment, salt: shortKey)).Failed.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_WithTheDevelopmentKey_IsRefused(string environment)
    {
        Validate(environment, PostConfigured(environment, salt: LlmRequestLogPseudonymizationOptions.DevelopmentSalt))
            .Failed.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_WithTheSaltThatWasInTheSource_IsRefused(string environment)
    {
        // The default of the class until #5476: public in the git history, so it is no secret.
        Validate(environment, PostConfigured(environment, salt: "meepleai-gdpr-default-salt-change-in-production"))
            .Failed.Should().BeTrue();
    }

    [Fact]
    public void TheRepositoryKeys_AreLongEnough_SoOnlyTheEqualityRuleRefusesThem()
    {
        LlmRequestLogPseudonymizationOptions.DevelopmentSalt.Length.Should()
            .BeGreaterThanOrEqualTo(LlmRequestLogPseudonymizationOptions.MinimumSaltLength);
        "meepleai-gdpr-default-salt-change-in-production".Length.Should()
            .BeGreaterThanOrEqualTo(LlmRequestLogPseudonymizationOptions.MinimumSaltLength);
    }

    [Fact]
    public void TheRefusal_NamesTheSecret_AndDoesNotRepeatTheValue()
    {
        var shortKey = ServerKey[..20];

        var result = Validate("Production", PostConfigured("Production", salt: shortKey));

        result.FailureMessage.Should().Contain("Gdpr__LogPseudonymization__Salt");
        result.FailureMessage.Should().NotContain(shortKey, "a startup error ends up in logs");
    }

    private static LlmRequestLogPseudonymizationOptions PostConfigured(string environment, string salt)
    {
        var options = new LlmRequestLogPseudonymizationOptions { Salt = salt };
        Policy(environment).PostConfigure(Options.DefaultName, options);
        return options;
    }

    private static ValidateOptionsResult Validate(string environment, LlmRequestLogPseudonymizationOptions options) =>
        Policy(environment).Validate(Options.DefaultName, options);

    private static LlmRequestLogPseudonymizationKeyPolicy Policy(string environment) =>
        new(environment is null ? null : new FakeHostEnvironment(environment));

    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;

        public string ApplicationName { get; set; } = "Api.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
