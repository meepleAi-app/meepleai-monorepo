using FluentValidation;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Commands;

/// <summary>
/// Validator for ImportGameFromBggCommand.
/// Ensures BggId is a valid positive integer and UserId, when given, is not empty.
/// </summary>
public class ImportGameFromBggCommandValidator : AbstractValidator<ImportGameFromBggCommand>
{
    public ImportGameFromBggCommandValidator()
    {
        RuleFor(x => x.BggId)
            .GreaterThan(0)
            .WithMessage("BGG ID must be a positive integer");

        // #5515: null è il sistema (la coda d'import di un admin che ha cancellato l'account). Guid.Empty non è nessuno.
        RuleFor(x => x.UserId)
            .NotEqual(Guid.Empty)
            .WithMessage("User ID cannot be empty");
    }
}
