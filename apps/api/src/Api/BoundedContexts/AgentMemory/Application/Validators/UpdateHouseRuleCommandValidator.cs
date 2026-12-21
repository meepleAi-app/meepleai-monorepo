using Api.BoundedContexts.AgentMemory.Application.Commands;
using Api.SharedKernel.Domain.Validation;
using FluentValidation;

namespace Api.BoundedContexts.AgentMemory.Application.Validators;

/// <summary>
/// Validates <see cref="UpdateHouseRuleCommand"/> inputs (#1464). Mirrors the
/// AddHouseRuleCommandValidator caps, so an over-long rule gets the pipeline's 422.
/// </summary>
/// <remarks>
/// #5386: the domain checks the same limit (<see cref="HouseRuleLimits"/>), and the count and total the validator cannot
/// see without reading the memory.
/// </remarks>
internal sealed class UpdateHouseRuleCommandValidator : AbstractValidator<UpdateHouseRuleCommand>
{
    public UpdateHouseRuleCommandValidator()
    {
        RuleFor(x => x.GameId).NotEmpty().WithMessage("Game ID is required");
        RuleFor(x => x.OwnerId).NotEmpty().WithMessage("Owner ID is required");
        RuleFor(x => x.RuleId).NotEmpty().WithMessage("Rule ID is required");
        RuleFor(x => x.Description)
            .NotEmpty().WithMessage("Description is required")
            .MaximumLength(HouseRuleLimits.MaxLength)
            .WithMessage($"Description cannot exceed {HouseRuleLimits.MaxLength} characters");
    }
}
