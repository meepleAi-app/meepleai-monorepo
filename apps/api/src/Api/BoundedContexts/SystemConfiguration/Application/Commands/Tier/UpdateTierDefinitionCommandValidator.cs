using Api.BoundedContexts.DocumentProcessing.Infrastructure.Configuration;
using Api.BoundedContexts.SystemConfiguration.Domain.Entities;
using FluentValidation;
using Microsoft.Extensions.Options;

namespace Api.BoundedContexts.SystemConfiguration.Application.Commands.Tier;

internal sealed class UpdateTierDefinitionCommandValidator : AbstractValidator<UpdateTierDefinitionCommand>
{
    public UpdateTierDefinitionCommandValidator(IOptions<PdfProcessingOptions> pdfOptions)
    {
        ArgumentNullException.ThrowIfNull(pdfOptions);
        var maxFileSizeBytes = pdfOptions.Value.MaxFileSizeBytes;

        // #5252: in modifica il nome è la chiave della rotta; uno più lungo della colonna non può
        // esistere, quindi si rifiuta con lo stesso limite invece di cercarlo.
        RuleFor(x => x.Name)
            .NotEmpty()
            .WithMessage("Name is required")
            .MaximumLength(TierDefinition.NameMaxLength)
            .WithMessage($"Name must not exceed {TierDefinition.NameMaxLength} characters");

        // #4387: il gestore applica il nome. Uno vuoto lo rifiuterebbe anche il dominio, ma con un
        // 400 che non nomina il campo.
        RuleFor(x => x.DisplayName)
            .Must(displayName => !string.IsNullOrWhiteSpace(displayName))
            .WithMessage("DisplayName must not be empty")
            // #4387: quanto la colonna display_name: oltre, il salvataggio fallirebbe con un 500.
            .MaximumLength(TierDefinition.DisplayNameMaxLength)
            .WithMessage($"DisplayName must not exceed {TierDefinition.DisplayNameMaxLength} characters")
            .When(x => x.DisplayName is not null);

        // #5252: quanto la colonna llm_model_tier. Nessuno legge il valore per scegliere un modello
        // (solo DTO e il form dell'admin, testo libero), quindi basta la lunghezza, non un elenco.
        RuleFor(x => x.LlmModelTier)
            .MaximumLength(TierDefinition.LlmModelTierMaxLength)
            .WithMessage($"LlmModelTier must not exceed {TierDefinition.LlmModelTierMaxLength} characters")
            .When(x => x.LlmModelTier is not null);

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
    }
}
