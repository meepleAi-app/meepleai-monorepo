using FluentValidation;
using MediatR;

namespace Api.BoundedContexts.SessionTracking.Application.Commands;

/// <summary>
/// #5515: the finalize of a tracking session that the system does, not a user. <see cref="FinalizeSessionCommand"/> has
/// an IDOR guard (the caller must be the owner or a participant), and the night's own completion used to get past it by
/// passing the owner as the caller, or the organizer when the owner's account was gone. A night whose organizer deleted
/// their account has nobody left to pass: this command has no caller, and no guard.
/// </summary>
/// <remarks>
/// <para>
/// Internal, and no route sends it (<c>SystemPathCommandsAreNotRoutedArchitectureTests</c>): who may finalize was
/// decided by whoever sends it — the organizer check of <c>CompleteGameNightSessionCommandHandler</c>, or the account
/// deletion. Everything else is <see cref="FinalizeSessionCommand"/>'s: the same handler, the same rules on the ranks.
/// </para>
/// </remarks>
internal sealed record FinalizeSessionBySystemCommand(
    Guid SessionId,
    Dictionary<Guid, int> FinalRanks,
    bool NoWinner = false
) : IRequest<FinalizeSessionResult>;

/// <summary>The rules of <see cref="FinalizeSessionCommandValidator"/>, without the caller.</summary>
internal sealed class FinalizeSessionBySystemCommandValidator : AbstractValidator<FinalizeSessionBySystemCommand>
{
    public FinalizeSessionBySystemCommandValidator()
    {
        RuleFor(x => x.SessionId)
            .NotEmpty()
            .WithMessage("SessionId is required");

        RuleFor(x => x.FinalRanks)
            .NotEmpty()
            .WithMessage("FinalRanks required")
            .Must(FinalizeSessionCommandValidator.IsCompetitionRanking)
            .WithMessage("Ranks must start at 1; tied players share a rank and the next rank skips the places they took (1, 1, 3)");
    }
}
