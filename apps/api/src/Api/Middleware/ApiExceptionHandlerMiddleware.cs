using System;
using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.SessionTracking.Domain.Exceptions;
using Api.Helpers;
using Api.Middleware.Exceptions;
using Api.Observability;
using Api.SharedKernel.Domain.Exceptions;
using Api.SharedKernel.Exceptions;
using FluentValidation;
using Microsoft.AspNetCore.Http;

#pragma warning disable MA0048 // File name must match type name - Contains middleware and extension methods
namespace Api.Middleware;

/// <summary>
/// Middleware that catches unhandled exceptions in API endpoints and returns JSON error responses.
/// Only processes /api/* paths - other paths fall through to default exception handling.
/// Returns structured error responses with correlation IDs for debugging.
/// OPS-05: Records error metrics for monitoring and alerting.
/// </summary>
internal class ApiExceptionHandlerMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ApiExceptionHandlerMiddleware> _logger;
    private readonly IHostEnvironment _environment;

    public ApiExceptionHandlerMiddleware(
        RequestDelegate next,
        ILogger<ApiExceptionHandlerMiddleware> logger,
        IHostEnvironment environment)
    {
        _next = next;
        _logger = logger;
        _environment = environment;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Do not catch general exception types
#pragma warning disable S125 // Sections of code should not be commented out
        // MIDDLEWARE BOUNDARY PATTERN: Global exception handler
#pragma warning restore S125
        catch (Exception ex)
        {
            // Only handle /api/* paths
            if (!context.Request.Path.StartsWithSegments("/api", StringComparison.Ordinal))
            {
                throw;
            }

            await HandleExceptionAsync(context, ex).ConfigureAwait(false);
        }
#pragma warning restore CA1031
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception ex)
    {
        var sanitizedPath = LogSanitizer.SanitizePath(context.Request.Path);
        var sanitizedMethod = LogSanitizer.Sanitize(context.Request.Method);

        // #2953 (#6): classify severity up-front. Expected client errors (4xx, e.g. NotFound)
        // log Warning and are NOT counted as unhandled, so they don't pollute error dashboards
        // or mask real 500s. The branch-specific handlers below keep their own status + metrics;
        // this generic mapping drives the shared log level and — on the generic path — the
        // status/isUnhandled reused further down.
        var (statusCode, errorType, message) = MapExceptionToResponse(ex);
        var isServerError = statusCode >= 500;

        if (isServerError)
        {
            _logger.LogError(ex,
                "Unhandled exception in API endpoint. Path: {Path}, Method: {Method}, TraceId: {TraceId}",
                sanitizedPath,
                sanitizedMethod,
                context.TraceIdentifier);
        }
        else
        {
            _logger.LogWarning(ex,
                "Handled {StatusCode} client error in API endpoint. Path: {Path}, Method: {Method}, TraceId: {TraceId}",
                statusCode,
                sanitizedPath,
                sanitizedMethod,
                context.TraceIdentifier);
        }

        // Special handling for FluentValidation exceptions (Issue #1449)
        if (ex is FluentValidation.ValidationException fluentValidationEx)
        {
            await HandleFluentValidationExceptionAsync(context, fluentValidationEx).ConfigureAwait(false);
            return;
        }

        // E2-3: Tier limit enforcement — returns 403 with upgrade info
        if (ex is TierLimitExceededException tierLimitEx)
        {
            await HandleTierLimitExceptionAsync(context, tierLimitEx).ConfigureAwait(false);
            return;
        }

        // #4155: il diniego RAG porta il gioco, cosi' il FE offre la dichiarazione di possesso per
        // quel gioco invece di un «accesso negato» generico.
        if (ex is RagOwnershipRequiredException ragOwnershipEx)
        {
            await HandleRagOwnershipRequiredAsync(context, ragOwnershipEx).ConfigureAwait(false);
            return;
        }

        // Issue #1312: glossary termIt collision — returns 409 with collidingEntryId
        // + collidingTermEn so the FE can render the collision banner.
        if (ex is GlossaryTermCollisionException glossaryCollisionEx)
        {
            await HandleGlossaryCollisionAsync(context, glossaryCollisionEx).ConfigureAwait(false);
            return;
        }

        // SP5 Admin Security S3 — D-S3-2: TwoFactorRequiredException maps to 401 + structured
        // body (error + subcode + optional retryAfterSeconds) + WWW-Authenticate header so the
        // FE can distinguish step-up-required from session-invalid 401 and open the right modal.
        if (ex is TwoFactorRequiredException twoFactorEx)
        {
            await HandleTwoFactorRequiredAsync(context, twoFactorEx).ConfigureAwait(false);
            return;
        }

        // SP5 S3 — D-S3-4 (Option B): TwoFactorUnavailableException maps to 503 (transient) so the FE
        // shows a retryable error toast, not a step-up/enroll signal or a generic 500.
        if (ex is TwoFactorUnavailableException twoFactorUnavailableEx)
        {
            await HandleTwoFactorUnavailableAsync(context, twoFactorUnavailableEx).ConfigureAwait(false);
            return;
        }

        // #2436 PR-B / #2437-1: optimistic-concurrency conflict (xmin mismatch) → 409 with
        // X-Warning-Code: concurrent-edit so the FE can render a "reload & retry" prompt.
        if (ex is Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException concurrencyEx)
        {
            await HandleConcurrencyConflictAsync(context, concurrencyEx).ConfigureAwait(false);
            return;
        }

        // OPS-05: Record error metrics for monitoring and alerting. Reuses the status computed
        // above. Use route pattern for endpoint to avoid high cardinality (e.g., /api/v1/games
        // instead of /api/v1/games/{id}).
        // #2953 (#6): isUnhandled tracks genuine server errors only — an expected 4xx that reached
        // here (e.g. NotFound) is handled-by-mapping, not an unhandled bug.
        var endpoint = GetRoutePattern(context) ?? context.Request.Path.ToString();
        MeepleAiMetrics.RecordApiError(
            exception: ex,
            httpStatusCode: statusCode,
            endpoint: endpoint,
            isUnhandled: isServerError);

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";

        var errorResponse = new
        {
            error = errorType,
            message = message,
            correlationId = context.TraceIdentifier,
            timestamp = DateTime.UtcNow,
            // Include stack trace only in development
            stackTrace = _environment.IsDevelopment() ? ex.StackTrace : null
        };

        await context.Response.WriteAsJsonAsync(errorResponse).ConfigureAwait(false);
    }

    /// <summary>
    /// Handles FluentValidation exceptions with HTTP 422 and structured error messages.
    /// Issue #1449: Returns validation errors in a structured format for client consumption.
    /// </summary>
    private async Task HandleFluentValidationExceptionAsync(
        HttpContext context,
        FluentValidation.ValidationException validationException)
    {
        var endpoint = GetRoutePattern(context) ?? context.Request.Path.ToString();

        // Record validation error metrics. #5310: a refused input is a client error, not an unhandled one.
        MeepleAiMetrics.RecordApiError(
            exception: validationException,
            httpStatusCode: StatusCodes.Status422UnprocessableEntity,
            endpoint: endpoint,
            isUnhandled: false);

        context.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        context.Response.ContentType = "application/json";

        // Group validation errors by property name
        var errors = validationException.Errors
            .GroupBy(e => e.PropertyName, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.Select(e => e.ErrorMessage).ToArray()
, StringComparer.Ordinal);

        var errorResponse = new
        {
            error = "validation_error",
            message = "One or more validation errors occurred",
            errors = errors,
            correlationId = context.TraceIdentifier,
            timestamp = DateTime.UtcNow
        };

        await context.Response.WriteAsJsonAsync(errorResponse).ConfigureAwait(false);
    }

    /// <summary>
    /// Handles TierLimitExceededException with HTTP 403 and structured upgrade info.
    /// E2-3: Game Night Improvvisata — Enforce Tier Limits on Existing Endpoints.
    /// </summary>
    private async Task HandleTierLimitExceptionAsync(
        HttpContext context,
        TierLimitExceededException tierLimitException)
    {
        var endpoint = GetRoutePattern(context) ?? context.Request.Path.ToString();

        MeepleAiMetrics.RecordApiError(
            exception: tierLimitException,
            httpStatusCode: StatusCodes.Status403Forbidden,
            endpoint: endpoint,
            isUnhandled: true);

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/json";

        var errorResponse = new
        {
            error = "tier_limit_exceeded",
            message = tierLimitException.Message,
            limitType = tierLimitException.LimitType,
            current = tierLimitException.Current,
            max = tierLimitException.Max,
            upgradeUrl = tierLimitException.UpgradeUrl,
            correlationId = context.TraceIdentifier,
            timestamp = DateTime.UtcNow
        };

        await context.Response.WriteAsJsonAsync(errorResponse).ConfigureAwait(false);
    }

    /// <summary>
    /// #4155: 403 con il codice <see cref="RagOwnershipRequiredException.Code"/> e il gioco per cui
    /// manca la dichiarazione di possesso. Un diniego atteso: conta come errore client, non come
    /// eccezione non gestita.
    /// </summary>
    private static async Task HandleRagOwnershipRequiredAsync(
        HttpContext context,
        RagOwnershipRequiredException ragOwnershipException)
    {
        var endpoint = GetRoutePattern(context) ?? context.Request.Path.ToString();

        MeepleAiMetrics.RecordApiError(
            exception: ragOwnershipException,
            httpStatusCode: StatusCodes.Status403Forbidden,
            endpoint: endpoint,
            isUnhandled: false);

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/json";

        var errorResponse = new
        {
            error = ragOwnershipException.ErrorCode,
            message = ragOwnershipException.Message,
            gameId = ragOwnershipException.GameId,
            correlationId = context.TraceIdentifier,
            timestamp = DateTime.UtcNow
        };

        await context.Response.WriteAsJsonAsync(errorResponse).ConfigureAwait(false);
    }

    /// <summary>
    /// Handles <see cref="GlossaryTermCollisionException"/> with HTTP 409 and a
    /// body carrying the colliding entry's identifiers so the FE collision UI
    /// can render the recovery actions. Issue #1312.
    /// </summary>
    private async Task HandleGlossaryCollisionAsync(
        HttpContext context,
        GlossaryTermCollisionException glossaryCollisionException)
    {
        var endpoint = GetRoutePattern(context) ?? context.Request.Path.ToString();

        MeepleAiMetrics.RecordApiError(
            exception: glossaryCollisionException,
            httpStatusCode: StatusCodes.Status409Conflict,
            endpoint: endpoint,
            isUnhandled: true);

        context.Response.StatusCode = StatusCodes.Status409Conflict;
        context.Response.ContentType = "application/json";

        var errorResponse = new
        {
            error = "glossary_term_collision",
            message = glossaryCollisionException.Message,
            collidingEntryId = glossaryCollisionException.CollidingEntryId,
            collidingTermEn = glossaryCollisionException.CollidingTermEn,
            correlationId = context.TraceIdentifier,
            timestamp = DateTime.UtcNow
        };

        await context.Response.WriteAsJsonAsync(errorResponse).ConfigureAwait(false);
    }

    /// <summary>
    /// Handles <see cref="TwoFactorRequiredException"/> with HTTP 401 + structured body
    /// (<c>error="two_factor_required"</c>, <c>subcode</c>, optional <c>retryAfterSeconds</c>)
    /// + <c>WWW-Authenticate: TOTP-StepUp realm="meepleai-admin"</c> header. The FE consumes
    /// the <c>subcode</c> to route to step-up modal / enroll prompt / locked-out toast.
    /// SP5 Admin Security S3 — D-S3-2 + spec <c>docs/api/2fa-step-up-protocol.md</c>.
    /// </summary>
    private async Task HandleTwoFactorRequiredAsync(
        HttpContext context,
        TwoFactorRequiredException twoFactorException)
    {
        var endpoint = GetRoutePattern(context) ?? context.Request.Path.ToString();

        MeepleAiMetrics.RecordApiError(
            exception: twoFactorException,
            httpStatusCode: StatusCodes.Status401Unauthorized,
            endpoint: endpoint,
            isUnhandled: false);   // handled by design (security gate, not a bug)

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.ContentType = "application/json";
        // RFC 7235 challenge header — distinguishes step-up requirement from password auth 401.
        context.Response.Headers["WWW-Authenticate"] = "TOTP-StepUp realm=\"meepleai-admin\"";

        var errorResponse = new
        {
            error = "two_factor_required",
            subcode = twoFactorException.SubcodeWire,
            message = twoFactorException.Message,
            retryAfterSeconds = twoFactorException.RetryAfterSeconds,
            correlationId = context.TraceIdentifier,
            timestamp = DateTime.UtcNow
        };

        await context.Response.WriteAsJsonAsync(errorResponse).ConfigureAwait(false);
    }

    /// <summary>
    /// Handles <see cref="TwoFactorUnavailableException"/> with HTTP 503 + structured body
    /// (<c>error="two_factor_unavailable"</c>). Raised by the step-up endpoint when the TOTP store /
    /// rate-limit backend is unreachable; the FE treats this as a transient error (retryable toast)
    /// rather than a failed code or a step-up signal. SP5 Admin Security S3 — D-S3-4 (Option B).
    /// </summary>
    private async Task HandleTwoFactorUnavailableAsync(
        HttpContext context,
        TwoFactorUnavailableException exception)
    {
        var endpoint = GetRoutePattern(context) ?? context.Request.Path.ToString();

        MeepleAiMetrics.RecordApiError(
            exception: exception,
            httpStatusCode: StatusCodes.Status503ServiceUnavailable,
            endpoint: endpoint,
            isUnhandled: false);

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.ContentType = "application/json";

        var errorResponse = new
        {
            error = "two_factor_unavailable",
            message = exception.Message,
            correlationId = context.TraceIdentifier,
            timestamp = DateTime.UtcNow
        };

        await context.Response.WriteAsJsonAsync(errorResponse).ConfigureAwait(false);
    }

    /// <summary>
    /// Handles <see cref="Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException"/> with HTTP 409
    /// and a body carrying <c>error="concurrent_edit"</c> so the FE can render a
    /// "reload and retry" prompt. The xmin token mismatch means another request already mutated
    /// the same row between our read and our write. ADR-060. #2436 PR-B / #2437-1.
    /// </summary>
    private async Task HandleConcurrencyConflictAsync(
        HttpContext context,
        Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException exception)
    {
        var endpoint = GetRoutePattern(context) ?? context.Request.Path.ToString();

        MeepleAiMetrics.RecordApiError(
            exception: exception,
            httpStatusCode: StatusCodes.Status409Conflict,
            endpoint: endpoint,
            isUnhandled: true);

        context.Response.StatusCode = StatusCodes.Status409Conflict;
        context.Response.Headers["X-Warning-Code"] = "concurrent-edit";
        context.Response.ContentType = "application/json";

        var errorResponse = new
        {
            error = "concurrent_edit",
            message = "The resource was modified by another request. Reload and retry.",
            correlationId = context.TraceIdentifier,
            timestamp = DateTime.UtcNow
        };

        await context.Response.WriteAsJsonAsync(errorResponse).ConfigureAwait(false);
    }

    /// <summary>
    /// Extracts the route pattern from the HttpContext to avoid high cardinality metrics.
    /// Returns route template like "/api/v1/games/{id}" instead of "/api/v1/games/abc-123".
    /// </summary>
    private static string? GetRoutePattern(HttpContext context)
    {
        // Try to get the route pattern from endpoint metadata
        var endpoint = context.GetEndpoint();
        if (endpoint is RouteEndpoint routeEndpoint)
        {
            return routeEndpoint.RoutePattern.RawText;
        }

        // Fallback to request path if route pattern not available
        return null;
    }

    private static (int StatusCode, string ErrorType, string Message) MapExceptionToResponse(Exception ex)
    {
        return ex switch
        {
            // #5310: the refusal of a validator (ValidationBehavior). Its own branch writes the 422 with the errors; this
            // line sets the severity the log reads it with. In FluentValidation 12 the exception derives from Exception
            // and no longer from ArgumentException, so without it the fallback logged every 422 as an unhandled error.
            FluentValidation.ValidationException => (
                StatusCodes.Status422UnprocessableEntity,
                "validation_error",
                "One or more validation errors occurred"
            ),

            // Custom HTTP exceptions (from Middleware/Exceptions)
            HttpException httpEx => (
                httpEx.StatusCode,
                httpEx.ErrorCode,
                httpEx.Message
            ),
            NotFoundException => (
                StatusCodes.Status404NotFound,
                "not_found",
                "The requested resource was not found"
            ),

            // Game Cover-da-PDF (Task 6): SmolDocling render failure (503/404) is a
            // non-blocking failure, not a server bug — 503 lets the FE distinguish it
            // from a generic 500 and show a retryable "cover unavailable" message.
            CoverMaterializationException => (
                StatusCodes.Status503ServiceUnavailable,
                "cover_render_unavailable",
                "La copertina non è al momento disponibile per il rendering. Riprova più tardi."
            ),

            // #3495 Slice D: the egress gate refused a caller-supplied URL (or its redirect chain).
            // That is bad input, not a server bug — a 500 here would both mislead the caller and
            // pollute the error-rate SLO. The deadline case is a gateway timeout. The message stays
            // generic on purpose: the offending host/IP belongs in the log, never in the response.
            Api.SharedKernel.Infrastructure.Http.HardenedFetchException fetchEx => (
                fetchEx.Reason == Api.SharedKernel.Infrastructure.Http.HardenedFetchBlockReason.Timeout
                    ? StatusCodes.Status504GatewayTimeout
                    : StatusCodes.Status400BadRequest,
                "egress_blocked",
                "L'URL indicato non può essere scaricato in sicurezza."
            ),

            // Domain exceptions (from SharedKernel)
            Api.SharedKernel.Domain.Exceptions.ValidationException validationEx => (
                StatusCodes.Status400BadRequest,
                "validation_error",
                validationEx.Message
            ),
            // #5315: la quota esaurita ha un codice suo, così il client la riconosce da un dato del contratto e non dal
            // testo, che è del server e in inglese. Oggi la lanciano l'avvio di una partita live (quota delle partite),
            // la creazione di una sessione o di una campagna (`SessionQuotaExceededException`, #5362) e l'aggiunta di un
            // gioco alla libreria (#5397, `LibraryQuota`): il client sa quale, dalla chiamata che fa. Lo stato resta il
            // 400 di ogni DomainException.
            QuotaExceededException quotaEx => (
                StatusCodes.Status400BadRequest,
                "quota_exceeded",
                quotaEx.Message
            ),
            // #5386: the house-rule cap has its own code, as the quota does, so a client can say why the rule was refused.
            Api.BoundedContexts.AgentMemory.Domain.Exceptions.HouseRuleLimitExceededException houseRulesEx => (
                StatusCodes.Status400BadRequest,
                Api.BoundedContexts.AgentMemory.Domain.Exceptions.HouseRuleLimitExceededException.Code,
                houseRulesEx.Message
            ),
            // #5421: so is the cap on the notes and the glossary of a game's memory, which share the row of the rules.
            Api.BoundedContexts.AgentMemory.Domain.Exceptions.GameMemoryLimitExceededException gameMemoryEx => (
                StatusCodes.Status400BadRequest,
                Api.BoundedContexts.AgentMemory.Domain.Exceptions.GameMemoryLimitExceededException.Code,
                gameMemoryEx.Message
            ),
            DomainException domainEx => (
                StatusCodes.Status400BadRequest,
                "domain_error",
                domainEx.Message
            ),

            // #3847 — un endpoint multipart chiamato con Content-Type: application/json rispondeva
            // 500. La forma dell'errore e' quella di 415, non quella di un guasto: il binding di
            // ASP.NET la segnala pero' come InvalidOperationException, che senza questo caso
            // finisce nel fallback.
            InvalidOperationException when ex.Message.Contains(
                "Incorrect Content-Type", StringComparison.OrdinalIgnoreCase) => (
                StatusCodes.Status415UnsupportedMediaType,
                "unsupported_media_type",
                ex.Message
            ),

            // ASP.NET request binding exceptions (e.g., invalid JSON body)
            BadHttpRequestException badReqEx => (
                StatusCodes.Status400BadRequest,
                "bad_request",
                badReqEx.InnerException?.Message ?? badReqEx.Message
            ),

            // System exceptions with specific mappings
            ArgumentException or ArgumentNullException => (
                StatusCodes.Status400BadRequest,
                "bad_request",
                "Invalid request parameters"
            ),
            // #5082: a permission the code refuses. The file system's UnauthorizedAccessException is not one: it read
            // as "you are not allowed" and hid a server fault (the API could not write under /app), so it is a 500.
            AccessDeniedException => (
                StatusCodes.Status403Forbidden,
                "forbidden",
                "Access denied"
            ),
            UnauthorizedAccessException => (
                StatusCodes.Status500InternalServerError,
                "internal_server_error",
                "An unexpected error occurred"
            ),
            KeyNotFoundException => (
                StatusCodes.Status404NotFound,
                "not_found",
                "Resource not found"
            ),
            InvalidOperationException when ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase) => (
                StatusCodes.Status404NotFound,
                "not_found",
                "Resource not found"
            ),
            TimeoutException => (
                StatusCodes.Status504GatewayTimeout,
                "timeout",
                "Request timed out"
            ),

            // Default fallback for unknown exceptions
            _ => (
                StatusCodes.Status500InternalServerError,
                "internal_server_error",
                "An unexpected error occurred"
            )
        };
    }
}

/// <summary>
/// Extension methods for registering API exception handler middleware.
/// </summary>
internal static class ApiExceptionHandlerMiddlewareExtensions
{
    /// <summary>
    /// Adds API exception handler middleware to the pipeline.
    /// Should be called early in the pipeline, before other middleware.
    /// </summary>
    public static IApplicationBuilder UseApiExceptionHandler(this IApplicationBuilder app)
    {
        return app.UseMiddleware<ApiExceptionHandlerMiddleware>();
    }
}