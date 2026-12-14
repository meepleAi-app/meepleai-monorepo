using Api.BoundedContexts.Authentication.Domain.Constants;
using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.Exceptions;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.SharedKernel.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Models;
using Api.Services;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using Api.BoundedContexts.SecurityAudit.Application.Services;

namespace Api.BoundedContexts.Authentication.Application.Commands.OAuth;

/// <summary>
/// Handles OAuth callback processing with full CQRS implementation.
/// Business logic: CSRF validation → Token exchange → User creation/linking → Token encryption → Session creation.
/// Infrastructure delegation: Provider HTTP communication via IOAuthService.
/// </summary>
internal sealed class HandleOAuthCallbackCommandHandler : ICommandHandler<HandleOAuthCallbackCommand, HandleOAuthCallbackResult>
{
    private const string EncryptionPurpose = "OAuthTokens";

    private readonly IOAuthService _oauthService;
    private readonly IMediator _mediator;
    private readonly ILogger<HandleOAuthCallbackCommandHandler> _logger;
    private readonly IEncryptionService _encryptionService;
    private readonly TimeProvider _timeProvider;
    private readonly MeepleAiDbContext _db;
    private readonly IUserRepository _userRepository;
    private readonly IAuditLogger _auditLogger;

    public HandleOAuthCallbackCommandHandler(
        IOAuthService oauthService,
        IMediator mediator,
        ILogger<HandleOAuthCallbackCommandHandler> logger,
        IEncryptionService encryptionService,
        TimeProvider timeProvider,
        MeepleAiDbContext db,
        IUserRepository userRepository,
        IAuditLogger auditLogger)
    {
        _oauthService = oauthService ?? throw new ArgumentNullException(nameof(oauthService));
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _encryptionService = encryptionService ?? throw new ArgumentNullException(nameof(encryptionService));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
    }

    public async Task<HandleOAuthCallbackResult> Handle(HandleOAuthCallbackCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // NOTE: Defensive validation for direct handler invocation (tests bypass MediatR pipeline)
        // Production: HandleOAuthCallbackCommandValidator executes via MediatR ValidationBehavior
        // Tests: Direct handler.Handle() calls require inline validation
        if (string.IsNullOrWhiteSpace(command.Provider))
        {
            return new HandleOAuthCallbackResult
            {
                Success = false,
                ErrorMessage = "OAuth provider is required"
            };
        }

        var supportedProviders = new[] { "google", "github", "discord" };
        if (!supportedProviders.Contains(command.Provider, StringComparer.OrdinalIgnoreCase))
        {
            return new HandleOAuthCallbackResult
            {
                Success = false,
                ErrorMessage = $"Unsupported OAuth provider: {command.Provider}. Supported providers: google, github, discord"
            };
        }

        if (string.IsNullOrWhiteSpace(command.Code))
        {
            return new HandleOAuthCallbackResult
            {
                Success = false,
                ErrorMessage = "Authorization code is required"
            };
        }

        if (string.IsNullOrWhiteSpace(command.State))
        {
            return new HandleOAuthCallbackResult
            {
                Success = false,
                ErrorMessage = "State parameter is required"
            };
        }

        // Use transaction for atomic user creation + OAuth linking + session creation
        // Note: InMemory database doesn't support transactions (test scenario)
        // Issue #2648: NpgsqlRetryingExecutionStrategy requires wrapping transactions in ExecuteAsync
        bool isInMemory;
        try
        {
            isInMemory = string.Equals(_db.Database.ProviderName, "Microsoft.EntityFrameworkCore.InMemory", StringComparison.Ordinal);
        }
        catch (ObjectDisposedException ex)
        {
            // Database context disposed - connection unavailable (simulated in tests, or real connection failure)
            _logger.LogError(ex, "Database connection unavailable during OAuth callback");
            return new HandleOAuthCallbackResult
            {
                Success = false,
                ErrorMessage = "Database connection error. Please try again."
            };
        }

        // #5162: the provider is asked once, before any transaction. The state is single-use and so is the code: run
        // again by a retry of the execution strategy, the exchange answered «Invalid state parameter. Possible CSRF
        // attack.» to a sign-in whose only fault was a commit that failed for a moment.
        var (signIn, refused) = await SignInWithProviderAsync(command).ConfigureAwait(false);
        if (signIn is null)
        {
            return refused!;
        }

        // For InMemory database (tests), execute directly without transaction
        var result = isInMemory
            ? await ExecuteOAuthCallbackAsync(command, signIn, transaction: null, cancellationToken).ConfigureAwait(false)
            : await ExecuteInTransactionAsync(command, signIn, cancellationToken).ConfigureAwait(false);

        // #3838: audited only once the transaction has committed. The audit logger writes on its own connection, so
        // logging inside the transaction would record a link or a login that the rollback then undoes.
        if (result is { Success: true, UserId: { } userId })
        {
            await AuditSignInAsync(command, result, userId, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private async Task<HandleOAuthCallbackResult> ExecuteInTransactionAsync(
        HandleOAuthCallbackCommand command,
        ProviderSignIn signIn,
        CancellationToken cancellationToken)
    {
        // For real database, wrap in execution strategy to support retrying execution strategy.
        // #5162: every attempt starts from the tracker as it was here. A failed attempt left its rows in it — a new
        // user still Added after a failed save, accepted ones after a failed commit — and the retry worked on them.
        try
        {
            return await _db.ExecuteRewindingAsync(async ct =>
            {
                var transaction = await _db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                try
                {
                    var result = await ExecuteOAuthCallbackAsync(command, signIn, transaction, ct).ConfigureAwait(false);

                    if (result.Success)
                    {
                        await transaction.CommitAsync(ct).ConfigureAwait(false);
                    }

                    return result;
                }
                finally
                {
                    await transaction.DisposeAsync().ConfigureAwait(false);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (PersistenceFailure.IsInfrastructure(ex))
        {
            // The database stayed unavailable through every retry (RetryLimitExceededException), or failed in a way
            // the strategy does not retry: EF unwraps only a DbUpdateException, and IsLeftToTheStrategy reads the
            // whole chain. Both get the answer of a context that is gone, not a 500.
            _logger.LogError(ex, "Database unavailable during OAuth callback for provider {Provider}", command.Provider);
            return new HandleOAuthCallbackResult
            {
                Success = false,
                ErrorMessage = "Database connection error. Please try again."
            };
        }
    }

    /// <summary>What the provider said about the user, asked once per callback (#5162).</summary>
    private sealed record ProviderSignIn(OAuthUserInfo UserInfo, OAuthTokenResponse TokenResponse);

    /// <summary>
    /// Validates the single-use state, exchanges the single-use code and reads the user, outside any transaction:
    /// none of it can run twice. Returns the sign-in, or the result that refuses it.
    /// </summary>
    private async Task<(ProviderSignIn? SignIn, HandleOAuthCallbackResult? Refused)> SignInWithProviderAsync(
        HandleOAuthCallbackCommand command)
    {
        try
        {
            // Step 1: Validate state and exchange code for user info
            var (tokenSuccess, userInfo, tokenResponse) = await ValidateAndExchangeTokenAsync(
                command.Provider, command.State, command.Code).ConfigureAwait(false);
            if (!tokenSuccess)
            {
                return (null, new HandleOAuthCallbackResult
                {
                    Success = false,
                    ErrorMessage = userInfo as string ?? "OAuth authentication failed"
                });
            }

            // Step 2: Validate user info is not null
            if (userInfo is not OAuthUserInfo oauthUserInfo)
            {
                _logger.LogError("Failed to retrieve user information from OAuth provider {Provider}", command.Provider);
                return (null, new HandleOAuthCallbackResult
                {
                    Success = false,
                    ErrorMessage = "Failed to retrieve user information from OAuth provider"
                });
            }

            return (new ProviderSignIn(oauthUserInfo, tokenResponse!), null);
        }
        catch (OAuthTokenExchangeException ex)
        {
            _logger.LogError(ex, "OAuth token exchange failed for provider {Provider}", command.Provider);
            return (null, new HandleOAuthCallbackResult
            {
                Success = false,
                ErrorMessage = "OAuth token exchange failed. Please try again."
            });
        }
        catch (OAuthUserInfoException ex)
        {
            _logger.LogError(ex, "OAuth user info retrieval failed for provider {Provider}", command.Provider);
            return (null, new HandleOAuthCallbackResult
            {
                Success = false,
                ErrorMessage = "Failed to get user information from OAuth provider. Please try again."
            });
        }
#pragma warning disable CA1031 // Do not catch general exception types
        // HANDLER BOUNDARY: the state store and the provider can fail in ways of their own (Redis down, a malformed
        // answer); the callback answers with a result, as it does for the database part.
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error during OAuth callback for provider {Provider}", command.Provider);
            return (null, new HandleOAuthCallbackResult
            {
                Success = false,
                ErrorMessage = "An unexpected error occurred during OAuth authentication"
            });
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// #3838: an OAuth sign-in is a login, and a first link is an <c>auth.oauth.linked</c> — the highest-risk OAuth
    /// event, since an account matched by email is linked and signed in at once. Neither reached
    /// <c>security_audit_logs</c>: <c>LinkOAuthAccountCommandHandler</c> has no sender, and this handler is where
    /// linking really happens.
    /// </summary>
    private async Task AuditSignInAsync(
        HandleOAuthCallbackCommand command,
        HandleOAuthCallbackResult result,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var provider = command.Provider.ToLowerInvariant();
        if (result.OAuthAccountLinked)
        {
            await _auditLogger.LogAsync(
                AuditEventType.OAuthLinked,
                actorUserId: userId,
                targetUserId: userId,
                ipAddress: command.IpAddress,
                userAgent: command.UserAgent,
                metadata: JsonSerializer.Serialize(new { provider, newUser = result.IsNewUser }),
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        await _auditLogger.LogAsync(
            AuditEventType.LoginSuccess,
            actorUserId: userId,
            targetUserId: userId,
            ipAddress: command.IpAddress,
            userAgent: command.UserAgent,
            metadata: JsonSerializer.Serialize(new { method = "oauth", provider }),
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Executes the OAuth callback logic within an optional transaction context.
    /// Extracted to support both InMemory (tests) and real database with execution strategy.
    /// </summary>
    private async Task<HandleOAuthCallbackResult> ExecuteOAuthCallbackAsync(
        HandleOAuthCallbackCommand command,
        ProviderSignIn signIn,
        IDbContextTransaction? transaction,
        CancellationToken cancellationToken)
    {
        try
        {
            // Steps 1 and 2 (state, code, user info) ran once, before the transaction (#5162).
            // Step 3: Find or create user and link OAuth account
            var (user, isNewUser, linkedNow) = await FindOrCreateUserAsync(
                command.Provider, signIn.UserInfo, signIn.TokenResponse, command.AcceptLanguage, cancellationToken)
                .ConfigureAwait(false);

            // Step 4: Create session for authenticated user
            string sessionToken;
            try
            {
                sessionToken = await CreateSessionForUserAsync(
                    user.Id, command.IpAddress, command.UserAgent, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!IsLeftToTheStrategy(ex, transaction))
            {
                _logger.LogError(ex, "Failed to create session for user {UserId} during OAuth callback", user.Id);

                // I6 (auth security fixes): single compensation path covers
                // both real-DB (transaction rollback) and InMemory (manual
                // cleanup of just-created user/oauth-account) — see
                // RollbackOAuthAttemptAsync.
                await RollbackOAuthAttemptAsync(
                    transaction, command.Provider, user.Id, isNewUser, cancellationToken)
                    .ConfigureAwait(false);

                return new HandleOAuthCallbackResult
                {
                    Success = false,
                    ErrorMessage = "Failed to create session. Please try again."
                };
            }

            // Note: Transaction commit is handled by the caller (ExecuteAsync wrapper for real DB)

            _logger.LogInformation(
                "OAuth callback successful for provider {Provider}, UserId: {UserId}, IsNewUser: {IsNewUser}",
                command.Provider,
                user.Id,
                isNewUser);

            return new HandleOAuthCallbackResult
            {
                UserId = user.Id,
                IsNewUser = isNewUser,
                Success = true,
                SessionToken = sessionToken,
                OAuthAccountLinked = linkedNow,
            };
        }
        // The provider's own failures (token exchange, user info) are answered by SignInWithProviderAsync, before
        // this part runs (#5162).
        catch (SharedKernel.Domain.Exceptions.ValidationException ex)
        {
            _logger.LogError(ex, "Validation failed during OAuth callback for provider {Provider}", command.Provider);
            // I6: unified compensation path. The other catches fire BEFORE
            // FindOrCreateUserAsync mutates the DB, so the InMemory branch
            // is a no-op there; the helper centralises the transaction
            // rollback so we don't duplicate the "if transaction != null"
            // dance in every catch.
            await RollbackOAuthAttemptAsync(
                transaction, command.Provider, userIdToClean: null, isNewUserToClean: false, cancellationToken)
                .ConfigureAwait(false);
            return new HandleOAuthCallbackResult
            {
                Success = false,
                ErrorMessage = ex.Message
            };
        }
        catch (DomainException ex)
        {
            _logger.LogError(ex, "Domain validation failed during OAuth callback for provider {Provider}", command.Provider);
            // I6: unified compensation path. The other catches fire BEFORE
            // FindOrCreateUserAsync mutates the DB, so the InMemory branch
            // is a no-op there; the helper centralises the transaction
            // rollback so we don't duplicate the "if transaction != null"
            // dance in every catch.
            await RollbackOAuthAttemptAsync(
                transaction, command.Provider, userIdToClean: null, isNewUserToClean: false, cancellationToken)
                .ConfigureAwait(false);
            return new HandleOAuthCallbackResult
            {
                Success = false,
                ErrorMessage = ex.Message
            };
        }
#pragma warning disable CA1031 // Do not catch general exception types
#pragma warning disable S125 // Sections of code should not be commented out
        // HANDLER BOUNDARY: COMMAND HANDLER PATTERN - CQRS handler boundary
        // Specific exceptions (ValidationException, DomainException) caught separately above.
        // Generic catch handles unexpected infrastructure failures (DB, network, memory)
        // to prevent exception propagation to API layer. Returns Result<T> pattern.
        // #5162: except a failure of the infrastructure under the execution strategy, which goes up to it — it rolls
        // back and runs this part again. Caught here, a save that failed for a moment ended the sign-in.
#pragma warning restore S125
        catch (Exception ex) when (!IsLeftToTheStrategy(ex, transaction))
        {
            _logger.LogError(ex, "Unexpected error during OAuth callback for provider {Provider}", command.Provider);
            // I6: unified compensation path. The other catches fire BEFORE
            // FindOrCreateUserAsync mutates the DB, so the InMemory branch
            // is a no-op there; the helper centralises the transaction
            // rollback so we don't duplicate the "if transaction != null"
            // dance in every catch.
            await RollbackOAuthAttemptAsync(
                transaction, command.Provider, userIdToClean: null, isNewUserToClean: false, cancellationToken)
                .ConfigureAwait(false);
            return new HandleOAuthCallbackResult
            {
                Success = false,
                ErrorMessage = "An unexpected error occurred during OAuth authentication"
            };
        }
#pragma warning restore CA1031
        // Note: Transaction disposal is handled by 'await using' in the ExecuteAsync wrapper
        // No finally block needed - this avoids double-disposal issues
    }

    /// <summary>
    /// A failure the execution strategy retries — the database slow, unreachable, restarting — when there is a
    /// strategy to retry it, that is, under a transaction (the InMemory path of the tests has neither).
    /// </summary>
    private static bool IsLeftToTheStrategy(Exception ex, IDbContextTransaction? transaction) =>
        transaction is not null && PersistenceFailure.IsInfrastructure(ex);

    /// <summary>
    /// I6 — unified compensation for an OAuth callback that fails after the
    /// DB has been touched. For the real-DB path, the open transaction is
    /// rolled back. For the InMemory provider (used by unit tests, where
    /// transactions are no-ops) we manually undo the user / OAuth-account
    /// creation if those landed before the failure point.
    ///
    /// Calling with <paramref name="userIdToClean"/> = null is the safe
    /// no-op for catches that fire before any DB mutation (token exchange,
    /// user-info retrieval); they only need the transaction rollback.
    /// </summary>
    private async Task RollbackOAuthAttemptAsync(
        IDbContextTransaction? transaction,
        string provider,
        Guid? userIdToClean,
        bool isNewUserToClean,
        CancellationToken cancellationToken)
    {
        if (transaction != null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        // InMemory path (Issue #2600): no transactions, so undo by hand.
        if (userIdToClean is null)
        {
            return; // nothing was persisted yet
        }

        // Issue #3866: `.AsTracking()` on both reads below. The DbContext default is NoTracking
        // (PERF-06), so each of them returned a SECOND instance of a row this very scope had just
        // created and is still tracking; Remove() then threw "cannot be tracked because another
        // instance with the same key value is already being tracked". The exception escaped this
        // compensation helper into the generic catch of the caller, which reported an unrelated
        // error message AND left the compensation undone. With tracking, identity resolution hands
        // back the instance already in the tracker and Remove() operates on it.
        var providerLower = provider.ToLowerInvariant();
        var oauthAccountToRemove = await _db.OAuthAccounts
            .AsTracking()
            .FirstOrDefaultAsync(
                o => o.UserId == userIdToClean.Value && o.Provider == providerLower,
                cancellationToken)
            .ConfigureAwait(false);

        if (oauthAccountToRemove != null)
        {
            _db.OAuthAccounts.Remove(oauthAccountToRemove);
        }

        if (isNewUserToClean)
        {
            var userToRemove = await _db.Users
                .AsTracking()
                .FirstOrDefaultAsync(u => u.Id == userIdToClean.Value, cancellationToken)
                .ConfigureAwait(false);
            if (userToRemove != null)
            {
                _db.Users.Remove(userToRemove);
            }
        }

        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Validates state token, exchanges code for access token, and gets user info.
    /// Returns (success, userInfo or errorMessage, tokenResponse).
    /// </summary>
    private async Task<(bool success, object userInfoOrError, OAuthTokenResponse? tokenResponse)> ValidateAndExchangeTokenAsync(
        string provider,
        string state,
        string code
                )
    {
        // Validate CSRF state token
        var isStateValid = await _oauthService.ValidateStateAsync(state).ConfigureAwait(false);
        if (!isStateValid)
        {
            _logger.LogWarning("Invalid OAuth state parameter for provider {Provider}", provider);
            return (false, "Invalid state parameter. Possible CSRF attack.", null);
        }

        // Exchange authorization code for access token
        OAuthTokenResponse tokenResponse;
        try
        {
            tokenResponse = await _oauthService.ExchangeCodeForTokenAsync(provider, code).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "HTTP error during OAuth token exchange. Provider: {Provider}", provider);
            return (false, "OAuth token exchange failed due to provider error. Please try again.", null);
        }
        catch (OAuthTokenExchangeException ex)
        {
            _logger.LogError(ex, "Failed to exchange OAuth code for token. Provider: {Provider}", provider);
            return (false, "OAuth token exchange failed. Please try again.", null);
        }
        catch (TaskCanceledException ex)
        {
            _logger.LogError(ex, "Timeout during OAuth token exchange. Provider: {Provider}", provider);
            return (false, "OAuth token exchange timed out. Please try again.", null);
        }

        // Get user info from provider
        OAuthUserInfo? userInfo;
        try
        {
            userInfo = await _oauthService.GetUserInfoAsync(provider, tokenResponse.AccessToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "HTTP error retrieving user info from OAuth provider. Provider: {Provider}", provider);
            return (false, "Failed to get user information from OAuth provider. Please try again.", null);
        }
        catch (OAuthUserInfoException ex)
        {
            _logger.LogError(ex, "Failed to get user info from OAuth provider. Provider: {Provider}", provider);
            return (false, "Failed to get user information from OAuth provider. Please try again.", null);
        }
        catch (TaskCanceledException ex)
        {
            _logger.LogError(ex, "Timeout retrieving user info from OAuth provider. Provider: {Provider}", provider);
            return (false, "OAuth provider timed out. Please try again.", null);
        }

        // Validate user info is not null
        if (userInfo == null)
        {
            _logger.LogError("OAuth provider {Provider} returned null user information", provider);
            return (false, "Failed to retrieve user information from OAuth provider. Please try again.", null);
        }

        // Validate user info contains required email
        if (string.IsNullOrEmpty(userInfo.Email))
        {
            _logger.LogError("OAuth provider {Provider} did not return email address", provider);
            return (false, "OAuth provider did not provide email address. Please check your account settings.", null);
        }

        return (true, userInfo, tokenResponse);
    }

    /// <summary>
    /// Finds existing user or creates new user, and links OAuth account.
    /// Returns (user, isNewUser).
    /// </summary>
    private async Task<(UserEntity user, bool isNewUser, bool linkedNow)> FindOrCreateUserAsync(
        string provider,
        OAuthUserInfo? userInfo,
        OAuthTokenResponse tokenResponse,
        string? acceptLanguage,
        CancellationToken cancellationToken)
    {
        // Find existing OAuth account
        // Note: Provider is stored lowercase in DB, so direct comparison is safe
        var providerLower = provider.ToLowerInvariant();
        var oauthAccount = await _db.OAuthAccounts
            .Include(oa => oa.User)
            // #3866: tracked on purpose — the write below only reaches the DB on a tracked entity (production defaults to NoTracking, PERF-06).
            .AsTracking()
            .FirstOrDefaultAsync(oa =>
                oa.Provider == providerLower &&
                oa.ProviderUserId == userInfo!.Id, cancellationToken).ConfigureAwait(false);

        UserEntity? user;
        bool isNewUser = false;

        if (oauthAccount != null)
        {
            // Existing OAuth account - update token
            if (oauthAccount.User == null)
            {
                throw new DomainException("Account data inconsistency detected. Please contact support.");
            }

            user = oauthAccount.User;

            // Issue #3672: Verify email for existing OAuth users BEFORE updating tokens
            // Must be before UpdateOAuthTokenAsync to ensure changes are tracked
            if (!user.EmailVerified)
            {
                var now = _timeProvider.GetUtcNow().UtcDateTime;
                user.EmailVerified = true;
                user.EmailVerifiedAt = now;
                user.VerificationGracePeriodEndsAt = null;
                _logger.LogInformation("Email verified for existing OAuth user {UserId} (retroactive fix)", user.Id);
            }

            await UpdateOAuthTokenAsync(oauthAccount, tokenResponse, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("OAuth login for existing account. Provider: {Provider}, UserId: {UserId}", provider, user.Id);
        }
        else
        {
            // Check if user exists with same email (auto-link for MVP)
            // Note: Direct comparison - PostgreSQL email column uses citext or has case-insensitive index
            user = await _db.Users.FirstOrDefaultAsync(u => u.Email == userInfo!.Email, cancellationToken).ConfigureAwait(false);

            if (user == null)
            {
                // C3+I8: route OAuth provisioning through the User aggregate factory
                // so the domain invariants (Email/Role value objects, defaults from
                // the standard ctor) and the UserCreatedViaOAuthEvent domain event
                // are produced. PasswordHash is left null — the canonical OAuth-only
                // marker — replacing the legacy GenerateRandomPasswordHash() call
                // which stamped a 32-byte random Base64 string that was never a
                // valid PBKDF2 hash.
                // R3 (auth security fixes): if the OAuth provider didn't
                // send a display name, fall back to a random Player-{ShortGuid}
                // — never to the email local-part. #5333: a provider's name with
                // an «@» is an address, and gets the same. The user can change it
                // later via /users/profile.

                var domainUser = User.CreateForOAuth(
                    id: Guid.NewGuid(),
#pragma warning disable CS8602
                    email: new Email(userInfo.Email.ToLowerInvariant()),
#pragma warning restore CS8602
                    displayName: DisplayNameWithoutAddress.OrGenerated(userInfo.Name),
                    role: Role.User,
                    tier: null,
                    oauthProvider: providerLower,
                    timeProvider: _timeProvider,
                    language: UserLanguage.Resolve(null, acceptLanguage));

                await _userRepository.AddAsync(domainUser, cancellationToken).ConfigureAwait(false);
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                // Re-fetch as tracked UserEntity for the OAuth account linking path
                // below, which still works against the persistence model directly.
                user = await _db.Users.AsTracking()
                    .SingleAsync(u => u.Id == domainUser.Id, cancellationToken)
                    .ConfigureAwait(false);
                isNewUser = true;
                _logger.LogInformation("Created new user via OAuth. Provider: {Provider}, UserId: {UserId}", provider, user.Id);
            }
            else
            {
                _logger.LogInformation("Linking OAuth to existing user. Provider: {Provider}, UserId: {UserId}", provider, user.Id);

                // Issue #3672: Mark email as verified when linking OAuth account
                // Rationale: If OAuth provider verified the email, we can trust it
                if (!user.EmailVerified)
                {
                    var now = _timeProvider.GetUtcNow().UtcDateTime;
                    user.EmailVerified = true;
                    user.EmailVerifiedAt = now;
                    user.VerificationGracePeriodEndsAt = null; // Clear grace period if any
                    await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    _logger.LogInformation("Email verified via OAuth linking for user {UserId}", user.Id);
                }
            }

            // Create OAuth account link
            await CreateOAuthAccountAsync(user.Id, provider, userInfo!, tokenResponse, cancellationToken).ConfigureAwait(false);
            return (user, isNewUser, true);
        }

        return (user, isNewUser, false);
    }

    /// <summary>
    /// Creates session for authenticated user via MediatR.
    /// </summary>
    private async Task<string> CreateSessionForUserAsync(
        Guid userId,
        string? ipAddress,
        string? userAgent,
        CancellationToken cancellationToken)
    {
        var createSessionCommand = new CreateSessionCommand(
            UserId: userId,
            IpAddress: ipAddress ?? "unknown",
            UserAgent: userAgent ?? "unknown");

        var sessionResponse = await _mediator.Send(createSessionCommand, cancellationToken).ConfigureAwait(false);

        return sessionResponse.SessionToken;
    }

    /// <summary>
    /// Creates OAuth account link with encrypted tokens (business logic - moved from OAuthService)
    /// </summary>
    private async Task CreateOAuthAccountAsync(Guid userId,
        string provider,
        OAuthUserInfo userInfo,
        OAuthTokenResponse tokenResponse,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var expiresAt = tokenResponse.ExpiresIn.HasValue
            ? now.AddSeconds(tokenResponse.ExpiresIn.Value)
            : (DateTime?)null;

        var accessTokenEncrypted = await _encryptionService.EncryptAsync(tokenResponse.AccessToken, EncryptionPurpose).ConfigureAwait(false);
        var refreshTokenEncrypted = tokenResponse.RefreshToken != null
            ? await _encryptionService.EncryptAsync(tokenResponse.RefreshToken, EncryptionPurpose)
.ConfigureAwait(false) : null;

        var oauthAccount = new OAuthAccountEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Provider = provider.ToLowerInvariant(),
            ProviderUserId = userInfo.Id,
            AccessTokenEncrypted = accessTokenEncrypted,
            RefreshTokenEncrypted = refreshTokenEncrypted,
            TokenExpiresAt = expiresAt,
            CreatedAt = now,
            UpdatedAt = now,
            User = null! // Will be loaded by EF
        };

        _db.OAuthAccounts.Add(oauthAccount);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates OAuth account tokens with encryption (business logic - moved from OAuthService)
    /// </summary>
    private async Task UpdateOAuthTokenAsync(OAuthAccountEntity account, OAuthTokenResponse tokenResponse, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var expiresAt = tokenResponse.ExpiresIn.HasValue
            ? now.AddSeconds(tokenResponse.ExpiresIn.Value)
            : (DateTime?)null;

        account.AccessTokenEncrypted = await _encryptionService.EncryptAsync(tokenResponse.AccessToken, EncryptionPurpose).ConfigureAwait(false);

        if (tokenResponse.RefreshToken != null)
        {
            account.RefreshTokenEncrypted = await _encryptionService.EncryptAsync(tokenResponse.RefreshToken, EncryptionPurpose).ConfigureAwait(false);
        }

        account.TokenExpiresAt = expiresAt;
        account.UpdatedAt = now;

        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

}
