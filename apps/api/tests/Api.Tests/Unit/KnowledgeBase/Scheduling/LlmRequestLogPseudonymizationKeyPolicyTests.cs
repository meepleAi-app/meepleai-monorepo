using Api.BoundedContexts.KnowledgeBase.Infrastructure.Scheduling;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Api.Tests.Unit.KnowledgeBase.Scheduling;

/// <summary>
/// #5476 D5: the whitespace at the ends of the key is removed first. Then, outside Development, Testing and CI, the
/// key must be set, at least 32 characters long, and not one of the two keys written in the code. In the three local
/// environments an empty value means the development key, so a checkout, a test host and CI run without one.
/// </summary>
/// <remarks>
/// Each refusal asserts the message of its rule, so a rule that stops refusing is seen even when another one still
/// catches the input. Each input breaks one rule only, except the empty key and the key of whitespace, which are also
/// shorter than the minimum: their message tells that the "not set" rule, checked first, refused them.
/// The 31- and 32-character keys are literals, not slices of
/// <see cref="LlmRequestLogPseudonymizationOptions.MinimumSaltLength"/>: they pin the 32 that the template and the
/// operations manual promise. No test checks that the two code keys are long enough: a code key shorter than the
/// minimum would be refused as short, and the test of that key, which wants the "code key" message, would fail.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5476")]
public sealed class LlmRequestLogPseudonymizationKeyPolicyTests
{
    private const string ServerKey = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    private const string NotSet = "is not set";
    private const string TooShort = "is shorter than 32 characters";
    private const string CodeKey = "is one of the two keys written in the code";

    public static TheoryData<string> LocalEnvironments => new() { "Development", "Testing", "CI", "development" };

    /// <summary>
    /// <see cref="NoHost"/> builds the policy with no <see cref="IHostEnvironment"/> at all (a container without a
    /// host, as in a test), which counts as a server.
    /// </summary>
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
    public void LocalEnvironment_WithAKeyOfWhitespace_UsesTheDevelopmentKey(string environment)
    {
        // The empty line of a file saved with CRLF: after the whitespace is removed the key is empty, so a local host
        // gets the development key, not a key the logger and the HMAC would refuse.
        var options = PostConfigured(environment, salt: " \t\r");

        options.Salt.Should().Be(LlmRequestLogPseudonymizationOptions.DevelopmentSalt);
        Validate(environment, options).Succeeded.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(LocalEnvironments))]
    [MemberData(nameof(ServerEnvironments))]
    public void TheWhitespaceAtTheEndsOfTheKey_IsRemoved(string environment)
    {
        // A tab and a space before, a space and the CR of a file saved with CRLF after: the policy and the HMAC must
        // see the key the owner wrote, whichever way the file reached the process.
        PostConfigured(environment, salt: "\t " + ServerKey + " \r").Salt.Should().Be(ServerKey);
    }

    [Theory]
    [MemberData(nameof(LocalEnvironments))]
    public void LocalEnvironment_KeepsAKeyItWasGiven(string environment)
    {
        PostConfigured(environment, salt: ServerKey).Salt.Should().Be(ServerKey);
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_AcceptsALongKeyThatIsNotOneOfTheCodeKeys(string environment)
    {
        var options = PostConfigured(environment, salt: ServerKey);

        options.Salt.Should().Be(ServerKey);
        Validate(environment, options).Succeeded.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_AcceptsAKeyOfExactlyThirtyTwoCharacters(string environment)
    {
        Validate(environment, PostConfigured(environment, salt: "a3f1c9e07b5d24f86e0c1b9a7d3f5e21"))
            .Succeeded.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_WithNoKey_IsRefused_AndNotGivenTheDevelopmentKey(string environment)
    {
        var options = PostConfigured(environment, salt: "");

        options.Salt.Should().BeEmpty("the development key is a fallback of the local environments only");
        Refusal(environment, options).Should().Contain(NotSet);
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_WithAWhitespaceKey_IsRefused(string environment)
    {
        // Also short once trimmed: the "not set" rule, checked first, must answer.
        Refusal(environment, PostConfigured(environment, salt: new string(' ', 40))).Should().Contain(NotSet);
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_WithAThirtyOneCharacterKey_IsRefused(string environment)
    {
        Refusal(environment, PostConfigured(environment, salt: "a3f1c9e07b5d24f86e0c1b9a7d3f5e2")).Should().Contain(TooShort);
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_WithAKeyPaddedWithSpaces_IsRefused(string environment)
    {
        // 32 characters, 16 of them spaces, eight on each side: the whitespace at the ends does not count.
        Refusal(environment, PostConfigured(environment, salt: "        0123456789abcdef        "))
            .Should().Contain(TooShort);
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_WithTheDevelopmentKey_IsRefused(string environment)
    {
        Refusal(environment, PostConfigured(environment, salt: LlmRequestLogPseudonymizationOptions.DevelopmentSalt))
            .Should().Contain(CodeKey);
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_WithTheDevelopmentKeyFollowedByACarriageReturn_IsRefused(string environment)
    {
        // The line of a gdpr.secret saved with CRLF, as integration-start.sh exports it.
        Refusal(environment, PostConfigured(environment, salt: LlmRequestLogPseudonymizationOptions.DevelopmentSalt + "\r"))
            .Should().Contain(CodeKey);
    }

    [Theory]
    [MemberData(nameof(ServerEnvironments))]
    public void ServerEnvironment_WithTheSaltThatWasInTheSource_IsRefused(string environment)
    {
        // The default of the class until #5476: public in the git history, so it is no secret.
        Refusal(environment, PostConfigured(environment, salt: "meepleai-gdpr-default-salt-change-in-production"))
            .Should().Contain(CodeKey);
    }

    [Fact]
    public void TheRefusal_NamesTheSecret_AndDoesNotRepeatTheValue()
    {
        const string shortKey = "9f86d081884c7d659a2f";

        var message = Refusal("Production", PostConfigured("Production", salt: shortKey));

        message.Should().Contain("Gdpr__LogPseudonymization__Salt");
        message.Should().NotContain(shortKey, "a startup error ends up in logs");
    }

    private static LlmRequestLogPseudonymizationOptions PostConfigured(string environment, string salt)
    {
        var options = new LlmRequestLogPseudonymizationOptions { Salt = salt };
        Policy(environment).PostConfigure(Options.DefaultName, options);
        return options;
    }

    private static ValidateOptionsResult Validate(string environment, LlmRequestLogPseudonymizationOptions options) =>
        Policy(environment).Validate(Options.DefaultName, options);

    private static string Refusal(string environment, LlmRequestLogPseudonymizationOptions options)
    {
        var result = Validate(environment, options);
        result.Failed.Should().BeTrue();
        return result.FailureMessage ?? string.Empty;
    }

    private static LlmRequestLogPseudonymizationKeyPolicy Policy(string environment) =>
        new(environment == NoHost ? null : new FakeHostEnvironment(environment));

    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;

        public string ApplicationName { get; set; } = "Api.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
