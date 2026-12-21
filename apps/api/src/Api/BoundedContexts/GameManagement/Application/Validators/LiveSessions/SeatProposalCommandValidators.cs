using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using FluentValidation;

namespace Api.BoundedContexts.GameManagement.Application.Validators.LiveSessions;

/// <summary>#5368: the answer to a seat proposal names a game and the caller.</summary>
internal sealed class AcceptLiveSeatProposalCommandValidator : AbstractValidator<AcceptLiveSeatProposalCommand>
{
    public AcceptLiveSeatProposalCommandValidator()
    {
        RuleFor(x => x.SessionId).NotEmpty().WithMessage("Session ID is required");
        RuleFor(x => x.UserId).NotEmpty().WithMessage("User ID is required");
    }
}

/// <summary>#5368: the answer to a seat proposal names a game and the caller.</summary>
internal sealed class DeclineLiveSeatProposalCommandValidator : AbstractValidator<DeclineLiveSeatProposalCommand>
{
    public DeclineLiveSeatProposalCommandValidator()
    {
        RuleFor(x => x.SessionId).NotEmpty().WithMessage("Session ID is required");
        RuleFor(x => x.UserId).NotEmpty().WithMessage("User ID is required");
    }
}
