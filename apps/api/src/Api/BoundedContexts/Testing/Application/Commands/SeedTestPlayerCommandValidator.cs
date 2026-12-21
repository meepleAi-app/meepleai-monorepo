using Api.BoundedContexts.Authentication.Domain.Constants;
using Api.BoundedContexts.Testing.Infrastructure;
using FluentValidation;

namespace Api.BoundedContexts.Testing.Application.Commands;

internal sealed class SeedTestPlayerCommandValidator : AbstractValidator<SeedTestPlayerCommand>
{
    private static readonly HashSet<string> AllowedRoles = new(StringComparer.Ordinal)
    {
        "host", "player", "guest"
    };

    public SeedTestPlayerCommandValidator()
    {
        RuleFor(x => x.TestRunId)
            .NotEmpty()
            .Must(TestRunIdMetadata.IsValid)
            .WithMessage("TestRunId must match format e2e-{testId}-{epochMs}");

        RuleFor(x => x.GameNightId)
            .NotEqual(Guid.Empty);

        RuleFor(x => x.Role)
            .NotEmpty()
            .Must(r => AllowedRoles.Contains(r))
            .WithMessage($"Role must be one of: {string.Join(", ", AllowedRoles)}");

        RuleFor(x => x.DisplayName)
            .NotEmpty()
            .When(x => x.Role is "guest");

        // #5383: a «player» is a user, and their name is the profile's (users.DisplayName), which holds no «@»
        // (DisplayNameWithoutAddress, #5333). A «guest» stays free: it stands for RespondedByName, the text a guest
        // types when answering an invitation.
        RuleFor(x => x.DisplayName)
            .Must(DisplayNameWithoutAddress.Holds)
            .WithMessage(DisplayNameWithoutAddress.Message)
            .When(x => x.Role is "player");
    }
}
