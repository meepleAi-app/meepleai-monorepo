using FluentValidation;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Commands.SetGameTint;

/// <remarks>
/// Oggi il pipeline non esegue i validator dei comandi senza risposta (#5310): la tinta fuori elenco la
/// ferma <c>SharedGame.SetTintOverride</c>. Questo validator resta, e conta quando #5310 sarà chiusa.
/// </remarks>
internal sealed class SetGameTintCommandValidator : AbstractValidator<SetGameTintCommand>
{
    public SetGameTintCommandValidator()
    {
        RuleFor(x => x.SharedGameId)
            .NotEmpty()
            .WithMessage("SharedGameId is required");

        // L'enum, non una stringa: IsInEnum su una stringa rifiuta sempre (#5037). Un intero fuori
        // elenco arriva qui come GameTint non definito, e si ferma qui.
        RuleFor(x => x.Tint)
            .IsInEnum()
            .When(x => x.Tint.HasValue)
            .WithMessage("Tint must be one of the eight game tints, or null for automatic");
    }
}
