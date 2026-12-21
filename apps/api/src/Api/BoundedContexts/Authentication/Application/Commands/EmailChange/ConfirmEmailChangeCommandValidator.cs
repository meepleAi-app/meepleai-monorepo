using FluentValidation;

namespace Api.BoundedContexts.Authentication.Application.Commands.EmailChange;

/// <summary>#5449: a token is 43 base64url characters; the bound only keeps a pasted page out of the hash.</summary>
internal sealed class ConfirmEmailChangeCommandValidator : AbstractValidator<ConfirmEmailChangeCommand>
{
    public const int MaxTokenLength = 256;

    public ConfirmEmailChangeCommandValidator()
    {
        RuleFor(x => x.Token).NotEmpty().MaximumLength(MaxTokenLength);
    }
}
