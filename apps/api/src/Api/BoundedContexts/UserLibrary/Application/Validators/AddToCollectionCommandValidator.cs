using Api.BoundedContexts.UserLibrary.Application.Commands;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using FluentValidation;

namespace Api.BoundedContexts.UserLibrary.Application.Validators;

/// <summary>
/// Validator for AddToCollectionCommand.
/// Issue #4263: Phase 2 - Generic UserCollection System
/// </summary>
internal class AddToCollectionCommandValidator : AbstractValidator<AddToCollectionCommand>
{
    public AddToCollectionCommandValidator()
    {
        RuleFor(x => x.UserId)
            .NotEmpty()
            .WithMessage("User ID is required");

        RuleFor(x => x.EntityId)
            .NotEmpty()
            .WithMessage("Entity ID is required");

        RuleFor(x => x.EntityType)
            .IsInEnum()
            .WithMessage("Invalid entity type");

        // #5310: the column's width (user_collection_entries.notes, 500): 2000 let a longer note reach the insert,
        // which failed with a 500.
        RuleFor(x => x.Notes)
            .MaximumLength(500)
            .When(x => x.Notes != null)
            .WithMessage("Notes cannot exceed 500 characters");
    }
}
