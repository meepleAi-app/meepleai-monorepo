using FluentValidation;

namespace Api.BoundedContexts.Authentication.Application.Commands.EmailChange;

/// <summary>#5449: the same bound as <see cref="ConfirmEmailChangeCommandValidator"/>.</summary>
internal sealed class CancelEmailChangeCommandValidator : AbstractValidator<CancelEmailChangeCommand>
{
    public CancelEmailChangeCommandValidator()
    {
        RuleFor(x => x.Token).NotEmpty().MaximumLength(ConfirmEmailChangeCommandValidator.MaxTokenLength);
    }
}
