using Api.SharedKernel.Application.Interfaces;

#pragma warning disable MA0048 // File name must match type name - Contains Command with Result record
namespace Api.BoundedContexts.KnowledgeBase.Application.Commands.EmergencyOverride;

/// <summary>
/// Issue #5476: Activate an emergency operational override for the LLM subsystem.
/// Supports: force-ollama-only, reset-circuit-breaker, flush-quota-cache.
/// </summary>
internal record ActivateEmergencyOverrideCommand(
    string Action,
    int DurationMinutes,
    string Reason,
    Guid AdminUserId,
    string? TargetProvider = null) : ICommand<EmergencyOverrideResult>;

/// <summary>
/// Issue #5476: Deactivate an active emergency override (early manual revert).
/// </summary>
internal record DeactivateEmergencyOverrideCommand(
    string Action,
    Guid AdminUserId) : ICommand<EmergencyOverrideResult>;

/// <summary>The outcome of an activation or a deactivation of an emergency override.</summary>
/// <param name="Success">Whether the action was carried out.</param>
/// <param name="Message">What was done, for the admin.</param>
/// <param name="Warning">
/// #5470: what the admin must know about the override just activated, for example that with the configuration
/// of the server it stops every AI call. <c>null</c> when there is nothing to say.
/// </param>
internal record EmergencyOverrideResult(
    bool Success,
    string Message,
    string? Warning = null);
