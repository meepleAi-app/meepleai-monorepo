namespace Api.Services;

internal interface IPasswordResetService
{
    Task<bool> RequestPasswordResetAsync(string email, CancellationToken ct = default);
    Task<bool> ValidateResetTokenAsync(string token, CancellationToken ct = default);
    Task<(bool Success, Guid? UserId)> ResetPasswordAsync(string token, string newPassword, CancellationToken ct = default);

    /// <summary>
    /// Marks every reset link of the user that still works as used, and returns how many. It saves nothing by itself:
    /// the marks go out with the caller's next save, together with the change that calls for them (a new link,
    /// #3882; an email change reverted, #5449).
    /// </summary>
    Task<int> InvalidateOpenTokensAsync(Guid userId, CancellationToken ct = default);
}
