using Api.BoundedContexts.SessionTracking.Domain.Exceptions;
using Api.SharedKernel.Domain.Exceptions;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.SessionTracking.Domain;

/// <summary>
/// #5362: the tracking-session quota is a <see cref="QuotaExceededException"/>, not an
/// <see cref="InvalidOperationException"/>. The middleware turns the first into the 400 <c>quota_exceeded</c> and the
/// second into its 500 fallback, so the base type is what decides what the player is told.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Issue", "5362")]
public class SessionQuotaExceededExceptionTests
{
    [Fact]
    public void IsTheSessionQuota_NotAnInvalidOperation()
    {
        var exception = new SessionQuotaExceededException("m", 3, 3);

        exception.Should().BeAssignableTo<QuotaExceededException>();
        exception.QuotaType.Should().Be("SessionQuota");
        exception.Should().NotBeAssignableTo<InvalidOperationException>(
            "an InvalidOperationException falls to the middleware's 500 fallback");
        exception.CurrentCount.Should().Be(3);
        exception.MaxAllowed.Should().Be(3);
        exception.Message.Should().Be("m");
    }

    [Fact]
    public void IsTheSessionQuota_WithInner_KeepsTheInnerException()
    {
        var inner = new TimeoutException("db");

        var exception = new SessionQuotaExceededException("m", 2, 5, inner);

        exception.Should().BeAssignableTo<QuotaExceededException>();
        exception.QuotaType.Should().Be("SessionQuota");
        exception.InnerException.Should().BeSameAs(inner);
        exception.CurrentCount.Should().Be(2);
        exception.MaxAllowed.Should().Be(5);
        exception.Message.Should().Be("m");
    }
}
