using FluentValidation;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Commands.ApplyBggPackageCover;

/// <summary>#5452 — il comando del seed accetta solo una chiave del prefisso delle copertine BGG.</summary>
internal sealed class ApplyBggPackageCoverCommandValidator : AbstractValidator<ApplyBggPackageCoverCommand>
{
    public ApplyBggPackageCoverCommandValidator()
    {
        RuleFor(x => x.GameId).NotEqual(Guid.Empty).WithMessage("GameId is required");
        RuleFor(x => x.AdminId).NotEqual(Guid.Empty).WithMessage("AdminId is required");
        RuleFor(x => x.BggCoverKey)
            .NotEmpty()
            .Must(key => key is not null && key.StartsWith("bgg-covers/", StringComparison.Ordinal))
            .WithMessage("BggCoverKey must be a key under bgg-covers/");
    }
}
