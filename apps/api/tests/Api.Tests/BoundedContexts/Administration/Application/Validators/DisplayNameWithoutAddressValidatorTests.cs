using Api.BoundedContexts.Administration.Application.Commands;
using Api.BoundedContexts.Administration.Application.Validators;
using Api.BoundedContexts.Authentication.Application.Commands.Invitation;
using Api.BoundedContexts.Authentication.Domain.Constants;
using Api.Tests.Constants;
using FluentAssertions;
using FluentValidation.Results;
using Xunit;

namespace Api.Tests.BoundedContexts.Administration.Application.Validators;

/// <summary>
/// #5333: an admin writes a user's name in three forms (create, edit, provision and invite, which the invitation CSV
/// goes through too). None of them takes a name with an «@»: it shows an address to other users. A name outside the
/// profile's ASCII pattern stays allowed: only the «@» goes.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Administration")]
[Trait("Issue", "5333")]
public class DisplayNameWithoutAddressValidatorTests
{
    public static TheoryData<string> NamesWithAnAddress => new()
    {
        "marta.rossi@vecchio.it",
        "Marta (marta.rossi@vecchio.it)",
        "DJ@Home.TV",
        "@SUM(1+1)*cmd|'/C calc'!A0",
    };

    public static TheoryData<string> NamesWithoutAnAddress => new() { "Marta Rossi", "José Ñúñez", "marta.rossi" };

    [Theory]
    [MemberData(nameof(NamesWithAnAddress))]
    public void CreateUser_RefusesANameWithAnAt(string name) =>
        ShouldRefuseTheName(new CreateUserCommandValidator().Validate(
            new CreateUserCommand("new@example.com", "Password123!", name)));

    [Theory]
    [MemberData(nameof(NamesWithoutAnAddress))]
    public void CreateUser_TakesANameWithoutAnAt(string name) =>
        ShouldTakeTheName(new CreateUserCommandValidator().Validate(
            new CreateUserCommand("new@example.com", "Password123!", name)));

    [Theory]
    [MemberData(nameof(NamesWithAnAddress))]
    public void UpdateUser_RefusesANameWithAnAt(string name) =>
        ShouldRefuseTheName(new UpdateUserCommandValidator().Validate(
            new UpdateUserCommand(Guid.NewGuid().ToString(), DisplayName: name)));

    [Theory]
    [MemberData(nameof(NamesWithoutAnAddress))]
    public void UpdateUser_TakesANameWithoutAnAt(string name) =>
        ShouldTakeTheName(new UpdateUserCommandValidator().Validate(
            new UpdateUserCommand(Guid.NewGuid().ToString(), DisplayName: name)));

    [Fact]
    public void UpdateUser_WithoutAName_LeavesItAlone() =>
        new UpdateUserCommandValidator().Validate(new UpdateUserCommand(Guid.NewGuid().ToString(), Role: "user"))
            .IsValid.Should().BeTrue();

    [Theory]
    [MemberData(nameof(NamesWithAnAddress))]
    public void ProvisionAndInvite_RefusesANameWithAnAt(string name) =>
        ShouldRefuseTheName(new ProvisionAndInviteUserCommandValidator().Validate(Provision(name)));

    [Theory]
    [MemberData(nameof(NamesWithoutAnAddress))]
    public void ProvisionAndInvite_TakesANameWithoutAnAt(string name) =>
        ShouldTakeTheName(new ProvisionAndInviteUserCommandValidator().Validate(Provision(name)));

    private static ProvisionAndInviteUserCommand Provision(string name) => new(
        Email: "invited@example.com",
        DisplayName: name,
        Role: "User",
        Tier: "Free",
        CustomMessage: null,
        ExpiresInDays: 7,
        InvitedByUserId: Guid.NewGuid());

    private static void ShouldRefuseTheName(ValidationResult result)
    {
        var errors = result.Errors.Where(e => e.PropertyName == "DisplayName").ToList();
        errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(DisplayNameWithoutAddress.Message);
    }

    private static void ShouldTakeTheName(ValidationResult result) =>
        result.Errors.Where(e => e.PropertyName == "DisplayName").Should().BeEmpty();
}
