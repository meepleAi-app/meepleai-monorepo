using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.Events;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.Authentication.Domain.Entities;

/// <summary>
/// #5449: the account moves to the new address only when its owner follows the link, and following it proves the
/// address: the account is verified there.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5449")]
public sealed class UserConfirmEmailChangeTests
{
    private static readonly DateTime Now = new(2031, 5, 17, 9, 0, 0, DateTimeKind.Utc);

    private static User NewUser() => new(
        Guid.NewGuid(),
        new Email("old@example.com"),
        "Marta Rossi",
        PasswordHash.Create(string.Concat("Unusual", "Pwd123", "!x")),
        Role.User);

    [Fact]
    public void TheConfirmation_MovesTheAccount_AndVerifiesTheNewAddress()
    {
        var user = NewUser();
        user.SetVerificationGracePeriod(Now.AddDays(7));

        user.ConfirmEmailChange(new Email("new@example.com"), Now);

        user.Email.Value.Should().Be("new@example.com");
        user.EmailVerified.Should().BeTrue();
        user.EmailVerifiedAt.Should().Be(Now);
        user.VerificationGracePeriodEndsAt.Should().BeNull();
    }

    [Fact]
    public void TheConfirmation_RaisesAChangeOfAddress_NotTheEndOfARegistration()
    {
        var user = NewUser();
        user.ClearDomainEvents();

        user.ConfirmEmailChange(new Email("new@example.com"), Now);

        var changed = user.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<EmailChangedEvent>().Which;
        changed.OldEmail.Should().Be("old@example.com");
        changed.NewEmail.Should().Be("new@example.com");
    }

    [Fact]
    public void TheRevert_BringsBackTheAddress_WithTheVerificationItHadThere()
    {
        // Un account non verificato, nel periodo di grazia: la conferma lo verifica sul nuovo indirizzo, il ripristino
        // gli ridà quello che aveva sul vecchio.
        var user = NewUser();
        var graceEnd = Now.AddDays(7);
        user.SetVerificationGracePeriod(graceEnd);
        user.ConfirmEmailChange(new Email("new@example.com"), Now);
        user.ClearDomainEvents();

        user.RevertEmailChange(new Email("old@example.com"), emailVerified: false, emailVerifiedAt: null, verificationGracePeriodEndsAt: graceEnd);

        user.Email.Value.Should().Be("old@example.com");
        user.EmailVerified.Should().BeFalse();
        user.EmailVerifiedAt.Should().BeNull();
        user.VerificationGracePeriodEndsAt.Should().Be(graceEnd);
        var changed = user.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<EmailChangedEvent>().Which;
        changed.OldEmail.Should().Be("new@example.com");
        changed.NewEmail.Should().Be("old@example.com");
    }
}
