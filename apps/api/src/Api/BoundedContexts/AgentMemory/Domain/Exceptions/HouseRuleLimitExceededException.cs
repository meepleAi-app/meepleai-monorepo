using Api.SharedKernel.Domain.Exceptions;

namespace Api.BoundedContexts.AgentMemory.Domain.Exceptions;

/// <summary>
/// #5386: a house rule would take a game's memory past <c>HouseRuleLimits</c>: too many rules, too much text in total, or
/// a rule too long. A 400 with <see cref="Code"/>, so a client can tell it from any other refusal.
/// </summary>
/// <remarks>
/// Not an <see cref="InvalidOperationException"/>: <c>UpdateHouseRuleCommandHandler</c> reads that type as «rule not
/// found» (#2568).
/// </remarks>
public sealed class HouseRuleLimitExceededException : DomainException
{
    /// <summary>The error code in the response body.</summary>
    public const string Code = "house_rules_limit";

    public HouseRuleLimitExceededException(string message)
        : base(message)
    {
    }
}
