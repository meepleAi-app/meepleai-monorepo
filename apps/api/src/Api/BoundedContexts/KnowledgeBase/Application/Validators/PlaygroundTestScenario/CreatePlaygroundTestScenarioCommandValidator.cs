using Api.BoundedContexts.KnowledgeBase.Application.Commands.PlaygroundTestScenario;
using FluentValidation;

namespace Api.BoundedContexts.KnowledgeBase.Application.Validators.PlaygroundTestScenario;

/// <summary>
/// Validator for CreatePlaygroundTestScenarioCommand.
/// Issue #4396: PlaygroundTestScenario Entity + CRUD
/// </summary>
internal sealed class CreatePlaygroundTestScenarioCommandValidator
    : AbstractValidator<CreatePlaygroundTestScenarioCommand>
{
    public CreatePlaygroundTestScenarioCommandValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Name is required")
            .MinimumLength(3).WithMessage("Name must be at least 3 characters")
            .MaximumLength(200).WithMessage("Name must not exceed 200 characters");

        RuleFor(x => x.Description)
            .NotEmpty().WithMessage("Description is required")
            .MaximumLength(2000).WithMessage("Description must not exceed 2000 characters");

        RuleFor(x => x.Category)
            .NotNull().WithMessage("Category is required")
            .IsInEnum().WithMessage("Invalid scenario category");

        RuleFor(x => x.Messages)
            .NotNull().WithMessage("Messages cannot be null")
            .Must(m => m != null && m.Count > 0).WithMessage("At least one message is required")
            .Must(m => m == null || m.Count <= 50).WithMessage("Cannot have more than 50 messages")
            // #5387: the user message is what the playground sends when the scenario runs; without one, the
            // scenario saves and every run gets the chat's 422.
            .Must(m => m == null || m.Count == 0 || m.Exists(ScenarioMessageValidator.IsUserMessage))
            .WithMessage("A scenario needs a user message, the one the playground sends when it runs");

        // #5387: a null element is refused here; the endpoint keeps it null for this rule instead of throwing.
        RuleForEach(x => x.Messages)
            .NotNull().WithMessage("A message cannot be null")
            .SetValidator(new ScenarioMessageValidator());

        RuleFor(x => x.CreatedBy)
            .NotEqual(Guid.Empty).WithMessage("CreatedBy is required");

        RuleFor(x => x.ExpectedOutcome)
            .MaximumLength(2000).WithMessage("Expected outcome must not exceed 2000 characters")
            .When(x => x.ExpectedOutcome != null);

        RuleFor(x => x.Tags)
            .Must(t => t == null || t.Count <= 20).WithMessage("Cannot have more than 20 tags");

        RuleForEach(x => x.Tags)
            .NotNull().WithMessage("A tag cannot be null")
            .MaximumLength(50).WithMessage("Tag must not exceed 50 characters")
            .When(x => x.Tags != null);
    }
}
