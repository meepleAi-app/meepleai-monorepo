using FluentValidation;

namespace Api.BoundedContexts.Authentication.Application.Commands.UserProfile;

/// <summary>
/// Validator for SaveUserInterestsCommand.
/// Issue #124: Invitation system onboarding wizard.
/// </summary>
/// <remarks>
/// #5385: once the repository wrote the list, nothing bounded what reached the column. Now each interest is one of
/// <see cref="AllowedInterests"/>, at most once, ignoring case as the allowed check does: the onboarding sends the ids in
/// lowercase, so "Strategy" and "strategy" are the same interest. Without duplicates a valid list cannot be longer than
/// the allowed one (<see cref="MaxInterests"/>); a longer list gets the cap's error alone, and its items are not checked.
/// </remarks>
internal sealed class SaveUserInterestsCommandValidator : AbstractValidator<SaveUserInterestsCommand>
{
    internal static readonly string[] AllowedInterests =
    {
        "Strategy", "Party", "Cooperative", "Family", "Thematic",
        "Abstract", "Card", "Dice", "Miniatures"
    };

    /// <summary>The longest valid list: each allowed interest once. The cap and the per-item rule both read it.</summary>
    internal static readonly int MaxInterests = AllowedInterests.Length;

    public SaveUserInterestsCommandValidator()
    {
        RuleFor(x => x.UserId)
            .NotEqual(Guid.Empty)
            .WithMessage("UserId is required");

        RuleFor(x => x.Interests)
            .NotNull()
            .WithMessage("Interests list is required");

        RuleFor(x => x.Interests)
            .Must(interests => interests.Count <= MaxInterests)
            .WithMessage($"At most {MaxInterests} interests")
            .Must(HasNoDuplicate)
            .WithMessage("Each interest can be chosen once")
            .When(x => x.Interests is not null);

        // Each item only under the cap: a longer list is refused as a whole, with the cap's error alone, and its items
        // are not walked.
        RuleForEach(x => x.Interests)
            .Must(interest => AllowedInterests.Contains(interest, StringComparer.OrdinalIgnoreCase))
            .WithMessage(interest => $"Interest '{{PropertyValue}}' is not valid. Allowed: {string.Join(", ", AllowedInterests)}")
            .When(x => x.Interests is not null && x.Interests.Count <= MaxInterests);
    }

    private static bool HasNoDuplicate(List<string> interests) =>
        interests.Distinct(StringComparer.OrdinalIgnoreCase).Count() == interests.Count;
}
