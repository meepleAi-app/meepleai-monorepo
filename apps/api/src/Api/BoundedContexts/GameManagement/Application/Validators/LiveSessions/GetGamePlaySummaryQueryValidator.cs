using Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;
using FluentValidation;

namespace Api.BoundedContexts.GameManagement.Application.Validators.LiveSessions;

/// <summary>
/// Validator for <see cref="GetGamePlaySummaryQuery"/>. #5315: il riepilogo è di un gioco, del catalogo o privato:
/// esattamente uno dei due, come la partita stessa (il dominio vieta i due insieme).
/// </summary>
internal sealed class GetGamePlaySummaryQueryValidator : AbstractValidator<GetGamePlaySummaryQuery>
{
    public GetGamePlaySummaryQueryValidator()
    {
        RuleFor(x => x.UserId)
            .NotEmpty()
            .WithMessage("User ID is required");

        RuleFor(x => x.GameId)
            .NotNull()
            .When(x => x.PrivateGameId is null)
            .WithMessage("A catalog game or a private game is required");

        RuleFor(x => x.PrivateGameId)
            .Null()
            .When(x => x.GameId.HasValue)
            .WithMessage("A summary is for a catalog game or for a private game, not both");

        RuleFor(x => x.GameId)
            .NotEqual(Guid.Empty)
            .When(x => x.GameId.HasValue)
            .WithMessage("Game ID cannot be empty");

        RuleFor(x => x.PrivateGameId)
            .NotEqual(Guid.Empty)
            .When(x => x.PrivateGameId.HasValue)
            .WithMessage("Private game ID cannot be empty");
    }
}
