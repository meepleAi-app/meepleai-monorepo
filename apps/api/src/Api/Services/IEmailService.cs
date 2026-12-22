namespace Api.Services;

internal interface IEmailService
{
    // #4812: the account emails (reset, verification, 2FA disabled, suspended, reactivated, locked) are written in
    // the language of the user they go to: `language` is that user's `User.Language`. Italian gets Italian;
    // anything else, or null, gets English. It has no default, so a new caller cannot forget it.
    Task SendPasswordResetEmailAsync(string toEmail, string toName, string resetToken, string? language, CancellationToken ct = default);
    Task SendTwoFactorDisabledEmailAsync(string toEmail, string toName, bool wasAdminOverride, string? language, CancellationToken ct = default);

    // ISSUE-3071: Email verification
    Task SendVerificationEmailAsync(string toEmail, string toName, string verificationToken, string? language, CancellationToken ct = default);

    // #5449: an email change. The confirmation goes to the new address, with the link that moves the account; the
    // notice goes to the address the account is on, with the link that cancels the change.
    Task SendEmailChangeConfirmationEmailAsync(string toEmail, string toName, string confirmToken, string? language, CancellationToken ct = default);
    Task SendEmailChangeNoticeEmailAsync(string toEmail, string toName, string newEmail, string cancelToken, string? language, CancellationToken ct = default);

    // ISSUE-918: Email delivery integration for reports
    Task SendReportEmailAsync(
        IReadOnlyList<string> recipients,
        string reportName,
        string reportDescription,
        byte[] reportContent,
        string fileName,
        long fileSizeBytes,
        CancellationToken ct = default);

    Task SendReportFailureEmailAsync(
        IReadOnlyList<string> recipients,
        string reportName,
        string errorMessage,
        CancellationToken ct = default);

    // ISSUE-2739: Share request notifications
    Task SendShareRequestCreatedEmailAsync(
        string toEmail,
        string userName,
        string gameTitle,
        string contributionType,
        Guid shareRequestId,
        CancellationToken ct = default);

    Task SendShareRequestApprovedEmailAsync(
        string toEmail,
        string userName,
        string gameTitle,
        Guid sharedGameId,
        Guid userId,
        CancellationToken ct = default);

    Task SendShareRequestRejectedEmailAsync(
        string toEmail,
        string userName,
        string gameTitle,
        string reason,
        CancellationToken ct = default);

    Task SendShareRequestChangesRequestedEmailAsync(
        string toEmail,
        string userName,
        string gameTitle,
        string feedback,
        Guid shareRequestId,
        CancellationToken ct = default);

    // ISSUE-2740: Admin share request digest email
    Task SendAdminShareRequestDigestEmailAsync(
        string toEmail,
        string toName,
        int totalPending,
        int oldestPendingDays,
        int createdToday,
        Dictionary<string, int> pendingByType,
        string reviewQueueUrl,
        CancellationToken ct = default);

    // ISSUE-2741: Badge earned emails
    Task SendBadgeEarnedEmailAsync(
        string toEmail,
        string userName,
        string badgeName,
        string badgeDescription,
        string? badgeIconUrl,
        string badgeTier,
        string badgeTierColor,
        string profileUrl,
        string shareText,
        CancellationToken ct = default);

    Task SendMilestoneBadgeEarnedEmailAsync(
        string toEmail,
        string userName,
        string badgeName,
        string badgeDescription,
        string? badgeIconUrl,
        string badgeTier,
        string milestoneMessage,
        int totalContributions,
        string profileUrl,
        string leaderboardUrl,
        CancellationToken ct = default);

    // ISSUE-4159: Shared game approval workflow - Admin notification
    Task SendSharedGameSubmittedForApprovalEmailAsync(
        string toEmail,
        string toName,
        string gameTitle,
        string submitterName,
        Guid gameId,
        CancellationToken ct = default);

    // ISSUE-2742: Rate limit cooldown email
    Task SendCooldownEndedEmailAsync(
        string toEmail,
        string userName,
        int remainingMonthly,
        int remainingPending,
        string libraryUrl,
        CancellationToken ct = default);

    // ISSUE-2886: User suspension emails
    Task SendAccountSuspendedEmailAsync(
        string toEmail,
        string userName,
        string? reason,
        string? language,
        CancellationToken ct = default);

    Task SendAccountReactivatedEmailAsync(
        string toEmail,
        string userName,
        string? language,
        CancellationToken ct = default);

    // ISSUE-3676: Account lockout notification
    Task SendAccountLockedEmailAsync(
        string toEmail,
        string userName,
        int failedAttempts,
        DateTime lockedUntil,
        string? ipAddress,
        string? language,
        CancellationToken ct = default);

    // ISSUE-3668: Game proposal lifecycle notification emails
    Task SendShareRequestReviewStartedEmailAsync(
        string toEmail,
        string userName,
        string gameTitle,
        Guid shareRequestId,
        CancellationToken ct = default);

    Task SendShareRequestKbMergedEmailAsync(
        string toEmail,
        string userName,
        string gameTitle,
        Guid sharedGameId,
        CancellationToken ct = default);

    // ISSUE-4220: PDF notification emails
    Task SendPdfReadyEmailAsync(
        string toEmail,
        string userName,
        string fileName,
        Guid pdfDocumentId,
        CancellationToken ct = default);

    Task SendPdfFailedEmailAsync(
        string toEmail,
        string userName,
        string fileName,
        string errorMessage,
        CancellationToken ct = default);

    Task SendPdfRetryEmailAsync(
        string toEmail,
        string userName,
        string fileName,
        int retryCount,
        CancellationToken ct = default);

    // ISSUE-124: Invitation system emails
    Task SendInvitationEmailAsync(
        string toEmail,
        string role,
        string token,
        string invitedByName,
        CancellationToken ct = default);

    /// <summary>
    /// Enhanced invitation email with custom message, platform intro, and expiry notice.
    /// Used by the admin invitation flow (ProvisionAndInviteUser).
    /// </summary>
    Task SendInvitationEmailAsync(
        string toEmail,
        string displayName,
        string role,
        string token,
        string invitedByName,
        string? customMessage,
        DateTime expiresAt,
        CancellationToken ct = default);

    // Access request rejection notification
    /// <summary>
    /// Sends rejection notification to access request submitter.
    /// </summary>
    Task SendAccessRequestRejectedEmailAsync(
        string toEmail,
        string? reason,
        CancellationToken ct = default);

    // ISSUE-4417: Raw email sending for queue processor
    /// <summary>
    /// Sends a pre-rendered HTML email via SMTP.
    /// Used by EmailProcessorJob for queue-based delivery.
    /// </summary>
    Task SendRawEmailAsync(
        string toEmail,
        string subject,
        string htmlBody,
        CancellationToken ct = default);
}
