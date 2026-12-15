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
/// the allowed one; the cap is what keeps a longer list from being checked item by item.
/// </remarks>
internal sealed class SaveUserInterestsCommandValidator : AbstractValidator<SaveUserInterestsCommand>
{
    internal static readonly string[] AllowedInterests =
    {
        "Strategy", "Party", "Cooperative", "Family", "Thematic",
        "Abstract", "Card", "Dice", "Miniatures"
    };

    public SaveUserInterestsCommandValidator()
    {
        RuleFor(x => x.UserId)
            .NotEqual(Guid.Empty)
            .WithMessage("UserId is required");

        RuleFor(x => x.Interests)
            .NotNull()
            .WithMessage("Interests list is required");

        RuleFor(x => x.Interests)
            .Must(interests => interests.Count <= AllowedInterests.Length)
            .WithMessage($"At most {AllowedInterests.Length} interests")
            .Must(HasNoDuplicate)
            .WithMessage("Each interest can be chosen once")
            .When(x => x.Interests is not null);

        // Each item only under the cap: a longer list gets the one error above, not one per item, so a request of
        // thousands of strings does not answer with thousands of errors.
        RuleForEach(x => x.Interests)
            .Must(interest => AllowedInterests.Contains(interest, StringComparer.OrdinalIgnoreCase))
            .WithMessage(interest => $"Interest '{{PropertyValue}}' is not valid. Allowed: {string.Join(", ", AllowedInterests)}")
            .When(x => x.Interests is not null && x.Interests.Count <= AllowedInterests.Length);
    }

    // A null item is the allowed-values rule's to refuse; the case-insensitive comparer would throw on it here.
    private static bool HasNoDuplicate(List<string> interests)
    {
        var named = interests.OfType<string>().ToList();
        return named.Distinct(StringComparer.OrdinalIgnoreCase).Count() == named.Count;
    }
}
