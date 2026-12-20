using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using Api.Helpers;
using Microsoft.AspNetCore.RateLimiting;

namespace Api.Extensions;

/// <summary>
/// ISSUE #2424: Rate Limiting Configuration for API Protection
///
/// Design principle: Rate limiting targets only operations with genuine cost or abuse potential.
/// Simple read-only DB queries (library, games list, etc.) are NOT rate limited globally —
/// only expensive or abuse-prone operations have per-endpoint policies.
///
/// NO global rate limit is configured: only endpoints decorated with .RequireRateLimiting()
/// are subject to throttling. This prevents the Next.js proxy (single IP) from exhausting
/// a shared global quota that was never meant to protect read-only endpoints.
///
/// Per-endpoint policies (applied via .RequireRateLimiting("PolicyName")):
/// - SharedGamesAdmin:    100 req/min  — authenticated admin write operations
/// - SharedGamesPublic:   300 req/min  — public catalog search (IP-based); also GET /tiers, the public plan limits (#4387)
/// - FaqUpvote:            10 req/min  — prevents vote manipulation (IP-based)
/// - ShareRequestAdmin:   100 req/min  — admin share request operations
/// - ShareRequestCreation: 30 req/min  — creating share requests
/// - ShareRequestQuery:   100 req/min  — querying share requests
/// - ShareRequestUpdate:   50 req/min  — updating share requests
/// - UserDashboard:       100 req/min  — user dashboard operations
/// - BggSearch:            20 req/hour — respects BoardGameGeek external API quota
/// - ProposePrivateGame:    2 req/min  — prevents catalog proposal spam
/// - BulkImportAdmin:       1 req/5min — heavy admin batch operation
/// - AnswerOpenRequests:    2 open     — answers in progress per user, on the four answer routes (Issue #4388)
/// - SessionAssistantTurn:  1 open     — live session assistant turns in progress per host, no exemption (Issue #5420)
/// - AgentCreation:        10 req/min  — AI agent creation (per user)
/// - ContactForm:           5 req/hour — anonymous contact form spam prevention (IP-based)
/// - AccessRequest:         5 req/hour — access request spam prevention (IP-based)
/// - AdminProviderProbe:   10 req/min  — provider token probes per user (Issue #936)
/// - AdminProviderProbeGlobal: 60 req/h — provider token probes per provider name (Issue #936)
/// - AdminProviderRotateKey: 1 req/24h — provider key rotation per (provider,user) (Issue #1859)
/// - GameNightTokenRead:   60 req/min  — public RSVP token lookup per IP (Issue #1169)
/// - GameNightTokenRespond: 10 req/min — public RSVP submission per IP (Issue #1169)
/// - GameNightGuestUnsubscribe: 10 req/min — public guest opt-out per IP (#4846)
/// - UsersSearch:         600 req/min  — authenticated player autocomplete (~10 req/s avg via 1min sliding window, Issue #950 W1-PR2)
/// - SessionCodeRead:      30 req/min  — look a session up by its join code, per user (#4912)
/// - SessionCodeJoin:      10 req/min  — join a session by its code, per user (#4912)
/// </summary>
internal static class RateLimitingServiceExtensions
{
    /// <summary>
    /// Answers a user can have open at once on the four answer routes (Issue #4388). The web views say
    /// "two" (<c>QA_TOO_MANY_REQUESTS_MESSAGE</c>): change both together.
    /// </summary>
    internal const int MaxOpenAnswersPerUser = 2;

    /// <summary>The name of the policy mounted on the answer routes (Issue #4388).</summary>
    internal const string AnswerOpenRequestsPolicy = "AnswerOpenRequests";

    /// <summary>
    /// Turns of the live session assistant a host can have open at once (Issue #5420). One: two turns of the same
    /// session in parallel write the same thread (#5426), and each runs its own loop of model calls.
    /// </summary>
    internal const int MaxOpenAssistantTurnsPerUser = 1;

    /// <summary>The name of the policy mounted on the turn route of the live session assistant (Issue #5420).</summary>
    internal const string SessionAssistantTurnPolicy = "SessionAssistantTurn";

    /// <summary>
    /// #4912: the policies on the routes that take a session's join code. Since #4883 the code IS the
    /// credential — whoever knows it gets in — and a 6-character code over 32 symbols
    /// (<c>Session.GenerateSessionCode</c>) has 32^6, about 1.07 billion, values: unlimited, one account
    /// could try them in bulk, and every live session in that space is a target. A real player types the
    /// code once, maybe twice after a typo. Keyed by USER (IP only as fallback for a request without
    /// one): the attacker here is an account, and the Next.js proxy would fold every player into one IP.
    /// </summary>
    internal const string SessionCodeReadPolicy = "SessionCodeRead";

    /// <summary>See <see cref="SessionCodeReadPolicy"/>. Tighter: a join writes a participant row.</summary>
    internal const string SessionCodeJoinPolicy = "SessionCodeJoin";

    /// <summary>
    /// Lookups by code a user may do per minute. With N live sessions an account that tries codes at
    /// this rate expects to hit one after 32^6 / N attempts: with a hundred live sessions, about ten
    /// million, i.e. months of continuous trying for a single account. The tests assert the number.
    /// </summary>
    internal const int SessionCodeReadPermitLimit = 30;

    /// <summary>Joins by code a user may attempt per minute.</summary>
    internal const int SessionCodeJoinPermitLimit = 10;

    public static IServiceCollection AddRateLimitingServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Issue #2705 / #3102 / #3887: this method registers the REAL policies unconditionally.
        // It deliberately reads no switch at all.
        //
        // Why: under WebApplicationFactory, service registration runs BEFORE the factory's own
        // configuration sources are applied — they land at builder.Build(). Any switch read here
        // therefore resolves against process-wide state (appsettings + environment variables), not
        // against the per-host configuration a test declared. #3102 leaned on that on purpose, via
        // a DISABLE_RATE_LIMITING env var; the cost was that one test flipping it changed the
        // behaviour of every host built meanwhile by a parallel xUnit collection (#3887).
        //
        // Registering NoLimiter policies from a switch read here had a subtler failure too: the
        // middleware gate below decides independently, so the two reads could disagree and produce
        // a host with UseRateLimiter() wired over policies that throttle nothing — silently.
        //
        // The single decision point is now WebApplicationExtensions.ConfigureAuthMiddleware, which
        // runs after Build() and reads the complete per-host configuration (environment-variables
        // source included, so production behaviour is unchanged) to decide whether to add
        // UseRateLimiter() at all. No middleware, no throttling — the policies below are inert.
        // The IConfiguration parameter was dropped with the switch: there is nothing left to read.

        services.AddRateLimiter(options =>
        {
            // No GlobalLimiter: only endpoints with .RequireRateLimiting() are throttled.
            // Simple read-only DB queries have no rate limit — only costly/abuse-prone
            // operations (AI queries, BGG search, catalog proposals, bulk imports) do.

            // Policy 1: SharedGamesAdmin - 100 req/min for authenticated admin operations
            options.AddPolicy("SharedGamesAdmin", httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: userId,
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 100,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 2: SharedGamesPublic - 300 req/min for public search operations
            options.AddPolicy("SharedGamesPublic", httpContext =>
            {
                var ipAddress = GetClientIpAddress(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: ipAddress,
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 300,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 3: FaqUpvote - 10 req/min per IP for FAQ upvoting (Issue #2681)
            options.AddPolicy("FaqUpvote", httpContext =>
            {
                var ipAddress = GetClientIpAddress(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"faq-upvote-{ipAddress}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 10,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 4: ShareRequestAdmin - 100 req/min for admin share request operations (Issue #3098)
            options.AddPolicy("ShareRequestAdmin", httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"share-request-admin-{userId}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 100,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 5: ShareRequestCreation - 30 req/min for creating share requests (Issue #3098)
            options.AddPolicy("ShareRequestCreation", httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"share-request-create-{userId}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 30,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 6: ShareRequestQuery - 100 req/min for querying share requests (Issue #3098)
            options.AddPolicy("ShareRequestQuery", httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"share-request-query-{userId}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 100,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 7: ShareRequestUpdate - 50 req/min for updating share requests (Issue #3098)
            options.AddPolicy("ShareRequestUpdate", httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"share-request-update-{userId}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 50,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 8: UserDashboard - 100 req/min for user dashboard operations (Issue #3098)
            options.AddPolicy("UserDashboard", httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"user-dashboard-{userId}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 100,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 9: BggSearch - 60 req/hour for BGG search operations (Issue #3120)
            // BggApiService has internal 2 req/sec throttle + 7-day HybridCache,
            // so user-facing limit can be higher than the original 20/hr.
            options.AddPolicy("BggSearch", httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"bgg-search-{userId}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromHours(1),
                        PermitLimit = 60,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 10: ProposePrivateGame - 2 req/min for proposing private games (Issue #3665)
            options.AddPolicy("ProposePrivateGame", httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"propose-private-game-{userId}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 2,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 11: BulkImportAdmin - 1 req/5min for bulk import operations (Issue #4354)
            options.AddPolicy("BulkImportAdmin", httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"bulk-import-{userId}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(5),
                        PermitLimit = 1,
                        SegmentsPerWindow = 5,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 12: AnswerOpenRequests - at most 2 answers open at once per user (Issue #4388,
            // decision c of #4168). The answer quota stays "check first, count when the answer is
            // delivered" (no reservation): between the check and the count lies the whole generation,
            // tens of seconds, so N parallel requests under the limit all pass, and one user can
            // exhaust the global budget of the gateway for everyone (AI_BUDGET_EXCEEDED for all).
            //
            // A concurrency limiter, not a rate: it counts requests IN PROGRESS, and the lease is held
            // until the response ends (for an SSE answer, the whole stream; a client that disconnects
            // frees it). The third request is refused with 429 BEFORE the pipeline runs: the gateway
            // is not called and the quota counter does not grow. QueueLimit 0: no waiting; the web
            // views tell the user to wait for an answer to finish (qaStreamErrors.ts).
            //
            // The count lives in the memory of each API process, like every limiter here: with several
            // replicas the limit is 2 per replica, not 2 per user.
            //
            // Same exemption as the quota: SuperAdmin, Admin and Editor (evaluations, the admin
            // playground and the RAG gates run as one of them and open many answers on purpose).
            //
            // This replaces the AgentQuery policy (30 req/min), which was defined and mounted by no
            // route. With two answers open at 10-30 s each a user cannot reach 30 a minute, so it
            // could never fire: a dead knob, removed rather than mounted.
            options.AddPolicy(AnswerOpenRequestsPolicy, httpContext =>
            {
                if (IsExemptFromOpenAnswersLimit(httpContext))
                {
                    return RateLimitPartition.GetNoLimiter("answer-open-exempt");
                }

                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetConcurrencyLimiter(
                    partitionKey: $"answer-open-{userId}",
                    factory: _ => new ConcurrencyLimiterOptions
                    {
                        PermitLimit = MaxOpenAnswersPerUser,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 12b: SessionAssistantTurn - at most 1 assistant turn open at once per host (Issue #5420).
            // Same mechanism as AnswerOpenRequests, its own bucket: a turn runs up to four model calls in its own
            // loop, and two turns in parallel on one session write the same thread (#5426). The second is refused
            // with 429 BEFORE the pipeline runs: no model call, and the plan quota (counted when a turn is admitted)
            // does not grow. A concurrency limiter has no Retry-After: the panel says a turn is in progress.
            //
            // No exemption: the quota exempts admins and editors, but one person cannot take part in two turns at
            // once, and the evaluations call SessionAssistantEvaluator directly, not this route. Per replica, like
            // every limiter here.
            options.AddPolicy(SessionAssistantTurnPolicy, httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetConcurrencyLimiter(
                    partitionKey: $"assistant-turn-{userId}",
                    factory: _ => new ConcurrencyLimiterOptions
                    {
                        PermitLimit = MaxOpenAssistantTurnsPerUser,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 13: AgentCreation - 10 req/min for agent creation (Issue #4683)
            options.AddPolicy("AgentCreation", httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"agent-creation-{userId}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 10,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // SEC-05: Policy 14: AuthLogin - 10 req/min per IP for login attempts
            // Prevents brute-force password attacks.
            options.AddPolicy("AuthLogin", httpContext =>
            {
                var ipAddress = GetClientIpAddress(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"auth-login-{ipAddress}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 10,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // SEC-05: Policy 15: AuthRegister - 5 req/min per IP for registration
            // Prevents mass account creation.
            options.AddPolicy("AuthRegister", httpContext =>
            {
                var ipAddress = GetClientIpAddress(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"auth-register-{ipAddress}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 5,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // I11: AuthInvitation — 20 req/min per IP for invitation
            // validate / accept / activate-account flows.
            //
            // Threat: untrusted callers can replay valid (or guessed) tokens
            // to enumerate which invitations are still valid, time-attack
            // token validation, or hammer accept-invitation with leaked
            // tokens. The token is high-entropy (Argon2id-hashed in storage,
            // 256-bit raw) so brute force is infeasible — but we still
            // bound the cost of replay so a single IP can't burn CPU on
            // hash verification at unlimited rate.
            //
            // 20/min is wide enough for a real user clicking through the
            // setup-account flow (validate → activate ≤ 4 round-trips) but
            // narrow enough to make script-driven enumeration loud.
            options.AddPolicy("AuthInvitation", httpContext =>
            {
                var ipAddress = GetClientIpAddress(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"auth-invitation-{ipAddress}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 20,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // C6: AuthVerify2FA — 10 req per 15 min per IP for /auth/2fa/verify.
            // Layered on top of the per-session-token limit (3/min) so re-login
            // can't keep refilling the brute-force budget against a single user
            // by minting fresh temp sessions. The TempSessionService tracks the
            // per-session 5-failure invalidation; this policy bounds the IP
            // even if the attacker keeps cycling through valid passwords + 2FA
            // pairs (e.g. credential stuffing).
            options.AddPolicy("AuthVerify2FA", httpContext =>
            {
                var ipAddress = GetClientIpAddress(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"auth-2fa-verify-{ipAddress}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(15),
                        PermitLimit = 10,
                        SegmentsPerWindow = 5,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // SEC-05: Policy 16: AuthPasswordReset - 5 req/min per IP for password reset
            // Prevents password reset abuse and email flooding.
            options.AddPolicy("AuthPasswordReset", httpContext =>
            {
                var ipAddress = GetClientIpAddress(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"auth-password-reset-{ipAddress}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 5,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 17: ContactForm - 5 req/hour per IP for anonymous contact form submissions
            // Prevents spam abuse on the public contact endpoint.
            options.AddPolicy("ContactForm", httpContext =>
            {
                var ipAddress = GetClientIpAddress(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"contact-form-{ipAddress}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromHours(1),
                        PermitLimit = 5,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 18: AccessRequest - 5 req/hour per IP for access request submissions
            // Prevents spam abuse on the public access request endpoint.
            options.AddPolicy("AccessRequest", httpContext =>
            {
                var ipAddress = GetClientIpAddress(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"access-request-{ipAddress}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromHours(1),
                        PermitLimit = 5,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 19: AdminProviderProbe - 10 req/min per user for provider token probes (Issue #936, G3)
            // Probes call upstream provider APIs; per-user limit prevents abuse / runaway costs.
            options.AddPolicy("AdminProviderProbe", httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"admin-provider-probe-{userId}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 10,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 20: AdminProviderProbeGlobal - 60 req/h per provider name (Issue #936, G3)
            // Bounds total probe load per provider regardless of which admin triggers it.
            options.AddPolicy("AdminProviderProbeGlobal", httpContext =>
            {
                var providerName = (httpContext.Request.RouteValues["name"] as string) ?? "unknown";

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"admin-provider-probe-global-{providerName}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromHours(1),
                        PermitLimit = 60,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 24: AdminProviderRotateKey - 1 req/24h per (provider, user) for key rotation (Issue #1859)
            // Defence-in-depth on top of the 24h rotation cooldown enforced in the command handler:
            // the handler reads from the DB (last RotatedAt), this policy short-circuits at the edge
            // so probe + DB write + audit aren't even attempted. Partition is per provider AND user
            // so concurrent admins still each get one shot (the handler still rejects on DB cooldown).
            options.AddPolicy("AdminProviderRotateKey", httpContext =>
            {
                var providerName = (httpContext.Request.RouteValues["name"] as string) ?? "unknown";
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"rotate:{providerName}:{userId}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromHours(24),
                        PermitLimit = 1,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 21: GameNightTokenRead - 60 req/min per IP for public RSVP token lookups (Issue #1169)
            // Public, unauthenticated GET. Bound at the IP level because the
            // partition key for anonymous traffic is the source IP; legitimate
            // guest UX is a single read per page load, so 60/min gives ample
            // headroom for retry/refresh while making enumeration loud.
            options.AddPolicy("GameNightTokenRead", httpContext =>
            {
                var ipAddress = GetClientIpAddress(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"game-night-token-read-{ipAddress}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 60,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 23 (#2590): LiveSessionCodeReadPublic - 60 req/min per IP for the public
            // join-by-code lobby lookup. Mirrors GameNightTokenRead: anonymous GET, ~one read per
            // page load, 60/min gives retry/refresh headroom while making code enumeration loud.
            options.AddPolicy("LiveSessionCodeReadPublic", httpContext =>
            {
                var ipAddress = GetClientIpAddress(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"live-session-code-read-{ipAddress}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 60,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 22: GameNightTokenRespond - 10 req/min per IP for public RSVP submissions (Issue #1169)
            // Public, unauthenticated POST. Tighter than the read policy because
            // each submission mutates state and triggers downstream notifications.
            // A real guest needs at most a handful of attempts (typo recovery,
            // accidental re-submit); 10/min leaves comfortable margin while
            // bounding the cost of token-replay / mass-RSVP scripting.
            options.AddPolicy("GameNightTokenRespond", httpContext =>
            {
                var ipAddress = GetClientIpAddress(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"game-night-token-respond-{ipAddress}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 10,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 22b: GameNightGuestUnsubscribe - 10 req/min per IP for the guest opt-out link (#4846)
            // Public, unauthenticated POST. Its own bucket: it is a different action from an RSVP, and a guest who
            // opens the unsubscribe link of an email from a shared address (an office, a mobile network) must not
            // be competing with the RSVPs of everybody behind it.
            options.AddPolicy("GameNightGuestUnsubscribe", httpContext =>
            {
                var ipAddress = GetClientIpAddress(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"game-night-guest-unsubscribe-{ipAddress}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 10,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 23: UsersSearch - 600 req/min per authenticated user for player autocomplete (Issue #950 W1-PR2)
            // Authenticated GET on /api/v1/users/search?q=. Spec §7b.1 / §15 P3 — Nygard
            // panel flagged user-enumeration risk on an open autocomplete endpoint.
            //
            // Cap is 600 req/min sliding across 6 × 10s segments → ~10 req/s AVERAGE
            // with bursts up to ~100 req per 10s segment. This is intentional: the FE
            // wizard debounces 250ms client-side (~4 keystrokes/s), so legitimate UX
            // never hits the average cap; the policy exists to bound scripted
            // enumeration, not to enforce a strict per-second ceiling.
            // PR #1294 code review feedback: documented the burst behavior so alert
            // thresholds and incident runbooks reflect the actual policy, not the
            // simplified "10 req/s" framing in the PR description.
            options.AddPolicy("UsersSearch", httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"users-search-{userId}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = 600,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 24 (#4912): SessionCodeRead - 30 req/min per user on the lookups by join code
            // (GET /game-sessions/code/{code} and GET /live-sessions/code/{code}: one bucket, it is the
            // same guess either way). Why per user and why 30: see SessionCodeReadPolicy.
            options.AddPolicy(SessionCodeReadPolicy, httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"session-code-read-{userId}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = SessionCodeReadPermitLimit,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Policy 25 (#4912): SessionCodeJoin - 10 req/min per user on POST /game-sessions/code/{code}/join.
            // Its own bucket, tighter than the read: a join writes a participant row and fires events, and
            // a player needs one attempt, two after a typo.
            options.AddPolicy(SessionCodeJoinPolicy, httpContext =>
            {
                var userId = GetUserId(httpContext);

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: $"session-code-join-{userId}",
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        Window = TimeSpan.FromMinutes(1),
                        PermitLimit = SessionCodeJoinPermitLimit,
                        SegmentsPerWindow = 6,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                    });
            });

            // Rejection behavior: Return 429 Too Many Requests with retry-after info
            options.OnRejected = async (context, cancellationToken) =>
            {
                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

                LogRejection(context.HttpContext);

                double? retryAfterSeconds = null;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfterValue))
                {
                    retryAfterSeconds = retryAfterValue.TotalSeconds;
                    context.HttpContext.Response.Headers.RetryAfter = retryAfterValue.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                await context.HttpContext.Response.WriteAsJsonAsync(
                    new
                    {
                        error = "Too Many Requests",
                        message = "Rate limit exceeded. Please try again later.",
                        retryAfterSeconds
                    },
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            };
        });

        return services;
    }

    /// <summary>A rejected bucket is logged at most once per this interval.</summary>
    internal static readonly TimeSpan RejectionLogInterval = TimeSpan.FromMinutes(1);

    private const int RejectionLogStampsCap = 10_000;

    private static readonly ConcurrentDictionary<string, long> RejectionLogStamps = new(StringComparer.Ordinal);

    /// <summary>
    /// #4912: a rejection names its policy and its bucket in the log, so that an account trying session
    /// codes in bulk and a player tapping twice stop looking like the same 429 in the access log.
    /// Three things the first draft got wrong, and this one does not: the ROUTE PATTERN is logged, not
    /// the path — on the code routes the path carries the credential (#4883), and a warning log is not
    /// where it belongs; the bucket is named by both user and IP, because half the policies key on one
    /// and half on the other; and a bucket is logged at most once per <see cref="RejectionLogInterval"/>,
    /// because the rejection path is not itself limited and a flood against a 60/min route would
    /// otherwise become a flood of warnings.
    /// </summary>
    private static void LogRejection(HttpContext httpContext)
    {
        var endpoint = httpContext.GetEndpoint();
        var policyName = endpoint?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName ?? "(unnamed)";
        var route = (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? endpoint?.DisplayName ?? "(unknown)";
        var ip = GetClientIpAddress(httpContext);
        var user = httpContext.User?.Identity?.IsAuthenticated == true ? GetUserId(httpContext) : "anonymous";

        if (!ShouldLogRejection($"{policyName}|{user}|{ip}", Environment.TickCount64))
        {
            return;
        }

        // ADR-058: what comes from the request (the method, the claims, the address) is sanitized before
        // it reaches a log line — CodeQL's cs/log-forging gate (threshold 0) flagged the method.
        httpContext.RequestServices.GetService<ILoggerFactory>()?
            .CreateLogger("Api.RateLimiting")
            .LogWarning(
                "Rate limit {Policy} rejected {Method} {Route} for user {User} from {Ip}; this bucket is not logged again for {Interval}",
                policyName,
                LogSanitizer.Sanitize(httpContext.Request.Method),
                route,
                LogSanitizer.Sanitize(user),
                LogSanitizer.Sanitize(ip),
                RejectionLogInterval);
    }

    /// <summary>
    /// True when <paramref name="bucket"/> has not been logged within <see cref="RejectionLogInterval"/>
    /// before <paramref name="nowMilliseconds"/>, and records it. Bounded: past the cap the memory is
    /// dropped, which at worst logs a bucket twice. Internal for the unit test.
    /// </summary>
    internal static bool ShouldLogRejection(string bucket, long nowMilliseconds)
    {
        if (RejectionLogStamps.Count > RejectionLogStampsCap)
        {
            RejectionLogStamps.Clear();
        }

        var interval = (long)RejectionLogInterval.TotalMilliseconds;
        var logged = false;
        RejectionLogStamps.AddOrUpdate(
            bucket,
            _ =>
            {
                logged = true;
                return nowMilliseconds;
            },
            (_, last) =>
            {
                if (nowMilliseconds - last < interval)
                {
                    return last;
                }

                logged = true;
                return nowMilliseconds;
            });
        return logged;
    }

    /// <summary>
    /// Gets the client IP address from the HttpContext.
    /// SEC-06: Uses only RemoteIpAddress (already rewritten by ForwardedHeaders middleware).
    /// Raw X-Forwarded-For is NOT read directly to prevent IP spoofing bypass.
    /// </summary>
    private static string GetClientIpAddress(HttpContext? httpContext)
    {
        const string fallback = "unknown";

        if (httpContext is null)
        {
            return fallback;
        }

        try
        {
            // SEC-06: Only use RemoteIpAddress which is already resolved by
            // ForwardedHeaders middleware from trusted proxies.
            var connection = httpContext.Connection;
            if (connection is not null)
            {
                var remoteIp = connection.RemoteIpAddress;
                if (remoteIp is not null)
                {
                    return remoteIp.ToString();
                }
            }

            return fallback;
        }
        catch
        {
            return fallback;
        }
    }

    /// <summary>
    /// SuperAdmin, Admin and Editor are not subject to the open-answers limit, as they are not to the
    /// answer quota (TierEnforcementService). The role claims are the ones SessionAuthenticationHandler sets.
    /// </summary>
    private static bool IsExemptFromOpenAnswersLimit(HttpContext? httpContext)
    {
        var user = httpContext?.User;
        return user?.Identity?.IsAuthenticated == true
            && (user.IsInRole("SuperAdmin") || user.IsInRole("Admin") || user.IsInRole("Editor"));
    }

    /// <summary>
    /// Gets the user ID from the HttpContext User claims.
    /// Returns IP address as fallback for unauthenticated requests.
    /// Defensive implementation with full null checks to prevent rate limiter crashes.
    /// </summary>
    private static string GetUserId(HttpContext? httpContext)
    {
        if (httpContext is null)
        {
            return "unknown";
        }

        try
        {
            var user = httpContext.User;
            if (user is not null)
            {
                var userId = user.FindFirst("sub")?.Value
                    ?? user.FindFirst("http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier")?.Value;

                if (!string.IsNullOrWhiteSpace(userId))
                {
                    return userId;
                }
            }

            return GetClientIpAddress(httpContext);
        }
        catch
        {
            return GetClientIpAddress(httpContext);
        }
    }
}
