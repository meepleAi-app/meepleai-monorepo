using Api.BoundedContexts.AgentMemory.Application.Commands;
using Api.BoundedContexts.AgentMemory.Domain.Models;
using FluentValidation;

namespace Api.BoundedContexts.AgentMemory.Application.Validators;

/// <summary>
/// Validates <see cref="AddGlossaryEntryCommand"/> inputs. #5421: there was none, so an entry could be as long as Kestrel
/// lets a body be. The limits are the domain's (<see cref="GameMemoryLimits"/>); here they give a 422 per field. Term and
/// definition are measured as the domain stores them, after the trim, so a trailing newline from a paste is not refused.
/// </summary>
internal sealed class AddGlossaryEntryCommandValidator : AbstractValidator<AddGlossaryEntryCommand>
{
    public AddGlossaryEntryCommandValidator()
    {
        RuleFor(x => x.GameId)
            .NotEmpty()
            .WithMessage("Game ID is required");

        RuleFor(x => x.OwnerId)
            .NotEmpty()
            .WithMessage("Owner ID is required");

        RuleFor(x => x.Term)
            .NotEmpty()
            .WithMessage("Term is required")
            .Must(term => term is null || term.Trim().Length <= GameMemoryLimits.MaxTermLength)
            .WithMessage($"Term cannot exceed {GameMemoryLimits.MaxTermLength} characters");

        RuleFor(x => x.Definition)
            .NotEmpty()
            .WithMessage("Definition is required")
            .Must(definition => definition is null || definition.Trim().Length <= GameMemoryLimits.MaxDefinitionLength)
            .WithMessage($"Definition cannot exceed {GameMemoryLimits.MaxDefinitionLength} characters");

        RuleFor(x => x.Language)
            .NotEmpty()
            .WithMessage("Language is required")
            .MaximumLength(GameMemoryLimits.MaxLanguageLength)
            .WithMessage($"Language cannot exceed {GameMemoryLimits.MaxLanguageLength} characters");
    }
}
