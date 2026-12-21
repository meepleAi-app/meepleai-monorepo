using Api.SharedKernel.Domain.Exceptions;

namespace Api.BoundedContexts.AgentMemory.Domain.Exceptions;

/// <summary>
/// #5421: a note or a glossary entry would take a game's memory past <c>GameMemoryLimits</c>: too many of them, or one
/// too long. A 400 with <see cref="Code"/>, as <see cref="HouseRuleLimitExceededException"/> is for the house rules.
/// </summary>
/// <remarks>
/// Not an <see cref="InvalidOperationException"/>: the middleware turns that into a 500, and
/// <c>AddGlossaryEntryCommandHandler</c> reads one whose message says «already exists» as a duplicate (409).
/// </remarks>
public sealed class GameMemoryLimitExceededException : DomainException
{
    /// <summary>The error code in the response body.</summary>
    public const string Code = "game_memory_limit";

    public GameMemoryLimitExceededException(string message)
        : base(message)
    {
    }
}
