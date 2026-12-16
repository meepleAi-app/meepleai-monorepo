using Api.BoundedContexts.Administration.Application.Behaviors;
using Api.BoundedContexts.Authentication.Application.Behaviors;
using Api.BoundedContexts.KbQuality.Application.Behaviors;
using Api.BoundedContexts.SessionTracking.Application.Behaviors;
using Api.BoundedContexts.UserNotifications.Application.Behaviors;
using Api.SharedKernel.Application.Behaviors;

namespace Api.Extensions;

/// <summary>
/// MediatR for CQRS: the handlers of this assembly and the pipeline every request goes through.
/// </summary>
/// <remarks>
/// #5310: out of <c>Program</c> so that <c>MediatRPipelineArchitectureTests</c> reads the registrations the host makes,
/// and not a copy of them that could drift.
/// </remarks>
internal static class MediatRPipelineExtensions
{
    /// <summary>
    /// The open behaviors, in pipeline order: the first is the outermost, so a refused input (validation) stops the
    /// request before any other behavior runs.
    /// </summary>
    internal static readonly IReadOnlyList<Type> OpenBehaviors =
    [
        typeof(ValidationBehavior<,>), // #1449; #5310: commands without a response too
        typeof(AuditLoggingBehavior<,>), // #3691
        typeof(TwoFactorEnforcementBehavior<,>), // #186 P1.1; #5310: commands without a response too
        typeof(ValidatePlayerRoleBehavior<,>), // #4765
        typeof(EvalRateLimitBehavior<,>), // #1675: KB quality eval sliding rate limit, before the cost cap
        typeof(EvalCostCapBehavior<,>), // #1675: KB quality eval cost cap (D-H, A1)
        typeof(NotificationDedupePipelineBehavior<,>), // #2383 (ADR-068/072): swallow 23505 on UX_notifications_user_source_event_id
    ];

    /// <summary>
    /// The open behaviors of the streaming requests (<c>IStreamRequest</c>), which go through a pipeline of their own: none
    /// of <see cref="OpenBehaviors"/> reaches them.
    /// </summary>
    internal static readonly IReadOnlyList<Type> OpenStreamBehaviors =
    [
        typeof(StreamValidationBehavior<,>), // #5387: the validators of streaming requests run too
    ];

    public static IServiceCollection AddMediatRPipeline(this IServiceCollection services, string? licenseKey)
    {
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(typeof(Program).Assembly);
            foreach (var behavior in OpenBehaviors)
            {
                cfg.AddOpenBehavior(behavior);
            }

            foreach (var behavior in OpenStreamBehaviors)
            {
                cfg.AddOpenStreamBehavior(behavior);
            }

            if (!string.IsNullOrWhiteSpace(licenseKey))
            {
                cfg.LicenseKey = licenseKey;
            }
        });

        return services;
    }
}
