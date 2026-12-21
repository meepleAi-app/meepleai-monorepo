using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Commands.RuleConflictFAQs;

/// <summary>
/// Internal command to record that a conflict FAQ resolution was used.
/// Issue #3966: CQRS commands for conflict FAQ management.
/// It has no sender: it was written for the move arbiter, which recorded the usage on the aggregate
/// directly and was retired in #4403 (ADR-098).
/// </summary>
internal record RecordFaqUsageCommand(
    Guid Id
) : ICommand;
