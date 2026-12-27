using Api.SharedKernel.Application.Interfaces;
using FluentValidation;

namespace Api.BoundedContexts.GameManagement.Application.Commands.GameNights;

/// <summary>
/// Command to complete the currently in-progress game session within a game night.
/// </summary>
/// <param name="GameNightId">The night.</param>
/// <param name="WinnerId">The tracking participant who won, or null for no winner.</param>
/// <param name="UserId">The caller: the organizer.</param>
/// <param name="FinalRanks">
/// #4780: the ranks of the live game, by tracking participant id, when the game ends from the live. Null when the
/// organizer completes it from the night: the winner is 1 and the others follow in join order.
/// </param>
internal record CompleteGameNightSessionCommand(
    Guid GameNightId,
    Guid? WinnerId,
    Guid UserId,
    IReadOnlyDictionary<Guid, int>? FinalRanks = null
) : ICommand;

/// <summary>
/// #5515: the same completion, done by the system and not by the organizer: the follow-up of a live game that ended
/// (<see cref="CompleteNightLinkForLiveSessionCommand"/>), which the departing user's account deletion sends too. It used
/// to send <see cref="CompleteGameNightSessionCommand"/> with the organizer as the caller, which a night whose organizer
/// deleted their account cannot do.
/// </summary>
/// <remarks>
/// Internal, and no route sends it (<c>SystemPathCommandsAreNotRoutedArchitectureTests</c>): the live game was ended by
/// one of its players, whom the live endpoint already checked, or by the deletion of its creator's account.
/// </remarks>
internal sealed record CompleteGameNightSessionBySystemCommand(
    Guid GameNightId,
    Guid? WinnerId,
    IReadOnlyDictionary<Guid, int>? FinalRanks = null
) : ICommand;

internal sealed class CompleteGameNightSessionBySystemCommandValidator
    : AbstractValidator<CompleteGameNightSessionBySystemCommand>
{
    public CompleteGameNightSessionBySystemCommandValidator()
    {
        RuleFor(x => x.GameNightId).NotEmpty();
    }
}

internal sealed class CompleteGameNightSessionCommandValidator : AbstractValidator<CompleteGameNightSessionCommand>
{
    public CompleteGameNightSessionCommandValidator()
    {
        RuleFor(x => x.GameNightId).NotEmpty();
        RuleFor(x => x.UserId).NotEmpty();
    }
}
