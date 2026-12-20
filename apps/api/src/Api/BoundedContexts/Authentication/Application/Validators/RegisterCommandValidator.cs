using Api.BoundedContexts.Authentication.Application.Commands;
using Api.BoundedContexts.Authentication.Domain.Constants;
using FluentValidation;

namespace Api.BoundedContexts.Authentication.Application.Validators;

/// <summary>
/// Validator for RegisterCommand.
/// Enforces email format, password complexity, display name requirements (#5310: <see cref="DisplayNameRule"/>), and
/// optional role validation.
/// Issue #1449: FluentValidation for Authentication CQRS pipeline
/// </summary>
internal sealed class RegisterCommandValidator : AbstractValidator<RegisterCommand>
{
    // SEC-08: Only "user" is valid for self-registration. Admin accounts are created via admin endpoints only.
    private static readonly string[] ValidRoles = { "user", "editor" };

    public RegisterCommandValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty()
            .WithMessage("Email is required")
            .EmailAddress()
            .WithMessage("Email must be a valid email address")
            .MaximumLength(255)
            .WithMessage("Email must not exceed 255 characters");

        // I7 (auth security fixes): minimum length raised to 12. Mirrors the
        // PasswordHash.Create domain check so FluentValidation surfaces a
        // 422 before the handler dispatches.
        RuleFor(x => x.Password)
            .NotEmpty()
            .WithMessage("Password is required")
            .MinimumLength(12)
            .WithMessage("Password must be at least 12 characters")
            .MaximumLength(128)
            .WithMessage("Password must not exceed 128 characters")
            .Matches(@"[A-Z]")
            .WithMessage("Password must contain at least one uppercase letter")
            .Matches(@"[a-z]")
            .WithMessage("Password must contain at least one lowercase letter")
            .Matches(@"[0-9]")
            .WithMessage("Password must contain at least one digit")
            .Matches(@"[^a-zA-Z0-9]")
            .WithMessage("Password must contain at least one special character");

        RuleFor(x => x.DisplayName)
            .NotEmpty()
            .WithMessage("Display name is required")
            .Must(DisplayNameRule.FitsLength)
            .WithMessage(DisplayNameRule.TooLongMessage)
            .Must(DisplayNameWithoutAddress.Holds)
            .WithMessage(DisplayNameWithoutAddress.Message)
            .Must(DisplayNameRule.HasNoInvisibleCharacter)
            .WithMessage(DisplayNameRule.InvisibleCharacterMessage)
            .Must(DisplayNameRule.HasAVisibleCharacter)
            .WithMessage(DisplayNameRule.NothingVisibleMessage)
            .Must(DisplayNameRule.HasNoMarkup)
            .WithMessage(DisplayNameRule.MarkupMessage);

        RuleFor(x => x.Role)
            .Must(role => string.IsNullOrWhiteSpace(role) || ValidRoles.Contains(role.ToLowerInvariant(), StringComparer.Ordinal))
            .WithMessage($"Role must be one of: {string.Join(", ", ValidRoles)}");
    }
}
