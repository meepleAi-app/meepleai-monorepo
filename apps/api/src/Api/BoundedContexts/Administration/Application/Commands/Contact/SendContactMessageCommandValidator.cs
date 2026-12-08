using Api.BoundedContexts.Administration.Domain.Entities;
using Api.BoundedContexts.Administration.Domain.ValueObjects;
using FluentValidation;

namespace Api.BoundedContexts.Administration.Application.Commands.Contact;

/// <summary>
/// Validator for SendContactMessageCommand.
/// Ensures all fields are present and within acceptable lengths, and the subject is a key of the form.
/// </summary>
internal sealed class SendContactMessageCommandValidator : AbstractValidator<SendContactMessageCommand>
{
    public SendContactMessageCommandValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty()
            .WithMessage("Name is required")
            .MaximumLength(ContactMessage.NameMaxLength)
            .WithMessage($"Name cannot exceed {ContactMessage.NameMaxLength} characters");

        RuleFor(x => x.Email)
            .NotEmpty()
            .WithMessage("Email is required")
            .EmailAddress()
            .WithMessage("A valid email address is required")
            .MaximumLength(ContactMessage.EmailMaxLength)
            .WithMessage($"Email cannot exceed {ContactMessage.EmailMaxLength} characters");

        // #5266: the subject is a key of the drop-down. It used to be free text up to 200 characters.
        RuleFor(x => x.Subject)
            .NotEmpty()
            .WithMessage("Subject is required")
            .Must(ContactSubject.IsKnown)
            .WithMessage($"Subject must be one of: {string.Join(", ", ContactSubject.All)}");

        RuleFor(x => x.Message)
            .NotEmpty()
            .WithMessage("Message is required")
            .MaximumLength(ContactMessage.MessageMaxLength)
            .WithMessage($"Message cannot exceed {ContactMessage.MessageMaxLength} characters");
    }
}
