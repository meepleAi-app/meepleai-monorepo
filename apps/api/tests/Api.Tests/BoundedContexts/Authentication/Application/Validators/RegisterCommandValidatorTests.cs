using Api.BoundedContexts.Authentication.Application.Commands;
using Api.BoundedContexts.Authentication.Application.Validators;
using FluentValidation.TestHelper;
using Xunit;
using Api.Tests.Constants;

namespace Api.Tests.BoundedContexts.Authentication.Application.Validators;

/// <summary>
/// Unit tests for RegisterCommandValidator.
/// Issue #1449: FluentValidation for Authentication CQRS pipeline
/// </summary>
[Trait("Category", TestCategories.Unit)]
public sealed class RegisterCommandValidatorTests
{
    private readonly RegisterCommandValidator _validator = new();

    [Fact]
    public void Should_Pass_When_All_Required_Fields_Are_Valid()
    {
        // Arrange
        var command = new RegisterCommand(
            Email: "test@example.com",
            Password: "ValidUnusualPwd123!",
            DisplayName: "Test User"
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldNotHaveAnyValidationErrors();
    }
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Should_Fail_When_Email_Is_Empty(string? email)
    {
        // Arrange
        var command = new RegisterCommand(
            Email: email!,
            Password: "ValidUnusualPwd123!",
            DisplayName: "Test User"
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Email)
            .WithErrorMessage("Email is required");
    }

    [Theory]
    [InlineData("notanemail")]
    [InlineData("@example.com")]
    [InlineData("test@")]
    public void Should_Fail_When_Email_Format_Is_Invalid(string email)
    {
        // Arrange
        var command = new RegisterCommand(
            Email: email,
            Password: "ValidUnusualPwd123!",
            DisplayName: "Test User"
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Email)
            .WithErrorMessage("Email must be a valid email address");
    }

    [Fact]
    public void Should_Fail_When_Email_Exceeds_Maximum_Length()
    {
        // Arrange
        var longEmail = new string('a', 250) + "@test.com";
        var command = new RegisterCommand(
            Email: longEmail,
            Password: "ValidUnusualPwd123!",
            DisplayName: "Test User"
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Email);
    }
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Should_Fail_When_Password_Is_Empty(string? password)
    {
        // Arrange
        var command = new RegisterCommand(
            Email: "test@example.com",
            Password: password!,
            DisplayName: "Test User"
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Password)
            .WithErrorMessage("Password is required");
    }

    [Theory]
    [InlineData("short")]
    [InlineData("1234567")]
    public void Should_Fail_When_Password_Is_Too_Short(string password)
    {
        // Arrange
        var command = new RegisterCommand(
            Email: "test@example.com",
            Password: password,
            DisplayName: "Test User"
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Password)
            .WithErrorMessage("Password must be at least 12 characters");
    }

    [Fact]
    public void Should_Fail_When_Password_Exceeds_Maximum_Length()
    {
        // Arrange
        var longPassword = new string('a', 130) + "A1!";
        var command = new RegisterCommand(
            Email: "test@example.com",
            Password: longPassword,
            DisplayName: "Test User"
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Password)
            .WithErrorMessage("Password must not exceed 128 characters");
    }

    [Theory]
    [InlineData("password123!", "Password must contain at least one uppercase letter")]
    [InlineData("PASSWORD123!", "Password must contain at least one lowercase letter")]
    [InlineData("PasswordTest!", "Password must contain at least one digit")]
    [InlineData("PasswordTest123", "Password must contain at least one special character")]
    public void Should_Fail_When_Password_Missing_Requirement(string password, string expectedError)
    {
        // Arrange
        var command = new RegisterCommand(
            Email: "test@example.com",
            Password: password,
            DisplayName: "Test User"
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Password)
            .WithErrorMessage(expectedError);
    }
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Should_Fail_When_DisplayName_Is_Empty(string? displayName)
    {
        // Arrange
        var command = new RegisterCommand(
            Email: "test@example.com",
            Password: "ValidUnusualPwd123!",
            DisplayName: displayName!
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.DisplayName)
            .WithErrorMessage("Display name is required");
    }

    [Fact]
    public void Should_Fail_When_DisplayName_Exceeds_Maximum_Length()
    {
        // Arrange
        var longName = new string('a', 101);
        var command = new RegisterCommand(
            Email: "test@example.com",
            Password: "ValidUnusualPwd123!",
            DisplayName: longName
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.DisplayName)
            .WithErrorMessage("Display name must not exceed 100 characters");
    }

    [Theory]
    [InlineData("Valid_Name")]
    [InlineData("Valid-Name")]
    [InlineData("Valid.Name")]
    [InlineData("Valid Name")]
    [InlineData("Valid123")]
    public void Should_Pass_When_DisplayName_Has_Valid_Characters(string displayName)
    {
        // Arrange
        var command = new RegisterCommand(
            Email: "test@example.com",
            Password: "ValidUnusualPwd123!",
            DisplayName: displayName
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldNotHaveValidationErrorFor(x => x.DisplayName);
    }

    // #5310: the rule of the profile, DisplayNameRule. The ASCII pattern it replaced refused all of these.
    [Theory]
    [MemberData(nameof(DisplayNameCases.Taken), MemberType = typeof(DisplayNameCases))]
    public void Should_Pass_When_DisplayName_Holds_Nothing_That_Does_Harm(string what, string displayName)
    {
        var command = new RegisterCommand(
            Email: "test@example.com",
            Password: "ValidUnusualPwd123!",
            DisplayName: displayName
        );

        var result = _validator.TestValidate(command);

        result.ShouldNotHaveValidationErrorFor(x => x.DisplayName);
        _ = what; // names the case in the test's display name
    }

    [Theory]
    [MemberData(nameof(DisplayNameCases.Refused), MemberType = typeof(DisplayNameCases))]
    public void Should_Fail_When_DisplayName_Holds_Something_That_Does_Harm(string what, string displayName, string refusal)
    {
        var command = new RegisterCommand(
            Email: "test@example.com",
            Password: "ValidUnusualPwd123!",
            DisplayName: displayName
        );

        var result = _validator.TestValidate(command);

        result.ShouldHaveValidationErrorFor(x => x.DisplayName).WithErrorMessage(refusal);
        _ = what; // names the case in the test's display name
    }

    [Theory]
    [InlineData("user")]
    [InlineData("editor")]
    [InlineData("USER")]
    [InlineData("EDITOR")]
    public void Should_Pass_When_Role_Is_Valid(string role)
    {
        // Arrange
        var command = new RegisterCommand(
            Email: "test@example.com",
            Password: "ValidUnusualPwd123!",
            DisplayName: "Test User",
            Role: role
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldNotHaveValidationErrorFor(x => x.Role);
    }

    [Fact]
    public void Should_Pass_When_Role_Is_Null()
    {
        // Arrange
        var command = new RegisterCommand(
            Email: "test@example.com",
            Password: "ValidUnusualPwd123!",
            DisplayName: "Test User",
            Role: null
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldNotHaveValidationErrorFor(x => x.Role);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("superadmin")]
    [InlineData("moderator")]
    [InlineData("guest")]
    public void Should_Fail_When_Role_Is_Invalid(string role)
    {
        // Arrange
        var command = new RegisterCommand(
            Email: "test@example.com",
            Password: "ValidUnusualPwd123!",
            DisplayName: "Test User",
            Role: role
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Role)
            .WithErrorMessage("Role must be one of: user, editor");
    }
    [Fact]
    public void Should_Fail_With_Multiple_Validation_Errors()
    {
        // Arrange
        var command = new RegisterCommand(
            Email: "invalidemail",
            Password: "weak",
            DisplayName: "A@B" // #5310: one character is a name; an «@» is not
        );

        // Act
        var result = _validator.TestValidate(command);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Email);
        result.ShouldHaveValidationErrorFor(x => x.Password);
        result.ShouldHaveValidationErrorFor(x => x.DisplayName);
    }
}
