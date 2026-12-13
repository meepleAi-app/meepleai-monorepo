namespace Api.SharedKernel.Domain.Validation;

/// <summary>
/// The name other players see for a user: at the table, in a night's roster, in a session's participants.
/// It is never the user's e-mail address, written as it is or inside a longer name (#4752, #4780).
/// </summary>
/// <remarks>
/// <para>
/// The address reaches the name in two ways. <c>UserRepository</c> fills a missing name with it, so a user
/// without one arrives as <c>DisplayName == Email</c>; and the readers that went to the database wrote
/// <c>DisplayName ?? Email</c> themselves.
/// </para>
/// <para>
/// When the account's address is known, a name that contains it goes, even when it is not only the address:
/// <c>Marta (marta@example.com)</c>, or <c>user@localhost</c>, which has no shape of an address. A name with the shape
/// of an address goes in any case, even when it is not the account's (decision of #4780): the filler written before
/// an address changed is the old address, which the new one does not find. <c>DJ@Home.TV</c> goes with it, and it can
/// only come from OAuth or an admin, since registration and the profile refuse an «@» in a name.
/// </para>
/// <para>The strings are Italian like the rest of the roster the server writes.</para>
/// </remarks>
internal static class PlayerDisplayNames
{
    /// <summary>A player with no usable name.</summary>
    public const string Player = "Giocatore";

    /// <summary>The organizer of a night, with no usable name.</summary>
    public const string Organizer = "Organizzatore";

    /// <summary>The name to show other players for a user with <paramref name="email"/>; <paramref name="fallback"/> when there is none.</summary>
    public static string ForOthers(string? displayName, string? email, string fallback)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return fallback;

        var name = displayName.Trim();
        var address = email?.Trim();

        if (!string.IsNullOrEmpty(address) && name.Contains(address, StringComparison.OrdinalIgnoreCase))
            return fallback;

        return LooksLikeAnEmailAddress(name) ? fallback : name;
    }

    /// <summary>
    /// The name to show anyone, an anonymous visitor included (#5323): <see cref="ForOthers"/>, and not the part of
    /// the account's address before the «@» either.
    /// </summary>
    /// <remarks>
    /// An accepted invitation stores that part as the name (<c>AcceptInvitationCommandHandler</c>: cleaned of the
    /// characters outside <c>[a-zA-Z0-9._-]</c>, cut at 50). Among the players of a night it is a known face; on a
    /// public page it is the address without its domain. A user who chose exactly that name loses it in public too:
    /// the two cannot be told apart.
    /// <para>
    /// A seat name is compared without the « (2)», « (3)»… that <c>RosterDisplayNames.Unique</c> adds to a name
    /// already taken at the table: two invited users with the same part before the «@» on different domains sit as
    /// «marta.rossi» and «marta.rossi (2)», and the second is the address without its domain as much as the first.
    /// To make room for that suffix the table cuts the name (<see cref="PlayerNameLimit"/>): a seat name that fills
    /// the limit and is the start of the part before the «@» is that part, cut.
    /// </para>
    /// <para>
    /// An address anywhere in the name goes too, the account's or not: <c>Luca (luca@example.com)</c>. A guest has no
    /// account to compare with, and the host types the guest's name; <see cref="ForOthers"/> judges only the shape of
    /// the whole name, and among the players of a night that stays the rule.
    /// </para>
    /// </remarks>
    public static string ForPublic(string? displayName, string? email, string fallback)
    {
        var name = ForOthers(displayName, email, fallback);
        if (HoldsAnAddress(name))
            return fallback;

        var address = email?.Trim();
        var at = address?.IndexOf('@', StringComparison.Ordinal) ?? -1;
        if (at <= 0)
            return name;

        var localPart = address![..at];
        var asInvited = new string(localPart
            .Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
            .ToArray());
        if (asInvited.Length > InvitedNameLimit)
            asInvited = asInvited[..InvitedNameLimit];

        var seated = WithoutSeatSuffix(name);
        return IsTheLocalPart(name, seated, localPart) || IsTheLocalPart(name, seated, asInvited) ? fallback : name;
    }

    /// <summary>Where <c>AcceptInvitationCommandHandler</c> cuts the name it derives from the address.</summary>
    private const int InvitedNameLimit = 50;

    /// <summary>
    /// <paramref name="seated"/> (<paramref name="name"/> without its seat suffix) is <paramref name="localPart"/>, or
    /// its start when <paramref name="name"/> fills the limit of a seat: one less when the cut dropped half a character.
    /// </summary>
    private static bool IsTheLocalPart(string name, string seated, string localPart) =>
        string.Equals(seated, localPart, StringComparison.OrdinalIgnoreCase)
        || (name.Length >= PlayerNameLimit.MaxLength - 1
            && localPart.Length > seated.Length
            && localPart.StartsWith(seated, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// An «@» with something before it and, after it, a dot that is not its first character, before the next space,
    /// bracket or separator: an address, alone or inside a longer name.
    /// </summary>
    private static bool HoldsAnAddress(string name)
    {
        for (var at = name.IndexOf('@', StringComparison.Ordinal); at >= 0;
             at = name.IndexOf('@', at + 1))
        {
            if (at == 0 || IsOutsideAnAddress(name[at - 1]))
                continue;

            var end = at + 1;
            while (end < name.Length && !IsOutsideAnAddress(name[end]))
                end++;

            if (name.AsSpan(at + 1, end - at - 1).IndexOf('.') > 0)
                return true;
        }

        return false;
    }

    private static bool IsOutsideAnAddress(char c) =>
        char.IsWhiteSpace(c)
        || c is '(' or ')' or '[' or ']' or '{' or '}' or '<' or '>' or ',' or ';' or ':' or '"' or '\''
            or '«' or '»' or '/' or '\\' or '|';

    /// <summary><paramref name="name"/> without a trailing « (n)», n made of digits only; as it is otherwise.</summary>
    private static string WithoutSeatSuffix(string name)
    {
        if (!name.EndsWith(')'))
            return name;

        var open = name.LastIndexOf(" (", StringComparison.Ordinal);
        if (open <= 0)
            return name;

        var digits = name.AsSpan(open + 2, name.Length - open - 3);
        return !digits.IsEmpty && !digits.ContainsAnyExceptInRange('0', '9') ? name[..open] : name;
    }

    /// <summary><see cref="ForOthers"/>, cut to the limit of a seat (<see cref="PlayerNameLimit"/>).</summary>
    public static string ForTheTable(string? displayName, string? email, string fallback) =>
        PlayerNameLimit.Clamp(ForOthers(displayName, email, fallback));

    /// <summary>One «@» with something before it, a dot in the domain, no spaces: the shape of an address.</summary>
    internal static bool LooksLikeAnEmailAddress(string value)
    {
        var name = value.Trim();
        var at = name.IndexOf('@', StringComparison.Ordinal);

        return at > 0
            && at == name.LastIndexOf('@')
            && name.IndexOf('.', at) > at + 1
            && !name.Any(char.IsWhiteSpace);
    }
}
