namespace Api.BoundedContexts.Authentication.Application.DTOs;

/// <summary>
/// User profile data transfer object.
/// Extended version of UserDto with profile-specific information including preferences.
/// </summary>
internal record UserProfileDto(
    Guid Id,
    string Email,
    string DisplayName,
    string Role,
    DateTime CreatedAt,
    bool IsTwoFactorEnabled,
    DateTime? TwoFactorEnabledAt,
    string Language,
    string Theme,
    bool EmailNotifications,
    int DataRetentionDays,
    bool ShowProfile = true,
    bool ShowActivity = true,
    bool ShowLibrary = true,
    // #5449: whether the account has a password to ask for before an email change (an account made with OAuth alone
    // has none). True by default, the reading that asks.
    bool HasPassword = true,
    // #5449: the address waiting for its owner to follow the confirmation link; the account stays on Email until then.
    string? PendingEmail = null,
    // #5447: «they can find me by name», off by default.
    bool FindableByName = false
);
