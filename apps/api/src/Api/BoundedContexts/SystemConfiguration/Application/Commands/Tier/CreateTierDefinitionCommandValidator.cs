using Api.BoundedContexts.DocumentProcessing.Infrastructure.Configuration;
using Api.BoundedContexts.SystemConfiguration.Domain.Entities;
using FluentValidation;
using Microsoft.Extensions.Options;

namespace Api.BoundedContexts.SystemConfiguration.Application.Commands.Tier;

internal sealed class CreateTierDefinitionCommandValidator : AbstractValidator<CreateTierDefinitionCommand>
{
    public CreateTierDefinitionCommandValidator(IOptions<PdfProcessingOptions> pdfOptions)
    {
        ArgumentNullException.ThrowIfNull(pdfOptions);
        var maxFileSizeBytes = pdfOptions.Value.MaxFileSizeBytes;

        // #5252: le lunghezze sono quelle delle colonne (TierDefinition.*MaxLength): oltre, il
        // salvataggio falliva in Postgres e la risposta era un 500 che non nominava il campo.
        RuleFor(x => x.Name)
            .NotEmpty()
            .WithMessage("Name is required")
            .MaximumLength(TierDefinition.NameMaxLength)
            .WithMessage($"Name must not exceed {TierDefinition.NameMaxLength} characters");

        RuleFor(x => x.DisplayName)
            .NotEmpty()
            .WithMessage("DisplayName is required")
            // #4387: quanto la colonna display_name: oltre, il salvataggio fallirebbe con un 500.
            .MaximumLength(TierDefinition.DisplayNameMaxLength)
            .WithMessage($"DisplayName must not exceed {TierDefinition.DisplayNameMaxLength} characters");

        RuleFor(x => x.Limits)
            .NotNull()
            .WithMessage("Limits is required");

        // #4212: a client that omits the field sends 0. Named here so the caller learns which
        // field is wrong; the domain would reject it too, but as a 400 that names nothing.
        RuleFor(x => x.Limits!.MaxLibraryGames)
            .GreaterThanOrEqualTo(1)
            .WithMessage("MaxLibraryGames must be at least 1")
            .When(x => x.Limits is not null);

        // #4449: a plan's PDF size is a commercial cap under the technical limit, not a second
        // limit above it. A larger value would promise uploads that every upload path refuses.
        RuleFor(x => x.Limits!.MaxPdfSizeBytes)
            .LessThanOrEqualTo(maxFileSizeBytes)
            .WithMessage($"MaxPdfSizeBytes must not exceed the PDF size limit ({maxFileSizeBytes} bytes, {PdfSizeLimit.Describe(maxFileSizeBytes)})")
            .When(x => x.Limits is not null);

        RuleFor(x => x.LlmModelTier)
            .NotEmpty()
            .WithMessage("LlmModelTier is required")
            .MaximumLength(TierDefinition.LlmModelTierMaxLength)
            .WithMessage($"LlmModelTier must not exceed {TierDefinition.LlmModelTierMaxLength} characters");
    }
}
