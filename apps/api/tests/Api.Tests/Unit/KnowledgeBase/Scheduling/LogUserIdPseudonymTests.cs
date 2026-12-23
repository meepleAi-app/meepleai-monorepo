using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Unit.KnowledgeBase.Scheduling;

/// <summary>
/// #5476 D5: the pseudonym of a user id in the LLM logs is an HMAC-SHA256 keyed by the secret, over the id in its
/// <c>D</c> form, both as UTF-8. Without the key it cannot be recomputed from the users table, which is what the two
/// unsalted or source-salted hashes before it allowed.
/// </summary>
/// <remarks>
/// The expected values were computed outside the code under test, with Python's <c>hmac</c> and
/// <c>uuid.UUID(bytes_le=…)</c> (the byte order of <c>new Guid(ReadOnlySpan&lt;byte&gt;)</c>): they fix the
/// encoding of key and input, and a change to either changes every pseudonym already written.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5476")]
public sealed class LogUserIdPseudonymTests
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string OtherKey = "fedcba9876543210fedcba9876543210";
    private static readonly Guid UserId = Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301");

    [Fact]
    public void ForDatabase_IsTheFirstSixteenBytesOfTheHmac()
    {
        LogUserIdPseudonym.ForDatabase(Key, UserId).Should().Be(Guid.Parse("9e462542-da7b-08a6-3b78-0969d92d8ee3"));
    }

    [Fact]
    public void ForLogFile_IsTheFirstEightBytesOfTheHmac_InLowercaseHex()
    {
        LogUserIdPseudonym.ForLogFile(Key, UserId).Should().Be("4225469e7bdaa608");
    }

    [Fact]
    public void AnotherKey_GivesAnotherPseudonym()
    {
        LogUserIdPseudonym.ForDatabase(OtherKey, UserId).Should().Be(Guid.Parse("e62ee5d8-5d44-fdec-55c0-b3e8dd65256a"));
        LogUserIdPseudonym.ForLogFile(OtherKey, UserId).Should().Be("d8e52ee6445decfd");
    }

    [Fact]
    public void ForDatabase_IsNotTheHashThatPrecededIt()
    {
        // SHA-256 of the id followed by the salt, the function of the pseudonymization job until #5476.
        LogUserIdPseudonym.ForDatabase(Key, UserId).Should().NotBe(Guid.Parse("4ab38fe9-3f69-7da7-1f5e-37a643569bca"));
    }

    [Fact]
    public void ForLogFile_IsNotTheUnkeyedHashThatPrecededIt()
    {
        // SHA-256 of the bare id, what the JSONL file wrote until #5476: anyone with the users table could match it.
        LogUserIdPseudonym.ForLogFile(Key, UserId).Should().NotBe("d1bfaf4aff653cb2");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankKey_IsRefused(string key)
    {
        // An HMAC with no key is an unkeyed hash under another name.
        var act = () => LogUserIdPseudonym.ForDatabase(key, UserId);

        act.Should().Throw<ArgumentException>();
    }
}
