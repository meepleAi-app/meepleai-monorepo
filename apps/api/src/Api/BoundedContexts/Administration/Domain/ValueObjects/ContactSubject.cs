namespace Api.BoundedContexts.Administration.Domain.ValueObjects;

/// <summary>
/// The subjects a message from the contact form can have: the keys of the form's drop-down (#5266).
/// The subject is a key, never free text, so nothing the sender types ends up in a notification title.
/// </summary>
internal static class ContactSubject
{
    public const string General = "general";
    public const string Support = "support";
    public const string Feedback = "feedback";
    public const string Partnership = "partnership";
    public const string Press = "press";
    public const string Other = "other";

    public static IReadOnlyList<string> All { get; } = [General, Support, Feedback, Partnership, Press, Other];

    public static bool IsKnown(string? subject) =>
        subject is not null && All.Contains(subject, StringComparer.Ordinal);
}
