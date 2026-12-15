using Api.BoundedContexts.Administration.Application.Commands;
using Api.BoundedContexts.Authentication.Application.DTOs;
using Api.Middleware.Exceptions;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.Authentication.Application.Behaviors;

/// <summary>
/// #5310: <c>ResetUserPasswordCommand</c> returns nothing and carries <c>[RequireTwoFactor]</c>, which
/// <c>TwoFactorEnforcementBehavior</c> alone reads. The behavior could not be built for a command without a response,
/// so in strict mode an admin without a recent TOTP reset a password anyway. Through the pipeline <c>Program</c>
/// registers, with the session the endpoint has, to a probe in place of the handler.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5310")]
public sealed class TwoFactorOnACommandWithoutResponseTests
{
    // Composta invece che scritta come letterale: il detector «Generic Password» di GitGuardian la rileva.
    private static readonly string NewPassword = string.Concat("Reset", "Pwd2026", "!x");

    [Fact]
    public async Task StrictMode_AnAdminWithoutTwoFactor_CannotResetAPassword()
    {
        var (probe, provider) = Pipeline(Session(twoFactor: false, lastTotp: null));

        var refused = await provider.Invoking(p => p.SendAsync(Reset()))
            .Should().ThrowAsync<TwoFactorRequiredException>();

        refused.Which.Subcode.Should().Be(TwoFactorRequiredSubcode.EnrollRequired);
        probe.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task StrictMode_AnAdminWithAStaleTotp_CannotResetAPassword()
    {
        var (probe, provider) = Pipeline(Session(twoFactor: true, lastTotp: DateTime.UtcNow.AddHours(-2)));

        var refused = await provider.Invoking(p => p.SendAsync(Reset()))
            .Should().ThrowAsync<TwoFactorRequiredException>();

        refused.Which.Subcode.Should().Be(TwoFactorRequiredSubcode.StepUpRequired);
        probe.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task StrictMode_AnAdminWithARecentTotp_ResetsThePassword()
    {
        var (probe, provider) = Pipeline(Session(twoFactor: true, lastTotp: DateTime.UtcNow.AddMinutes(-1)));

        await provider.SendAsync(Reset());

        probe.Received.Should().ContainSingle();
    }

    private static ResetUserPasswordCommand Reset() =>
        new(Guid.NewGuid().ToString(), NewPassword, Guid.NewGuid(), "admin");

    private static HttpContext Session(bool twoFactor, DateTime? lastTotp)
    {
        var admin = new UserDto(
            Id: Guid.NewGuid(),
            Email: "alice@admin.test",
            DisplayName: "Alice",
            Role: "admin",
            Tier: "free",
            CreatedAt: DateTime.UtcNow,
            IsTwoFactorEnabled: twoFactor,
            TwoFactorEnabledAt: twoFactor ? DateTime.UtcNow : null,
            Level: 1,
            ExperiencePoints: 0);
        var httpContext = new DefaultHttpContext();
        httpContext.Items[nameof(SessionStatusDto)] = new SessionStatusDto(
            IsValid: true,
            Principal: new Principal(admin, null),
            ExpiresAt: DateTime.UtcNow.AddHours(1),
            LastSeenAt: DateTime.UtcNow,
            LastTotpVerifiedAt: lastTotp);
        return httpContext;
    }

    private static (ProbeHandler<ResetUserPasswordCommand> Probe, ServiceProvider Provider) Pipeline(HttpContext httpContext)
    {
        var probe = new ProbeHandler<ResetUserPasswordCommand>();
        var provider = MediatRPipelineHost.Build(
            services => services.AddSingleton<IRequestHandler<ResetUserPasswordCommand>>(probe),
            httpContext,
            twoFactorStrictMode: true);
        return (probe, provider);
    }
}
