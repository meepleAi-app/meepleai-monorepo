using FluentValidation;
using MediatR;

namespace Api.BoundedContexts.GameManagement.Application.Commands;

/// <summary>
/// Session Flow v2.1 — Plan 1bis T3.
/// Completes an in-progress ad-hoc game night: cascade-finalizes all
/// non-finalized sessions, marks GameNightSession links as Completed,
/// transitions the GameNightEvent to Completed, and emits diary events.
/// </summary>
public sealed record CompleteGameNightCommand(
    Guid GameNightEventId,
    Guid UserId
) : IRequest<CompleteGameNightResult>;

/// <summary>
/// #5515 (D1a): the same «Concludi serata», done by the system for a night whose organizer is deleting their account.
/// Open sittings are finalized and their links closed, the night becomes Completed, the diary keeps its entries (with no
/// author), and nobody is notified: what <see cref="CompleteGameNightCommand"/> does, without the organizer check.
/// </summary>
/// <remarks>
/// Internal, and no route sends it (<c>SystemPathCommandsAreNotRoutedArchitectureTests</c>): only
/// <c>CloseDepartingOrganizerGameNightsCommand</c>, from the two account deletions.
/// </remarks>
internal sealed record CompleteGameNightBySystemCommand(Guid GameNightEventId) : IRequest<CompleteGameNightResult>;

internal sealed class CompleteGameNightBySystemCommandValidator : AbstractValidator<CompleteGameNightBySystemCommand>
{
    public CompleteGameNightBySystemCommandValidator()
    {
        RuleFor(x => x.GameNightEventId).NotEmpty();
    }
}

/// <summary>
/// Result of a <see cref="CompleteGameNightCommand"/> execution.
/// </summary>
public sealed record CompleteGameNightResult(
    Guid GameNightEventId,
    int SessionCount,
    int FinalizedSessionCount,
    int DurationSeconds);

public sealed class CompleteGameNightCommandValidator : AbstractValidator<CompleteGameNightCommand>
{
    public CompleteGameNightCommandValidator()
    {
        RuleFor(x => x.GameNightEventId).NotEmpty();
        RuleFor(x => x.UserId).NotEmpty();
    }
}
