using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.SharedKernel.Domain.Validation;
using FluentValidation;

namespace Api.BoundedContexts.GameManagement.Application.Validators.LiveSessions;

/// <summary>
/// Validator for CreateLiveSessionCommand.
/// Issue #4749: CQRS validation for live sessions.
/// </summary>
internal sealed class CreateLiveSessionCommandValidator : AbstractValidator<CreateLiveSessionCommand>
{
    /// <summary>
    /// #5315: un colore per giocatore, e i colori sono dieci. È lo stesso tetto con cui il gestore tronca il
    /// roster di una serata.
    /// </summary>
    private static readonly int MaxInitialPlayers = Enum.GetValues<PlayerColor>().Length;

    public CreateLiveSessionCommandValidator()
    {
        RuleFor(x => x.UserId)
            .NotEmpty()
            .WithMessage("User ID is required");

        RuleFor(x => x.GameName)
            .NotEmpty()
            .WithMessage("Game name is required")
            .MaximumLength(255)
            .WithMessage("Game name cannot exceed 255 characters");

        RuleFor(x => x.Visibility)
            .IsInEnum()
            .WithMessage("Invalid visibility value");

        RuleFor(x => x.GroupId)
            .NotEmpty()
            .When(x => x.Visibility == PlayRecordVisibility.Group)
            .WithMessage("GroupId is required when visibility is Group");

        RuleFor(x => x.AgentMode)
            .IsInEnum()
            .WithMessage("Invalid agent mode value");

        RuleFor(x => x.ScoringDimensions)
            .Must(dims => dims == null || dims.Count > 0)
            .WithMessage("Scoring dimensions cannot be empty if provided")
            .Must(dims => dims == null || dims.Count <= 10)
            .WithMessage("Maximum 10 scoring dimensions allowed");

        // #5315: un gioco del catalogo o un gioco privato, non entrambi (il dominio dice lo stesso).
        RuleFor(x => x.PrivateGameId)
            .Null()
            .When(x => x.GameId.HasValue)
            .WithMessage("A session is played on a catalog game or on a private game, not both");

        RuleFor(x => x.PrivateGameId)
            .NotEqual(Guid.Empty)
            .When(x => x.PrivateGameId.HasValue)
            .WithMessage("Private game ID cannot be empty");

        // #5315: il roster del foglio «Chi gioca?», che arriva dalla richiesta HTTP. Il roster di una serata (chi
        // adotta una sessione di tracciamento) lo compone il server, e il gestore lo tronca alla tavolozza invece
        // di rifiutare l'avvio (#4752): questi limiti non valgono per lui.
        When(x => x.ExistingTrackingSessionId is null && x.InitialPlayers is not null, () =>
        {
            RuleFor(x => x.InitialPlayers)
                .Must(players => players!.Count <= MaxInitialPlayers)
                .WithMessage($"At most {MaxInitialPlayers} players can be seated");

            RuleForEach(x => x.InitialPlayers)
                .NotNull()
                .WithMessage("Player is required")
                .ChildRules(player =>
                {
                    // Il dominio toglie gli spazi attorno prima di misurare il nome, e qui lo stesso.
                    player.RuleFor(p => p.DisplayName)
                        .NotEmpty()
                        .WithMessage("Player name is required")
                        .Must(name => name is null || name.Trim().Length <= PlayerNameLimit.MaxLength)
                        .WithMessage($"Player name cannot exceed {PlayerNameLimit.MaxLength} characters");

                    player.RuleFor(p => p.UserId)
                        .NotEqual(Guid.Empty)
                        .When(p => p.UserId.HasValue)
                        .WithMessage("Player user ID cannot be empty");
                });
        });
    }
}
