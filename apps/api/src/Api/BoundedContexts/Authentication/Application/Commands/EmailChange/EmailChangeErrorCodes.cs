namespace Api.BoundedContexts.Authentication.Application.Commands.EmailChange;

/// <summary>
/// #5449: the <c>error</c> codes of an email change, which the client maps to its own words (as
/// <see cref="LoginErrorCodes"/> does for the login). The message stays an English sentence for the logs.
/// </summary>
internal static class EmailChangeErrorCodes
{
    /// <summary>400: a new address without the current password, on an account that has one.</summary>
    public const string CurrentPasswordRequired = "current_password_required";

    /// <summary>400: a new address with a password that is not the account's.</summary>
    public const string CurrentPasswordIncorrect = "current_password_incorrect";

    /// <summary>429: too many requests for a new address from this account.</summary>
    public const string RateLimited = "email_change_rate_limited";

    /// <summary>400: a link that does not exist, was voided by a later request or a cancellation, or expired.</summary>
    public const string LinkInvalid = "email_change_link_invalid";

    /// <summary>409: the address was taken by another account while the request waited.</summary>
    public const string EmailTaken = "email_taken";

    /// <summary>
    /// 409: the link of the notice cannot bring the account back, because it is no longer where the confirmed change
    /// put it: a later change, or a change made some other way.
    /// </summary>
    public const string AccountMoved = "email_change_account_moved";

    /// <summary>409: the link of the notice came more than <c>EmailChangeRequest.RevertWindow</c> after the confirmation.</summary>
    public const string RevertExpired = "email_change_revert_expired";

    /// <summary>409: the address the account would go back to was taken by another account after the change.</summary>
    public const string OldAddressTaken = "email_change_old_address_taken";
}
