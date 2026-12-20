using Api.BoundedContexts.AgentMemory.Application.Commands;
using Api.BoundedContexts.AgentMemory.Domain.Models;
using FluentValidation;

namespace Api.BoundedContexts.AgentMemory.Application.Validators;

/// <summary>
/// Validates <see cref="AddMemoryNoteCommand"/> inputs.
/// </summary>
internal sealed class AddMemoryNoteCommandValidator : AbstractValidator<AddMemoryNoteCommand>
{
    public AddMemoryNoteCommandValidator()
    {
        RuleFor(x => x.GameId)
            .NotEmpty()
            .WithMessage("Game ID is required");

        RuleFor(x => x.OwnerId)
            .NotEmpty()
            .WithMessage("Owner ID is required");

        RuleFor(x => x.Content)
            .NotEmpty()
            .WithMessage("Content is required")
            .MaximumLength(GameMemoryLimits.MaxNoteLength)
            .WithMessage($"Content cannot exceed {GameMemoryLimits.MaxNoteLength} characters");
    }
}
