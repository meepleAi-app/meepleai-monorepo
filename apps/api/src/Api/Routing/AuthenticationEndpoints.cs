using Api.BoundedContexts.Authentication.Domain.Constants;
using Api.Configuration;
using Api.Extensions;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Security;
using Api.Models;
using Api.Services;
using MediatR;
using Microsoft.AspNetCore.Mvc; // For [FromBody] attribute

using Microsoft.Extensions.Options;

// DDD CQRS imports (using aliases to avoid conflicts with Api.Models)
using DddRegisterCommand = Api.BoundedContexts.Authentication.Application.Commands.RegisterCommand;
using DddLoginCommand = Api.BoundedContexts.Authentication.Application.Commands.LoginCommand;
using DddLogoutCommand = Api.BoundedContexts.Authentication.Application.Commands.LogoutCommand;
using DddCreateSessionCommand = Api.BoundedContexts.Authentication.Application.Commands.CreateSessionCommand;
using GetSessionStatusQuery = Api.BoundedContexts.Authentication.Application.Queries.GetSessionStatusQuery;
using ExtendSessionCommand = Api.BoundedContexts.Authentication.Application.Commands.ExtendSessionCommand;
using RevokeSessionCommand = Api.BoundedContexts.Authentication.Application.Commands.RevokeSessionCommand;
using GetUserSessionsQuery = Api.BoundedContexts.Authentication.Application.Queries.GetUserSessionsQuery;
using LogoutAllDevicesCommand = Api.BoundedContexts.Authentication.Application.Commands.LogoutAllDevicesCommand;
using GetSessionByTokenHashQuery = Api.BoundedContexts.Authentication.Application.Queries.GetSessionByTokenHashQuery;
using GetCurrentUserQuery = Api.BoundedContexts.Authentication.Application.Queries.GetCurrentUserQuery;
using AcceptInvitationCommand = Api.BoundedContexts.Authentication.Application.Commands.Invitation.AcceptInvitationCommand;
using ActivateInvitedAccountCommand = Api.BoundedContexts.Authentication.Application.Commands.Invitation.ActivateInvitedAccountCommand;
using ValidateInvitationTokenQuery = Api.BoundedContexts.Authentication.Application.Queries.Invitation.ValidateInvitationTokenQuery;
using GetPendingInvitationsQuery = Api.BoundedContexts.Authentication.Application.Queries.Invitation.GetPendingInvitationsQuery;
using GetInvitationByIdQuery = Api.BoundedContexts.Authentication.Application.Queries.Invitation.GetInvitationByIdQuery;
using Role = Api.SharedKernel.Domain.ValueObjects.Role;

namespace Api.Routing;

/// <summary>
/// Core authentication endpoints.
/// Handles user registration, login, logout, and session management.
///
/// Authentication pattern:
/// - <c>RequireAdminSession()</c>: Custom extension that validates the session cookie and checks admin role
///   in a single call. Used for endpoints that need admin access without ASP.NET authorization middleware.
/// - <c>.RequireAuthorization("AdminOnlyPolicy")</c>: Standard ASP.NET authorization middleware policy.
///   Used for endpoints registered via MapGroup() with policy-based auth.
/// Both resolve to the same "admin" role check. RequireAdminSession() is preferred in endpoint handlers
/// that need the session object for auditing (e.g., session.Principal!.Subject.Id for logging).
/// </summary>
internal static class AuthenticationEndpoints
{
    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder group)
    {
        MapRegisterEndpoint(group);
        MapLoginEndpoint(group);
        MapLogoutEndpoint(group);
        MapMeEndpoint(group);
        MapCsrfTokenEndpoint(group);

        // Map session management endpoints
        MapSessionEndpoints(group);

        // Map endpoints from other files
        group.MapTwoFactorEndpoints();
        group.MapOAuthEndpoints(CookieHelpers.WriteSessionCookie);
        group.MapPasswordResetEndpoints(CookieHelpers.WriteSessionCookie);
        group.MapEmailVerificationEndpoints(); // ISSUE-3071: Email verification
        group.MapEmailChangeEndpoints(); // #5449: email change confirmation and cancellation

        // ISSUE-124: Invitation acceptance endpoints (public, unauthenticated)
        MapAcceptInvitationEndpoint(group);
        MapValidateInvitationEndpoint(group);
        MapActivateAccountEndpoint(group);
        // I1 (auth security fixes): GET /auth/validate-invitation removed —
        // tokens in query strings leak via server access logs, browser
        // history, and Referer headers. POST /auth/validate-invitation
        // (mapped above) carries the token in the request body instead.

        return group;
    }

    private static void MapRegisterEndpoint(RouteGroupBuilder group)
    {
        // SEC-05: Rate limit registration to 5 req/min per IP
        group.MapPost("/auth/register", async (HttpContext context, IMediator mediator, ILogger<Program> logger, CancellationToken ct) =>
        {
            RegisterPayload? payload;
            try
            {
                payload = await context.Request.ReadFromJsonAsync<RegisterPayload>(ct).ConfigureAwait(false);
            }
            catch (System.Text.Json.JsonException)
            {
                return Results.BadRequest(new { error = "Invalid request payload" });
            }

            if (payload == null)
            {
                return Results.BadRequest(new { error = "Invalid request payload" });
            }

            if (string.IsNullOrWhiteSpace(payload.Email) || string.IsNullOrWhiteSpace(payload.Password))
            {
                return Results.BadRequest(new { error = "Email and password are required" });
            }

            // #2954 F1: server-side enforcement of ToS acceptance. The register form's
            // checkbox is client-cosmetic; reject a direct API call that omits acceptance.
            if (!payload.TermsAccepted)
            {
                return Results.BadRequest(new { error = "You must accept the Terms of Service to register" });
            }

            // R3 (auth security fixes): generate a random "Player-{ShortGuid}"
            // when the client doesn't supply a display name. The legacy
            // fallback used the email-prefix (e.g. "alice" from
            // "alice@example.com"), which exposed the local-part of the
            // address to anyone who could see the user's profile — a low-
            // grade enumeration vector and a privacy leak. The random
            // fallback is opaque and the user can change it later via
            // /users/profile.
            var displayName = string.IsNullOrWhiteSpace(payload.DisplayName)
                ? GeneratedDisplayName.Create()
                : payload.DisplayName.Trim();

            var command = new DddRegisterCommand(
                Email: payload.Email,
                Password: payload.Password,
                DisplayName: displayName,
                Role: null,
                IpAddress: context.Connection.RemoteIpAddress?.ToString(),
                UserAgent: context.Request.Headers.UserAgent.ToString(),
                BootstrapToken: payload.BootstrapToken,
                TermsAccepted: payload.TermsAccepted,
                Locale: payload.Locale,
                AcceptLanguage: context.Request.Headers.AcceptLanguage.ToString());

            logger.LogInformation("User registration attempt for {Email}", DataMasking.MaskEmail(payload.Email));
            var result = await mediator.Send(command, ct).ConfigureAwait(false);
            CookieHelpers.WriteSessionCookie(context, result.SessionToken, result.ExpiresAt);
            CookieHelpers.WriteUserRoleCookie(context, result.User.Role, result.ExpiresAt);
            logger.LogInformation("User {UserId} registered successfully with role {Role}", result.User.Id, result.User.Role);

            return Results.Json(new { user = result.User, expiresAt = result.ExpiresAt });
        }).RequireRateLimiting("AuthRegister")
          .RequirePublicRegistration();
    }

    private static void MapLoginEndpoint(RouteGroupBuilder group)
    {
        // SEC-05: Rate limit login to 10 req/min per IP
        group.MapPost("/auth/login", async (HttpContext context, IMediator mediator, IConfigurationService configService, ILogger<Program> logger, CancellationToken ct) =>
        {
            LoginPayload? payload;
            try
            {
                payload = await context.Request.ReadFromJsonAsync<LoginPayload>(ct).ConfigureAwait(false);
            }
            catch (System.Text.Json.JsonException)
            {
                return Results.BadRequest(new { error = "Invalid request payload" });
            }

            if (payload == null)
            {
                logger.LogWarning("Login failed: payload is null");
                return Results.BadRequest(new { error = "Invalid request payload" });
            }

            var command = new DddLoginCommand(
                Email: payload.Email,
                Password: payload.Password,
                IpAddress: context.Connection.RemoteIpAddress?.ToString(),
                UserAgent: context.Request.Headers.UserAgent.ToString());

            logger.LogInformation("Login attempt for {Email}", DataMasking.MaskEmail(payload.Email));
            var result = await mediator.Send(command, ct).ConfigureAwait(false);

            if (result.RequiresTwoFactor)
            {
                logger.LogInformation("User requires 2FA, temp session created");
                return Results.Json(new
                {
                    requiresTwoFactor = true,
                    sessionToken = result.TempSessionToken,
                    message = "Two-factor authentication required"
                });
            }

            if (result.User == null || result.SessionToken == null)
            {
                logger.LogWarning("Login failed for {Email}: missing user or session token", DataMasking.MaskEmail(payload.Email));
                CookieHelpers.RemoveSessionCookie(context);
                return Results.Json(new { error = "Invalid email or password" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            // I2 + F5 (auth security fixes): the Session aggregate is the
            // source of truth for ExpiresAt. The handler returns it as a
            // non-nullable field on LoginResponse, so the endpoint no
            // longer falls back to a config-recomputed value (which could
            // diverge from the persisted user_sessions.expires_at row).
            var expiresAt = result.ExpiresAt;
            CookieHelpers.WriteSessionCookie(context, result.SessionToken, expiresAt);
            CookieHelpers.WriteUserRoleCookie(context, result.User.Role, expiresAt);
            logger.LogInformation("User {UserId} logged in successfully with role {Role}", result.User.Id, result.User.Role);

            return Results.Json(new { user = result.User, expiresAt });
        }).RequireRateLimiting("AuthLogin");
    }

    private static void MapLogoutEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/auth/logout", async (HttpContext context, IMediator mediator, ILogger<Program> logger, CancellationToken ct) =>
        {
            var sessionCookieName = CookieHelpers.GetSessionCookieName(context);

            // R5 (auth security fixes): a logout call without a session
            // cookie is either a bug in the client or a probe — there is
            // nothing to log out. Returning 200 OK was misleading because
            // the response was indistinguishable from "I had a session and
            // it's been revoked". Surface as 401 so clients (and metrics)
            // can distinguish.
            if (!context.Request.Cookies.TryGetValue(sessionCookieName, out var token) ||
                string.IsNullOrWhiteSpace(token))
            {
                CookieHelpers.RemoveSessionCookie(context);
                CookieHelpers.RemoveUserRoleCookie(context);
                return Results.Unauthorized();
            }

            var command = new DddLogoutCommand(SessionToken: token);
            await mediator.Send(command, ct).ConfigureAwait(false);
            logger.LogInformation("User logged out successfully");

            CookieHelpers.RemoveSessionCookie(context);
            CookieHelpers.RemoveUserRoleCookie(context);
            return Results.Json(new { ok = true });
        });
    }

    private static void MapMeEndpoint(RouteGroupBuilder group)
    {
        group.MapGet("/auth/me", async (HttpContext context, IMediator mediator, CancellationToken ct) =>
        {
            var (authenticated, session, _) = context.TryGetActiveSession();
            if (!authenticated || session.SessionId is null)
            {
                return Results.Unauthorized();
            }

            // CQRS: materialize the user DTO via MediatR (replaces inline session.Principal?.Subject).
            var user = await mediator
                .Send(new GetCurrentUserQuery(session.SessionId.Value), ct)
                .ConfigureAwait(false);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            return Results.Json(new { user, expiresAt = session.ExpiresAt });
        });
    }

    /// <summary>
    /// C8 — CSRF bootstrap. Issues an antiforgery token pair: the request
    /// token is returned in the JSON body, and the matching cookie
    /// (X-XSRF-TOKEN, non-HttpOnly) is set as a side effect by
    /// <see cref="Microsoft.AspNetCore.Antiforgery.IAntiforgery.GetAndStoreTokens"/>.
    /// The JS client reads the cookie and echoes the value in an
    /// X-XSRF-TOKEN header on every state-changing request.
    /// </summary>
    private static void MapCsrfTokenEndpoint(RouteGroupBuilder group)
    {
        group.MapGet("/auth/csrf-token", (HttpContext context, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(context);
            return Results.Json(new
            {
                token = tokens.RequestToken,
                headerName = tokens.HeaderName,
            });
        });
    }

    // AUTH-05: Session management endpoints
    private static void MapSessionEndpoints(RouteGroupBuilder group)
    {
        MapSessionStatusEndpoint(group);
        MapSessionExtendEndpoint(group);
        MapUserSessionsEndpoint(group);
        MapSessionIdStatusEndpoint(group);
        MapSessionIdExtendEndpoint(group);
        MapSessionRevokeEndpoint(group);
        MapRevokeAllSessionsEndpoint(group);
    }

    private static void MapSessionStatusEndpoint(RouteGroupBuilder group)
    {
        group.MapGet("/auth/session/status", (
            HttpContext context,
            IMediator mediator,
            IConfiguration config,
            CancellationToken ct) =>
        {
            // Require authentication
            var (authenticated, session, error) = context.TryGetActiveSession();
            if (!authenticated) return error!;

            // Calculate remaining time
            var now = DateTime.UtcNow;
            var remainingTime = session.ExpiresAt - now;
            var remainingMinutes = (int)Math.Max(0, remainingTime?.TotalMinutes ?? 0);

            // Return session status from already-authenticated session
            var response = new SessionStatusResponse(
                session.ExpiresAt ?? DateTime.UtcNow.AddDays(30),
                session.LastSeenAt ?? DateTime.UtcNow,
                remainingMinutes
            );

            return Results.Json(response);
        });
    }

    private static void MapSessionExtendEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/auth/session/extend", async (
            HttpContext context,
            IMediator mediator,
            CancellationToken ct) =>
        {
            // Require authentication
            var (authenticated, session, error) = context.TryGetActiveSession();
            if (!authenticated) return error!;

            // Get session token hash from cookie
            var sessionCookieName = CookieHelpers.GetSessionCookieName(context);
            if (!context.Request.Cookies.TryGetValue(sessionCookieName, out var token) || string.IsNullOrWhiteSpace(token))
            {
                return Results.Unauthorized();
            }

            // C1 fix: use SessionTokenHasher (single source of truth) so the lookup hash
            // matches Session.TokenHash storage. Inline SHA256 over UTF-8(cookie) was a bug
            // because storage hashes the *decoded* random bytes, not the Base-64 string.
            string tokenHash;
            try
            {
                tokenHash = Api.BoundedContexts.Authentication.Domain.ValueObjects.SessionTokenHasher
                    .HashFromCookie(token);
            }
            catch (Api.SharedKernel.Domain.Exceptions.ValidationException)
            {
                return Results.Unauthorized();
            }

            // Look up session by token hash via CQRS query
            var dbSession = await mediator.Send(new GetSessionByTokenHashQuery(tokenHash), ct).ConfigureAwait(false);

            if (dbSession == null)
            {
                return Results.Unauthorized();
            }

            // Use CQRS Command to extend session (default 30 days extension)
            var command = new ExtendSessionCommand(
                dbSession.Id,
                session!.Principal!.Subject.Id,
                ExtensionDuration: null  // Use default from Session.DefaultLifetime
            );
            var response = await mediator.Send(command, ct).ConfigureAwait(false);

            if (!response.Success)
            {
                return Results.BadRequest(new { error = response.ErrorMessage });
            }

            return Results.Json(new { expiresAt = response.NewExpiresAt });
        });
    }

    private static void MapUserSessionsEndpoint(RouteGroupBuilder group)
    {
        group.MapGet("/users/me/sessions", async (HttpContext context, IMediator mediator, CancellationToken ct = default) =>
        {
            var (authenticated, session, error) = context.TryGetActiveSession();
            if (!authenticated) return error!;

            var query = new GetUserSessionsQuery(session!.Principal!.Subject.Id);
            var sessions = await mediator.Send(query, ct).ConfigureAwait(false);
            return Results.Json(sessions);
        });
    }

    private static void MapSessionIdStatusEndpoint(RouteGroupBuilder group)
    {
        group.MapGet("/auth/sessions/{sessionId:guid}/status", async (
            Guid sessionId,
            HttpContext context,
            IMediator mediator,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            // Require authentication
            if (!context.User.Identity?.IsAuthenticated ?? true)
            {
                return Results.Unauthorized();
            }

            // Extract user ID and role from claims
            var userIdClaim = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim) || !Guid.TryParse(userIdClaim, out var userId))
            {
                return Results.Unauthorized();
            }

            var role = context.User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value ?? "user";
            // #3994: a superadmin counts as an admin. An unknown role claim is not an admin.
            var isAdmin = Role.TryParse(role, out var parsedRole) && parsedRole.HasPermission(Role.Admin);

            // Execute query via CQRS
            var query = new GetSessionStatusQuery(sessionId, userId, isAdmin);
            var result = await mediator.Send(query, ct).ConfigureAwait(false);

            if (result == null)
            {
                return Results.NotFound(new { error = "Session not found or access denied" });
            }

            return Results.Json(result);
        }).RequireAuthorization();
    }

    private static void MapSessionIdExtendEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/auth/sessions/{sessionId:guid}/extend", async (
            Guid sessionId,
            HttpContext context,
            IMediator mediator,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            // Require authentication
            if (!context.User.Identity?.IsAuthenticated ?? true)
            {
                return Results.Unauthorized();
            }

            // Extract user ID from claims
            var userIdClaim = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim) || !Guid.TryParse(userIdClaim, out var userId))
            {
                return Results.Unauthorized();
            }

            // Execute command via CQRS (with rate limiting)
            var command = new ExtendSessionCommand(sessionId, userId);
            var result = await mediator.Send(command, ct).ConfigureAwait(false);

            if (!result.Success)
            {
                // Check if it's a rate limit error
                if (result.ErrorMessage?.Contains("Rate limit exceeded") is true)
                {
                    return Results.Json(new { error = result.ErrorMessage }, statusCode: 429);
                }

                return Results.BadRequest(new { error = result.ErrorMessage });
            }

            // R4 (auth security fixes): only refresh the response cookie when
            // the {sessionId} in the URL matches the session the request was
            // authenticated with. Pre-fix the cookie was rewritten on every
            // successful extend regardless of which session was extended —
            // so extending a "phone" session from a "laptop" tab would
            // overwrite the laptop's cookie expiration with the phone's
            // (or, more subtly, leave the cookie value pointing at the
            // current session but with the phone's new ExpiresAt — a
            // mis-attributed lifetime). Now: extend always succeeds at the
            // DB level (the handler already verifies ownership via userId),
            // but the cookie refresh is gated on currentSession.SessionId == sessionId.
            var (authenticated, currentSession, _) = context.TryGetActiveSession();
            var isCurrentSession = authenticated
                && currentSession.SessionId.HasValue
                && currentSession.SessionId.Value == sessionId;

            if (isCurrentSession && result.NewExpiresAt.HasValue)
            {
                var sessionCookieName = CookieHelpers.GetSessionCookieName(context);
                var currentSessionToken = context.Request.Cookies[sessionCookieName];
                if (!string.IsNullOrEmpty(currentSessionToken))
                {
                    CookieHelpers.WriteSessionCookie(context, currentSessionToken, result.NewExpiresAt.Value);
                    logger.LogInformation(
                        "Session cookie refreshed for current session {SessionId}, new expiration: {ExpiresAt}",
                        sessionId,
                        result.NewExpiresAt.Value);
                }
            }

            return Results.Json(new { ok = true, expiresAt = result.NewExpiresAt });
        }).RequireAuthorization();
    }

    private static void MapSessionRevokeEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/auth/sessions/{sessionId:guid}/revoke", async (
            Guid sessionId,
            HttpContext context,
            IMediator mediator,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            // Require authentication
            if (!context.User.Identity?.IsAuthenticated ?? true)
            {
                return Results.Unauthorized();
            }

            // Extract user ID and role from claims
            var userIdClaim = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim) || !Guid.TryParse(userIdClaim, out var userId))
            {
                return Results.Unauthorized();
            }

            var role = context.User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value ?? "user";
            // #3994: a superadmin counts as an admin. An unknown role claim is not an admin.
            var isAdmin = Role.TryParse(role, out var parsedRole) && parsedRole.HasPermission(Role.Admin);

            // Execute command via CQRS
            var command = new RevokeSessionCommand(sessionId, userId, isAdmin);
            var result = await mediator.Send(command, ct).ConfigureAwait(false);

            if (!result.Success)
            {
                return Results.BadRequest(new { error = result.ErrorMessage });
            }

            return Results.Json(new { ok = true, message = "Session revoked successfully" });
        })
        .AddEndpointFilter<Api.Infrastructure.Filters.AntiforgeryEndpointFilter>() // C8: CSRF
        .RequireAuthorization();
    }

    private static void MapRevokeAllSessionsEndpoint(RouteGroupBuilder group)
    {
        // Issue #2056: Logout from all devices (revoke all sessions except optionally the current one)
        group.MapPost("/auth/sessions/revoke-all", async (
            [FromBody] LogoutAllDevicesPayload? payload,
            HttpContext context,
            IMediator mediator,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            // Require authentication
            var (authenticated, session, error) = context.TryGetActiveSession();
            if (!authenticated) return error!;

            var userId = session!.Principal!.Subject.Id;

            // Get current session token hash for optional exclusion
            // C1 fix: SessionTokenHasher is the single source of truth — must match Session.TokenHash storage.
            string? currentTokenHash = null;
            var sessionCookieName = CookieHelpers.GetSessionCookieName(context);
            if (context.Request.Cookies.TryGetValue(sessionCookieName, out var token) && !string.IsNullOrWhiteSpace(token))
            {
                try
                {
                    currentTokenHash = Api.BoundedContexts.Authentication.Domain.ValueObjects.SessionTokenHasher
                        .HashFromCookie(token);
                }
                catch (Api.SharedKernel.Domain.Exceptions.ValidationException)
                {
                    // Malformed cookie — treat as "no current session to exclude".
                    currentTokenHash = null;
                }
            }

            // Execute command via CQRS
            var command = new LogoutAllDevicesCommand(
                UserId: userId,
                CurrentSessionTokenHash: currentTokenHash,
                IncludeCurrentSession: payload?.IncludeCurrentSession ?? false,
                Password: payload?.Password
            );
            var result = await mediator.Send(command, ct).ConfigureAwait(false);

            if (!result.Success)
            {
                logger.LogWarning("Failed to logout all devices for user {UserId}: {Error}", userId, result.ErrorMessage);
                return Results.BadRequest(new { error = result.ErrorMessage });
            }

            // If current session was revoked, clear the cookie
            if (result.CurrentSessionRevoked)
            {
                CookieHelpers.RemoveSessionCookie(context);
            }

            logger.LogInformation(
                "User {UserId} logged out of {Count} devices. Current session revoked: {CurrentRevoked}",
                userId, result.RevokedSessionCount, result.CurrentSessionRevoked);

            return Results.Json(new
            {
                ok = true,
                revokedCount = result.RevokedSessionCount,
                currentSessionRevoked = result.CurrentSessionRevoked,
                message = result.RevokedSessionCount > 0
                    ? $"Successfully logged out of {result.RevokedSessionCount} device(s)"
                    : "No other active sessions to revoke"
            });
        })
        .AddEndpointFilter<Api.Infrastructure.Filters.AntiforgeryEndpointFilter>() // C8: CSRF
        .RequireAuthorization()
        .WithName("LogoutAllDevices")
        .WithTags("Authentication", "Sessions")
        .WithSummary("Logout from all devices")
        .WithDescription("Revokes all active sessions for the current user. Optionally exclude the current session or include it with confirmation. Password verification can be required for additional security.")
        .Produces(200)
        .Produces(400)
        .Produces(401);
    }

    // ISSUE-124: Accept invitation (public, unauthenticated)
    private static void MapAcceptInvitationEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/auth/accept-invitation", async (
            HttpContext context,
            IMediator mediator,
            IConfigurationService configService,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            AcceptInvitationPayload? payload;
            try
            {
                payload = await context.Request.ReadFromJsonAsync<AcceptInvitationPayload>(ct).ConfigureAwait(false);
            }
            catch (System.Text.Json.JsonException)
            {
                return Results.BadRequest(new { error = "Invalid request payload" });
            }

            if (payload == null)
            {
                return Results.BadRequest(new { error = "Invalid request payload" });
            }

            if (string.IsNullOrWhiteSpace(payload.Token) ||
                string.IsNullOrWhiteSpace(payload.Password) ||
                string.IsNullOrWhiteSpace(payload.ConfirmPassword))
            {
                return Results.BadRequest(new { error = "Token, password, and confirmPassword are required" });
            }

            logger.LogInformation("Invitation acceptance attempt");

            var command = new AcceptInvitationCommand(
                payload.Token,
                payload.Password,
                payload.ConfirmPassword,
                context.Request.Headers.AcceptLanguage.ToString());

            var result = await mediator.Send(command, ct).ConfigureAwait(false);

            // Set auth cookie for immediate login (follows existing login pattern)
            var sessionExpirationDays = (await configService.GetValueAsync<int?>("Authentication:SessionManagement:SessionExpirationDays", 30).ConfigureAwait(false)) ?? 30;
            var expiresAt = DateTime.UtcNow.AddDays(sessionExpirationDays);
            CookieHelpers.WriteSessionCookie(context, result.SessionToken, expiresAt);
            CookieHelpers.WriteUserRoleCookie(context, result.User.Role, expiresAt);

            logger.LogInformation("User {UserId} created via invitation and logged in with role {Role}",
                result.User.Id, result.User.Role);

            return Results.Json(new { user = result.User, expiresAt });
        })
        .WithName("AcceptInvitation")
        .WithTags("Authentication", "Invitations")
        .WithSummary("Accept an invitation and create an account")
        .WithDescription("Validates the invitation token, creates the user account, and returns a session for immediate login.")
        .RequireRateLimiting("AuthInvitation") // I11: dedicated invitation policy (20/min/IP)
        .Produces(200)
        .Produces(400);
    }

    // ISSUE-124: Validate invitation token (public, unauthenticated)
    private static void MapValidateInvitationEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/auth/validate-invitation", async (
            HttpContext context,
            IMediator mediator,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            ValidateInvitationPayload? payload;
            try
            {
                payload = await context.Request.ReadFromJsonAsync<ValidateInvitationPayload>(ct).ConfigureAwait(false);
            }
            catch (System.Text.Json.JsonException)
            {
                return Results.BadRequest(new { error = "Invalid request payload" });
            }

            if (payload == null || string.IsNullOrWhiteSpace(payload.Token))
            {
                return Results.BadRequest(new { error = "Token is required" });
            }

            logger.LogInformation("Invitation token validation attempt");

            var query = new ValidateInvitationTokenQuery(payload.Token);
            var result = await mediator.Send(query, ct).ConfigureAwait(false);

            return Results.Ok(result);
        })
        .WithName("ValidateInvitationToken")
        .WithTags("Authentication", "Invitations")
        .WithSummary("Validate an invitation token")
        .WithDescription("Checks whether an invitation token is valid without consuming it. Returns email and display name for valid tokens, or a uniform error reason (\"invalid\" or \"already_used\") to prevent state enumeration.")
        .RequireRateLimiting("AuthInvitation") // I11: dedicated invitation policy (20/min/IP)
        .Produces(200)
        .Produces(400);
    }

    // ISSUE-124: Activate invited account (public, unauthenticated)
    private static void MapActivateAccountEndpoint(RouteGroupBuilder group)
    {
        group.MapPost("/auth/activate-account", async (
            HttpContext context,
            IMediator mediator,
            IConfigurationService configService,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            ActivateAccountPayload? payload;
            try
            {
                payload = await context.Request.ReadFromJsonAsync<ActivateAccountPayload>(ct).ConfigureAwait(false);
            }
            catch (System.Text.Json.JsonException)
            {
                return Results.BadRequest(new { error = "Invalid request payload" });
            }

            if (payload == null)
            {
                return Results.BadRequest(new { error = "Invalid request payload" });
            }

            if (string.IsNullOrWhiteSpace(payload.Token) || string.IsNullOrWhiteSpace(payload.Password))
            {
                return Results.BadRequest(new { error = "Token and password are required" });
            }

            logger.LogInformation("Account activation attempt via invitation token");

            var command = new ActivateInvitedAccountCommand(
                payload.Token, payload.Password, context.Request.Headers.AcceptLanguage.ToString());
            var result = await mediator.Send(command, ct).ConfigureAwait(false);

            // Set auth cookie for immediate login (follows existing login pattern)
            var sessionExpirationDays = (await configService.GetValueAsync<int?>("Authentication:SessionManagement:SessionExpirationDays", 30).ConfigureAwait(false)) ?? 30;
            var expiresAt = DateTime.UtcNow.AddDays(sessionExpirationDays);
            CookieHelpers.WriteSessionCookie(context, result.SessionToken, expiresAt);

            logger.LogInformation("Account activated via invitation, session created");

            return Results.Ok(new { sessionToken = result.SessionToken, requiresOnboarding = result.RequiresOnboarding });
        })
        .WithName("ActivateInvitedAccount")
        .WithTags("Authentication", "Invitations")
        .WithSummary("Activate an invited account by setting a password")
        .WithDescription("Activates a pending invited user account. Sets the password, transitions the user to Active status, creates a session, and returns a session token for immediate login.")
        .RequireRateLimiting("AuthInvitation") // I11: dedicated invitation policy (20/min/IP)
        .Produces(200)
        .Produces(400);
    }

    // I1 (auth security fixes): the GET /auth/validate-invitation endpoint
    // was removed — tokens in URL query strings leak via server access logs,
    // browser history, and Referer headers. The POST variant (token in
    // request body) is the canonical way to validate an invitation.
}

/// <summary>
/// Payload for accepting an invitation (Issue #124).
/// </summary>
internal record AcceptInvitationPayload(string Token, string Password, string ConfirmPassword);

/// <summary>
/// Payload for validating an invitation token (Issue #124).
/// </summary>
internal record ValidateInvitationPayload(string Token);

/// <summary>
/// Payload for activating an invited account (Issue #124).
/// </summary>
internal record ActivateAccountPayload(string Token, string Password);
