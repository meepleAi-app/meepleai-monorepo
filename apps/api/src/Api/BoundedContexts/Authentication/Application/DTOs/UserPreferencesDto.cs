namespace Api.BoundedContexts.Authentication.Application.DTOs;

/// <summary>
/// The body of <c>GET /users/preferences</c>: the preferences part of <see cref="UserProfileDto"/>.
/// <para>
/// #5447: a record, so that the response has a type the contract file is derived from
/// (<c>tests/fixtures/contracts/user-preferences.json</c>, parsed by the client's <c>UserPreferencesSchema</c>). It used to
/// be an anonymous object with the same names.
/// </para>
/// </summary>
internal sealed record UserPreferencesDto(
    string Language,
    string Theme,
    bool EmailNotifications,
    int DataRetentionDays,
    bool ShowProfile,
    bool ShowActivity,
    bool ShowLibrary,
    bool FindableByName)
{
    public static UserPreferencesDto From(UserProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return new UserPreferencesDto(
            profile.Language,
            profile.Theme,
            profile.EmailNotifications,
            profile.DataRetentionDays,
            profile.ShowProfile,
            profile.ShowActivity,
            profile.ShowLibrary,
            profile.FindableByName);
    }
}
