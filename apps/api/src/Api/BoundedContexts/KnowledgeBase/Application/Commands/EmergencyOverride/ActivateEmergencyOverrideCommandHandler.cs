using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.Configuration;
using Api.Services;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.Extensions.Options;

namespace Api.BoundedContexts.KnowledgeBase.Application.Commands.EmergencyOverride;

/// <summary>
/// Issue #5476: Handles emergency override activation.
/// Delegates to EmergencyOverrideService for Redis storage and audit logging.
/// Special actions (reset-circuit-breaker, flush-quota-cache) perform immediate side effects.
/// Issue #5487: Uses ICircuitBreakerRegistry directly instead of casting ILlmService.
/// </summary>
internal class ActivateEmergencyOverrideCommandHandler
    : ICommandHandler<ActivateEmergencyOverrideCommand, EmergencyOverrideResult>
{
    private readonly IEmergencyOverrideService _overrideService;
    private readonly ICircuitBreakerRegistry _circuitBreakerRegistry;
    private readonly IFreeModelQuotaTracker? _quotaTracker;
    private readonly ILogger<ActivateEmergencyOverrideCommandHandler> _logger;
    private readonly IOptions<AiProviderSettings> _aiSettings;

    public ActivateEmergencyOverrideCommandHandler(
        IEmergencyOverrideService overrideService,
        ICircuitBreakerRegistry circuitBreakerRegistry,
        ILogger<ActivateEmergencyOverrideCommandHandler> logger,
        IOptions<AiProviderSettings> aiSettings,
        IFreeModelQuotaTracker? quotaTracker = null)
    {
        ArgumentNullException.ThrowIfNull(aiSettings);
        _overrideService = overrideService;
        _circuitBreakerRegistry = circuitBreakerRegistry;
        _logger = logger;
        _aiSettings = aiSettings;
        _quotaTracker = quotaTracker;
    }

    public async Task<EmergencyOverrideResult> Handle(
        ActivateEmergencyOverrideCommand request,
        CancellationToken cancellationToken)
    {
        // Activate the override in Redis (with TTL for auto-revert)
        await _overrideService.ActivateOverrideAsync(
            request.Action,
            request.DurationMinutes,
            request.Reason,
            request.AdminUserId,
            request.TargetProvider,
            cancellationToken).ConfigureAwait(false);

        // Perform immediate side effects for specific actions
        switch (request.Action)
        {
            case "reset-circuit-breaker":
                _circuitBreakerRegistry.ResetCircuitBreaker(request.TargetProvider);
                _logger.LogWarning(
                    "Circuit breaker reset for provider {Provider} by admin {AdminId}",
                    request.TargetProvider ?? "ALL", request.AdminUserId);
                break;

            case "flush-quota-cache":
                if (_quotaTracker != null)
                {
                    await _quotaTracker.FlushCacheAsync(cancellationToken).ConfigureAwait(false);
                    _logger.LogWarning(
                        "Free model quota cache flushed by admin {AdminId}", request.AdminUserId);
                }
                break;
        }

        return new EmergencyOverrideResult(
            Success: true,
            Message: $"Emergency override '{request.Action}' activated for {request.DurationMinutes} minutes",
            Warning: WarningFor(request));
    }

    /// <summary>
    /// #5470: with <c>force-ollama-only</c> no client that is not local answers, so with Ollama disabled in the
    /// configuration no AI call is made at all. The override is an emergency brake and is activated anyway, but the
    /// admin must know. Same reading as <c>LlmProviderSelector.IsProviderAvailable</c>: a provider without its own
    /// section counts as enabled.
    /// </summary>
    private string? WarningFor(ActivateEmergencyOverrideCommand request)
    {
        if (!string.Equals(request.Action, "force-ollama-only", StringComparison.Ordinal))
        {
            return null;
        }

        var providers = _aiSettings.Value.Providers;
        if (providers is null || !providers.TryGetValue("Ollama", out var ollama) || ollama.Enabled)
        {
            return null;
        }

        _logger.LogWarning(
            "Emergency override force-ollama-only activated by admin {AdminId} while Ollama is disabled in the configuration: no AI call will be made until it expires",
            request.AdminUserId);
        return "Ollama is disabled in the configuration (AI:Providers:Ollama:Enabled=false): " +
            "while this override is active, no AI call will be made.";
    }
}

/// <summary>
/// Issue #5476: Handles emergency override deactivation (early manual revert).
/// </summary>
internal class DeactivateEmergencyOverrideCommandHandler
    : ICommandHandler<DeactivateEmergencyOverrideCommand, EmergencyOverrideResult>
{
    private readonly IEmergencyOverrideService _overrideService;

    public DeactivateEmergencyOverrideCommandHandler(IEmergencyOverrideService overrideService)
    {
        _overrideService = overrideService;
    }

    public async Task<EmergencyOverrideResult> Handle(
        DeactivateEmergencyOverrideCommand request,
        CancellationToken cancellationToken)
    {
        await _overrideService.DeactivateOverrideAsync(
            request.Action, request.AdminUserId, cancellationToken).ConfigureAwait(false);

        return new EmergencyOverrideResult(
            Success: true,
            Message: $"Emergency override '{request.Action}' deactivated");
    }
}
