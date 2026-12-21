namespace Api.BoundedContexts.Authentication.Domain.Constants;

/// <summary>
/// #5333: no new name holds an «@». A name is shown to other users, and an «@» in it is an address, the account's or
/// another: registration and the profile already refuse it (their pattern has no «@»), and the writers that took a name
/// from somewhere else go through here. An admin form and a CSV refuse it; an OAuth provider's name with one, or with
/// nothing, becomes a generated name.
/// </summary>
/// <remarks>
/// Only the «@», not the profile's ASCII pattern: that would refuse «José», which an admin or a provider can rightly
/// write. The names already stored are the migration's (<c>RenameAddressLikeDisplayNames</c>).
/// </remarks>
internal static class DisplayNameWithoutAddress
{
    /// <summary>The refusal of a validator or a CSV row. It does not repeat the name, which may be an address.</summary>
    public const string Message = "The display name must not contain '@': it would show an address to other users";

    /// <summary>
    /// Whether <paramref name="displayName"/> holds no «@», nor one of the two that are drawn as an «@» (the fullwidth
    /// and the small commercial at: #5310). A missing name holds none: other rules require one.
    /// </summary>
    public static bool Holds(string? displayName) =>
        displayName is null || displayName.IndexOfAny(AtSigns) < 0;

    private static readonly char[] AtSigns = ['@', (char)0xFF20, (char)0xFE6B];

    /// <summary>The provider's name when it has one without an «@»; a generated name otherwise.</summary>
    public static string OrGenerated(string? providerName) =>
        string.IsNullOrWhiteSpace(providerName) || !Holds(providerName)
            ? GeneratedDisplayName.Create()
            : providerName;
}
