using Api.Services;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OtpNet;
using Xunit;

namespace Api.Tests.Services;

/// <summary>
/// #5192 — a TOTP check answers only once <see cref="TotpService.MinimumVerificationDuration"/> has passed, whatever
/// the code (Issue #2621). It replaces the wall-clock test of <c>TwoFactorSecurityPenetrationTests</c>, which compared
/// the average of whole <c>VerifyCodeAsync</c> calls for a valid and a wrong code: from the second round the valid one
/// was a replay, and after five failures the rate limit answered both — it measured the machine, never this delay.
/// </summary>
/// <remarks>
/// On a fake clock (as #3601 did for the streaming deadline): the delay is the service's own <see cref="TimeProvider"/>,
/// so the test reads it exactly — not a tick early — and no load can make it fail. The comparison of the code itself is
/// OtpNet's constant-time one; <c>ConstantTimeComparisonArchitectureTests</c> holds the service to it.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("Category", TestCategories.Security)]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5192")]
public sealed class TotpVerificationNormalizationTests
{
    /// <summary>The check reads only its clock and its logger; nothing else is needed.</summary>
    private static TotpService ServiceOn(TimeProvider clock) =>
        new(null!, null!, null!, null!, null!, null!, null!, NullLogger<TotpService>.Instance, clock);

    [Theory]
    [InlineData("valid")]
    [InlineData("wrong")]
    [InlineData("malformed")]
    public async Task ATotpCheck_AnswersOnlyAfterTheNormalizationDelay_WhateverTheCode(string kind)
    {
        var key = KeyGeneration.GenerateRandomKey(20);
        var code = kind switch
        {
            "valid" => new Totp(key, step: 30).ComputeTotp(),
            "wrong" => "000000",
            _ => "not-a-code",
        };
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);

        var checking = ServiceOn(clock).VerifyTotpCodeAsync(Base32Encoding.ToString(key), code, CancellationToken.None);

        checking.IsCompleted.Should().BeFalse("the answer waits for the normalization delay, whatever the code");
        clock.Advance(TotpService.MinimumVerificationDuration - TimeSpan.FromTicks(1));
        checking.IsCompleted.Should().BeFalse("not a tick before the delay is over");

        clock.Advance(TimeSpan.FromTicks(1));
        var (isValid, _) = await checking.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        if (kind == "valid")
            isValid.Should().BeTrue("the delay changes when the answer comes, not what it says");
        if (kind == "malformed")
            isValid.Should().BeFalse();
    }
}
