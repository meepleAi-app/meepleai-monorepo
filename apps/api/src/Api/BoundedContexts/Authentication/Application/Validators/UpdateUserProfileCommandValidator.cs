using Api.BoundedContexts.Authentication.Application.Commands;
using Api.BoundedContexts.Authentication.Domain.Constants;
using FluentValidation;

namespace Api.BoundedContexts.Authentication.Application.Validators;

/// <summary>
/// Validator for UpdateUserProfileCommand.
/// Ensures user ID is provided and optional fields have proper format and length.
/// </summary>
internal sealed class UpdateUserProfileCommandValidator : AbstractValidator<UpdateUserProfileCommand>
{
    public UpdateUserProfileCommandValidator()
    {
        RuleFor(x => x.UserId)
            .NotEmpty()
            .WithMessage("User ID is required");

        // #5310: an empty name, or one of spaces only, leaves the name as it is (the handler skips it), so the rule
        // judges only a name that will be stored.
        RuleFor(x => x.DisplayName)
            .Must(DisplayNameRule.FitsLength)
            .WithMessage(DisplayNameRule.TooLongMessage)
            .Must(DisplayNameWithoutAddress.Holds)
            .WithMessage(DisplayNameWithoutAddress.Message)
            .Must(DisplayNameRule.HasNoInvisibleCharacter)
            .WithMessage(DisplayNameRule.InvisibleCharacterMessage)
            .Must(DisplayNameRule.HasAVisibleCharacter)
            .WithMessage(DisplayNameRule.NothingVisibleMessage)
            .Must(DisplayNameRule.HasNoMarkup)
            .WithMessage(DisplayNameRule.MarkupMessage)
            .When(x => !string.IsNullOrWhiteSpace(x.DisplayName));

        RuleFor(x => x.Email)
            .EmailAddress()
            .WithMessage("Email must be a valid email address")
            .MaximumLength(255)
            .WithMessage("Email must not exceed 255 characters")
            .When(x => x.Email != null);

        // #5449: whether the password is needed is the handler's to say, since it depends on the account. The bound only
        // keeps a pasted page out of the password hash.
        RuleFor(x => x.CurrentPassword)
            .MaximumLength(256)
            .WithMessage("Current password must not exceed 256 characters")
            .When(x => x.CurrentPassword != null);

        RuleFor(x => x.AvatarUrl)
            .MaximumLength(2048)
            .WithMessage("Avatar URL must not exceed 2048 characters")
            .Must(url => Uri.TryCreate(url, UriKind.Absolute, out _))
            .WithMessage("Avatar URL must be a valid absolute URL")
            .When(x => x.AvatarUrl != null);

        RuleFor(x => x.Bio)
            .MaximumLength(500)
            .WithMessage("Bio must not exceed 500 characters")
            .When(x => x.Bio != null);
    }
}
