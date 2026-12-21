using Api.SharedKernel.Domain.Exceptions;

namespace Api.BoundedContexts.SessionTracking.Domain.Exceptions;

/// <summary>
/// Exception thrown when a user attempts to create a session beyond their quota limit.
/// </summary>
/// <remarks>
/// #5362: a <see cref="QuotaExceededException"/> (<see cref="QuotaExceededException.QuotaType"/> is
/// <c>"SessionQuota"</c>, as the live-session quota), no longer an <see cref="InvalidOperationException"/>: the
/// middleware answers the first with the 400 <c>quota_exceeded</c> and the second with its 500 fallback. The game
/// night handlers catch this type before <see cref="QuotaExceededException"/>, so their 409 does not change.
/// </remarks>
public class SessionQuotaExceededException : QuotaExceededException
{
    // The same code the live-session quota throws (LifecycleCommandHandlers): one quota, one type.
    private const string SessionQuotaType = "SessionQuota";

    /// <summary>
    /// Current number of active sessions.
    /// </summary>
    public int CurrentCount { get; }

    /// <summary>
    /// Maximum number of concurrent sessions allowed.
    /// </summary>
    public int MaxAllowed { get; }

    /// <summary>
    /// Creates a new instance of SessionQuotaExceededException.
    /// </summary>
    public SessionQuotaExceededException(string message, int currentCount, int maxAllowed)
        : base(SessionQuotaType, message)
    {
        CurrentCount = currentCount;
        MaxAllowed = maxAllowed;
    }

    /// <summary>
    /// Creates a new instance of SessionQuotaExceededException with inner exception.
    /// </summary>
    public SessionQuotaExceededException(string message, int currentCount, int maxAllowed, Exception innerException)
        : base(SessionQuotaType, message, innerException)
    {
        CurrentCount = currentCount;
        MaxAllowed = maxAllowed;
    }
}
