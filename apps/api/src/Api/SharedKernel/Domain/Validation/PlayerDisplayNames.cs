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

    /// <summary>
    /// #5368: a seat proposed to an account that has not answered yet, as a public page shows it. The name on that seat is
    /// the host's text, and the host usually writes the profile name of the person proposed: shown to whoever holds the
    /// code, it named an account that never agreed to be seated.
    /// </summary>
    public const string AwaitingConfirmation = "in attesa di conferma";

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
    /// #5338: the cut is read only behind a suffix the table writes, « (2)» to « (99)», or behind none. Read behind any
    /// digits, a name filled with them reached the branch of the cut seat with whatever start the writer chose:
    /// <c>m (777…7)</c> hid the name when the part before the «@» started with «m», one letter more per try. The whole
    /// part is still found behind any digits: whoever writes it knows it already.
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

        return IsTheLocalPart(name, localPart) || IsTheLocalPart(name, asInvited) ? fallback : name;
    }

    /// <summary>The account a seat is linked to, as a public page reads it: the name of its profile and its address.</summary>
    public sealed record LinkedAccount(string? DisplayName, string? Email);

    /// <summary>
    /// The name of a seat on a page anyone can read (#5338): for a seat linked to an account, the account's profile
    /// name through <see cref="ForPublic"/>, cut to the limit of a seat; for a guest, the seat's own name through
    /// <see cref="ForPublic"/>, judged by its shape.
    /// </summary>
    /// <remarks>
    /// Whoever seats a player links any account and names the seat as they like. Judged against the account's address,
    /// the seat name made a public page an oracle on the part before the «@»: «Giocatore» meant a right guess, one write
    /// and one read per try. The profile name is the account's own, so what a public page shows no longer depends on
    /// what the writer chose, for the seats written before as much as for those to come. What goes: a nickname written
    /// on the seat, and the « (2)» that told two namesakes apart at the table. A linked seat whose account is not found
    /// (a read racing the deletion of the user) has nothing to be named with and is <paramref name="fallback"/>.
    /// </remarks>
    public static string ForPublicSeat(string? seatName, Guid? linkedUserId, LinkedAccount? account, string fallback)
    {
        if (linkedUserId is null)
            return ForPublic(seatName, email: null, fallback);

        return account is null ? fallback : ForPublicClamped(account.DisplayName, account.Email, fallback);
    }

    /// <summary>
    /// <see cref="ForPublic"/>, cut to the limit of a seat (<see cref="PlayerNameLimit"/>), and the cut judged again: a
    /// profile name reaches 128 characters, and the cut can leave the part of the address before the «@» —
    /// <c>marta.rossi Junior</c> cut after <c>marta.rossi</c>, or a longer part before the «@» cut where an accepted
    /// invitation cuts it. Judged only once cut, an address the cut split after its «@» would lose the dot of its
    /// domain and pass as a name: both judgements are needed.
    /// </summary>
    public static string ForPublicClamped(string? displayName, string? email, string fallback)
    {
        var cut = PlayerNameLimit.Clamp(ForPublic(displayName, email, fallback));
        return PlayerNameLimit.Clamp(ForPublic(cut, email, fallback));
    }

    /// <summary><see cref="ForPublicSeat(string?, Guid?, LinkedAccount?, string)"/>, the account found by its id.</summary>
    public static string ForPublicSeat(
        string? seatName, Guid? linkedUserId, IReadOnlyDictionary<Guid, LinkedAccount> accounts, string fallback)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        return ForPublicSeat(
            seatName, linkedUserId, linkedUserId is { } id ? accounts.GetValueOrDefault(id) : null, fallback);
    }

    /// <summary>Where <c>AcceptInvitationCommandHandler</c> cuts the name it derives from the address.</summary>
    private const int InvitedNameLimit = 50;

    /// <summary>
    /// <paramref name="name"/>, without a trailing « (n)», is <paramref name="localPart"/>; or <paramref name="name"/>
    /// fills the limit of a seat (one less when the cut dropped half a character) and, without a seat suffix the table
    /// writes, is its start.
    /// </summary>
    private static bool IsTheLocalPart(string name, string localPart)
    {
        if (string.Equals(WithoutDigitsSuffix(name), localPart, StringComparison.OrdinalIgnoreCase))
            return true;

        if (name.Length < PlayerNameLimit.MaxLength - 1)
            return false;

        var seated = WithoutSeatSuffix(name);
        return localPart.Length > seated.Length && localPart.StartsWith(seated, StringComparison.OrdinalIgnoreCase);
    }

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
    private static string WithoutDigitsSuffix(string name)
    {
        if (!name.EndsWith(')'))
            return name;

        var open = name.LastIndexOf(" (", StringComparison.Ordinal);
        if (open <= 0)
            return name;

        var digits = name.AsSpan(open + 2, name.Length - open - 3);
        return !digits.IsEmpty && !digits.ContainsAnyExceptInRange('0', '9') ? name[..open] : name;
    }

    /// <summary>
    /// <paramref name="name"/> without a trailing « (2)» to « (99)», the suffix <c>RosterDisplayNames.Unique</c> writes
    /// (it counts from 2, and a table seats a few dozen players at most); as it is otherwise.
    /// </summary>
    private static string WithoutSeatSuffix(string name)
    {
        var unsuffixed = WithoutDigitsSuffix(name);
        if (unsuffixed.Length == name.Length)
            return name;

        var digits = name.AsSpan(unsuffixed.Length + 2, name.Length - unsuffixed.Length - 3);
        return digits is [>= '2' and <= '9'] or [>= '1' and <= '9', _] ? unsuffixed : name;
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
