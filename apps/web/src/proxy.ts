/**
 * Next.js 16 Proxy - Authentication Gating
 *
 * Issue #1080: FE-IMP-004 — AuthContext + Edge Middleware
 *
 * Provides server-side authentication checks and redirects for protected routes.
 * This prevents flash of unauthorized content by checking authentication
 * status before rendering pages.
 *
 * Protected Routes:
 * - /library - Game library (post-login default)
 * - /chat - Main chat interface
 * - /admin - Administration panel
 * - /editor - Editor interface
 * - /settings - User settings
 *
 * Public Routes:
 * - / - Home page
 * - /login - Login page
 * - /register - Registration page
 *
 * Cookie-Based Auth:
 * The proxy checks for the presence of authentication session cookies
 * that are set by the backend API after successful login.
 */

import { NextResponse } from 'next/server';

import * as metrics from '@/lib/metrics/session-cache-metrics';
import { isAdminPath, isProtectedPath } from '@/lib/routing/protected-routes';
import { isSafeRelativeLink } from '@/lib/url-safety';
import { isAdminRole } from '@/lib/utils/roles';

import type { NextRequest } from 'next/server';

// Issue #3797: Import metrics manager (works in Edge Runtime)

// ============================================================================
// Configuration
// ============================================================================

// Route authorization policy (protected / public-share / admin prefix sets and
// the boundary-aware decision helpers) lives in `@/lib/routing/protected-routes`
// so it can be unit-tested without a full edge/NextRequest harness — see
// `isProtectedPath` / `isAdminPath`.

/**
 * Public routes that don't require authentication
 * Authenticated users will be redirected to /chat
 */
const PUBLIC_AUTH_ROUTES = ['/login', '/register'];

/**
 * Session cookie name used by the backend API
 * This matches the cookie name set in CookieHelpers.cs (default: "meepleai_session")
 */
const SESSION_COOKIE_NAME = 'meepleai_session';

/**
 * User role cookies.
 * - V1 (legacy plaintext): readable directly from the edge during the grace
 *   period so existing sessions don't get bounced through /auth/me on the
 *   first hit after deploy.
 * - V2 (HMAC-protected via ASP.NET Data Protection): only the API can read
 *   this; the edge cannot decrypt it. When v2 is the only role cookie
 *   present, the role is sourced from /auth/me (via session validation
 *   cache below) instead.
 *
 * V1 sunset must stay aligned with CookieHelpers.UserRoleCookieV1SunsetUtc.
 */
const USER_ROLE_COOKIE_V1 = 'meepleai_user_role';
// V2 is intentionally referenced only by name in comments here — the value is
// HMAC-protected and only the API can decrypt it. The middleware never reads
// it directly, but documenting the constant keeps future readers honest.
const USER_ROLE_COOKIE_V1_SUNSET = Date.UTC(2026, 4, 13); // 2026-05-13 UTC (month is 0-indexed)

// ============================================================================
// Proxy Function
// ============================================================================

// Cache API origin at module level for performance (only computed once)
let cachedApiOrigin: string | null = null;

// Simple session validation cache so we don't call the API on every request.
// C4: also caches the user role so we don't have to read the (now HMAC-only)
// v2 role cookie on the edge — the cookie value is opaque base64 from here.
type SessionValidationEntry = {
  valid: boolean;
  role: string | null;
  expiresAt: number;
};

const SESSION_CACHE_TTL_MS = 120 * 1000; // 2 minutes (optimized for performance)
const SESSION_CACHE_LIMIT = 200;
const sessionValidationCache = new Map<string, SessionValidationEntry>();

function cacheSessionValidation(cookieValue: string, valid: boolean, role: string | null = null) {
  if (!cookieValue) return;

  sessionValidationCache.set(cookieValue, {
    valid,
    role,
    expiresAt: Date.now() + SESSION_CACHE_TTL_MS,
  });

  if (sessionValidationCache.size > SESSION_CACHE_LIMIT) {
    const oldestKey = sessionValidationCache.keys().next().value;
    if (oldestKey) {
      sessionValidationCache.delete(oldestKey);
    }
  }
}

function getCachedRole(cookieValue: string | undefined | null): string | null {
  if (!cookieValue) return null;
  const cached = sessionValidationCache.get(cookieValue);
  if (cached && cached.expiresAt > Date.now() && cached.valid) {
    return cached.role;
  }
  return null;
}

/**
 * #4985: the email to send the user to /verification-pending with, when /auth/me refused the
 * session only because the email is not verified (403 with `verificationStatus`). Any other refusal
 * yields null and keeps meaning "no session".
 */
async function readVerificationEmail(response: Response): Promise<string | null> {
  if (response.status !== 403) return null;
  try {
    const payload = (await response.json()) as {
      verificationStatus?: { emailAddress?: unknown };
    };
    const email = payload?.verificationStatus?.emailAddress;
    return typeof email === 'string' && email.length > 0 ? email : null;
  } catch {
    return null;
  }
}

type SessionValidation = {
  valid: boolean;
  /** Set when the session is real but blocked by email verification (#4985). */
  verificationEmail: string | null;
};

async function isSessionCookieValid(request: NextRequest, cookieValue: string): Promise<boolean> {
  return (await validateSessionCookie(request, cookieValue)).valid;
}

async function validateSessionCookie(
  request: NextRequest,
  cookieValue: string
): Promise<SessionValidation> {
  const cached = sessionValidationCache.get(cookieValue);
  if (cached && cached.expiresAt > Date.now()) {
    // Metrics: Cache hit
    metrics.recordCacheHit();

    return { valid: cached.valid, verificationEmail: null };
  }

  // Metrics: Cache miss
  metrics.recordCacheMiss();

  const cookieHeader = request.headers.get('cookie');
  if (!cookieHeader) {
    cacheSessionValidation(cookieValue, false);
    return { valid: false, verificationEmail: null };
  }

  try {
    // Use first API origin (server-side Docker network URL)
    const apiOrigins = getApiOrigins();
    const apiUrl = `${apiOrigins[0]}/api/v1/auth/me`;

    // Issue #3797: Add AbortController with 5s timeout to prevent indefinite hangs
    const controller = new AbortController();
    const timeoutId = setTimeout(() => controller.abort(), 5000);

    try {
      const response = await fetch(apiUrl, {
        headers: {
          cookie: cookieHeader,
        },
        credentials: 'include',
        cache: 'no-store',
        signal: controller.signal, // Add abort signal for timeout
      });

      clearTimeout(timeoutId); // Clear timeout on success

      // Metrics: Validation success or failure
      if (response.ok) {
        metrics.recordValidationSuccess();
      } else {
        metrics.recordValidationFailure();
      }

      // C4: extract role from the /auth/me payload so the middleware doesn't
      // need to read the v2 (HMAC-protected) role cookie. The role coming
      // back is already lower-cased by the API.
      let role: string | null = null;
      if (response.ok) {
        try {
          const payload = (await response.json()) as { user?: { role?: string } };
          if (typeof payload?.user?.role === 'string') {
            role = payload.user.role.toLowerCase();
          }
        } catch {
          // Non-JSON or unexpected shape — treat as authenticated but role-less;
          // the proxy default ('user') will still be applied downstream.
        }
      }

      // #4985: a session blocked only by email verification is not cached. The user is about to
      // verify; a cached "invalid" would keep sending them back for the cache lifetime.
      const verificationEmail = response.ok ? null : await readVerificationEmail(response);
      if (verificationEmail) {
        return { valid: false, verificationEmail };
      }

      cacheSessionValidation(cookieValue, response.ok, role);
      return { valid: response.ok, verificationEmail: null };
    } catch (fetchError) {
      clearTimeout(timeoutId);

      // Metrics: Track timeout vs other errors
      if (fetchError instanceof Error && fetchError.name === 'AbortError') {
        metrics.recordValidationTimeout();
        console.error('[proxy] Session validation TIMEOUT after 5s');
      } else {
        metrics.recordValidationFailure();
        console.error('[proxy] Session validation fetch error:', fetchError);
      }

      cacheSessionValidation(cookieValue, false);
      return { valid: false, verificationEmail: null };
    }
  } catch (error) {
    console.error('[proxy] Failed to validate session cookie:', error);
    cacheSessionValidation(cookieValue, false);
    return { valid: false, verificationEmail: null };
  }
}

/**
 * Get API base URL origins for CSP
 * Returns array of unique origins that need to be allowed in connect-src
 * Results are cached for performance
 *
 * Uses API_BASE_URL for server-side (Docker service name like http://api:8080)
 * and NEXT_PUBLIC_API_BASE for client-side (http://localhost:8080)
 *
 * Issue: Client-side JavaScript may use NEXT_PUBLIC_API_BASE while proxy
 * uses API_BASE_URL - CSP must allow both origins
 */
function getApiOrigins(): string[] {
  if (cachedApiOrigin !== null) {
    // Return cached result split by space (may contain multiple origins)
    return cachedApiOrigin.split(' ').filter(Boolean);
  }

  const origins = new Set<string>();

  // Server-side API base (Docker service name)
  const serverApiBase = process.env.API_BASE_URL?.trim();
  if (serverApiBase) {
    try {
      origins.add(new URL(serverApiBase).origin);
    } catch {
      // Ignore invalid URLs
    }
  }

  // Client-side API base (what JavaScript in browser will use)
  const clientApiBase = process.env.NEXT_PUBLIC_API_BASE?.trim();
  if (clientApiBase) {
    try {
      origins.add(new URL(clientApiBase).origin);
    } catch {
      // Ignore invalid URLs
    }
  }

  // Always include localhost:8080 as fallback for development
  origins.add('http://localhost:8080');

  // Cache as space-separated string
  cachedApiOrigin = Array.from(origins).join(' ');
  return Array.from(origins);
}

/**
 * Security headers configuration
 * Applied to all responses for defense-in-depth protection
 *
 * See: docs/for-developers/security/client-side-encryption.md
 *
 * @param requestOrigin - The origin of the incoming request (for CSP deduplication)
 */
function getSecurityHeaders(requestOrigin?: string) {
  const apiOrigins = getApiOrigins();

  // Build connect-src with all API origins that differ from request origin
  // This ensures both server-side (Docker) and client-side origins are allowed
  //
  // 🔴 #4059 — accanto a ogni origine HTTP va la sua controparte `ws:`/`wss:`. Per la CSP
  // `ws:` e `http:` sono schemi DISTINTI: con solo `http://localhost:8080` elencato, il
  // trasporto WebSockets di SignalR veniva bloccato DOPO un negotiate riuscito, e il browser
  // lo diceva per esteso:
  //
  //   Connecting to 'ws://localhost:8080/hubs/gamestate?id=...' violates the following
  //   Content Security Policy directive: "connect-src 'self' http://api:8080 ..."
  //
  // Nessun fallback silenzioso: SignalR puo' ripiegare su SSE/long-polling, ma quelle vanno
  // sulla stessa origine e sarebbero bloccate dalla stessa direttiva, quindi la connessione
  // non si stabiliva affatto. La gemella e' `lib/security/csp.js`, allargata nello stesso
  // commit — vedi la nota sull'INTERSEZIONE qui sotto.
  const connectSrcParts = ["'self'"];
  for (const apiOrigin of apiOrigins) {
    if (!requestOrigin || apiOrigin !== requestOrigin) {
      connectSrcParts.push(apiOrigin);
      if (apiOrigin.startsWith('https://')) {
        connectSrcParts.push(`wss://${apiOrigin.slice('https://'.length)}`);
      } else if (apiOrigin.startsWith('http://')) {
        connectSrcParts.push(`ws://${apiOrigin.slice('http://'.length)}`);
      }
    }
  }

  // #3498 — E2E-only opt-in for MinIO presigned covers served from http://localhost:9000.
  //
  // 🔴 This middleware emits its OWN Content-Security-Policy alongside the one from
  // next.config.js, and a browser enforces the INTERSECTION of every CSP it receives. Widening
  // `img-src` in only one of the two therefore changes nothing: the stricter header still blocks
  // the image, the card falls back to its emoji placeholder, and the failure reads exactly like a
  // missing object. Both must be widened together.
  //
  // Literal `=== 'true'` parse, identical to isLocalBlobAllowed in lib/security/csp.js (the twin
  // policy): only an explicit opt-in widens the default, which stays closed for prod/staging.
  const imgSrcParts = ["'self'", 'data:', 'https:'];
  if (process.env.NEXT_PUBLIC_CSP_ALLOW_LOCAL_BLOB === 'true') {
    imgSrcParts.push('http://localhost:9000');
  }

  return {
    // Content Security Policy - XSS protection
    'Content-Security-Policy': [
      "default-src 'self'",
      "script-src 'self' 'unsafe-inline' 'unsafe-eval'", // Required for Next.js hydration
      "style-src 'self' 'unsafe-inline'", // Required for Tailwind CSS (fonts are self-hosted, #4997/#5305)
      `img-src ${imgSrcParts.join(' ')}`, // data URIs + HTTPS, plus the #3498 E2E opt-in
      "font-src 'self' data:", // Self-hosted fonts (styles/fonts.css)
      `connect-src ${connectSrcParts.join(' ')}`, // API
      "worker-src 'self' blob:", // Required for PDF.js web workers
      "frame-ancestors 'none'", // Prevent clickjacking
      "base-uri 'self'",
      "form-action 'self'",
    ].join('; '),

    // Prevent MIME sniffing
    'X-Content-Type-Options': 'nosniff',

    // Clickjacking protection
    'X-Frame-Options': 'DENY',

    // XSS filter for legacy browsers
    'X-XSS-Protection': '1; mode=block',

    // Referrer policy — Issue #2168 defense in depth: `strict-origin` sends
    // only the origin (no path/query) on ALL requests (same- and cross-origin),
    // preventing query-param exfiltration (e.g. `?from=` or session tokens)
    // via the Referer header. Stricter than `strict-origin-when-cross-origin`.
    'Referrer-Policy': 'strict-origin',

    // Permissions policy
    'Permissions-Policy': 'camera=(), microphone=(), geolocation=(), payment=(), usb=()',
  };
}

/**
 * Add security headers to the response
 * @param response - The response to add headers to
 * @param requestOrigin - Optional request origin for CSP deduplication
 */
function addSecurityHeaders(response: NextResponse, requestOrigin?: string): NextResponse {
  const headers = getSecurityHeaders(requestOrigin);
  Object.entries(headers).forEach(([key, value]) => {
    response.headers.set(key, value);
  });
  return response;
}

/**
 * #5354: where an already-authenticated visit to `/login?from=…` goes back to, or null for the
 * default landing. `from` carries the query of the page that was asked for, so the protected-route
 * check runs on the parsed pathname. Parsing alone would accept `//evil.com/library` (pathname
 * `/library`, another host): the raw value must first pass `isSafeRelativeLink`, the check the
 * login page applies too. A value it accepts — a single leading `/` not followed by `/` or `\`,
 * also once decoded, and no control characters — resolves on this origin.
 */
function resolveReturnUrl(fromParam: string | null, request: NextRequest): URL | null {
  if (!fromParam || !isSafeRelativeLink(fromParam)) return null;
  const url = new URL(fromParam, request.url);
  return isProtectedPath(url.pathname) ? url : null;
}

/**
 * Proxy function that runs on every request
 * Checks authentication status and redirects as needed
 */
export async function proxy(request: NextRequest) {
  const { pathname } = request.nextUrl;
  const requestOrigin = request.nextUrl.origin;
  const hostname = request.nextUrl.hostname;

  // ============================================================================
  // Domain Normalization: Redirect 127.0.0.1 to localhost
  // ============================================================================
  // Cookies are domain-specific. If the backend sets cookies for 'localhost',
  // they won't be sent when accessing via '127.0.0.1'. This redirect ensures
  // consistent cookie handling by normalizing all requests to use 'localhost'.
  if (hostname === '127.0.0.1') {
    const normalizedUrl = new URL(request.url);
    normalizedUrl.hostname = 'localhost';
    // Issue #2168: apply security headers (including Referrer-Policy) on this
    // early-exit redirect path, same as all other return sites below.
    const normalizeResponse = NextResponse.redirect(normalizedUrl);
    return addSecurityHeaders(normalizeResponse, requestOrigin);
  }

  // Check if user has a session cookie
  const sessionCookie = request.cookies.get(SESSION_COOKIE_NAME);
  const sessionCookieValue = sessionCookie?.value;
  let isAuthenticated = false;

  // ============================================================================
  // E2E Test Auth Bypass
  // ============================================================================
  // When PLAYWRIGHT_AUTH_BYPASS=true, trust session cookies without server-side
  // backend validation. Allows Playwright E2E tests to mock auth at the browser
  // level via page.route() without needing a running backend.
  //
  // Any one of these allows it. Under `next start` and the Docker images NODE_ENV
  // is 'production', so there only guard 2 or 3 can:
  //   1. NODE_ENV !== 'production' — `next dev`, the server of local E2E runs.
  //   2. PLAYWRIGHT_AUTH_BYPASS_ALLOW_PRODUCTION === 'true' — set next to
  //      PLAYWRIGHT_AUTH_BYPASS by the `webServer` env in playwright.config.ts, so
  //      a Playwright-managed `next start` (test-e2e.yml, FORCE_PRODUCTION_SERVER)
  //      sees the same pages as `next dev` (#4980).
  //   3. NEXT_PUBLIC_VISUAL_TEST_FIXTURE_ENABLED === '1' — used for this purpose by
  //      `e2e-smoke-real-backend.yml` (#960) and `e2e-cover-r2-strict.yml`. It ALSO
  //      swaps page data for visual fixtures. (Wave B.1, Issue #633.)
  //
  // ⚠️ Guards 2 and 3 are read at RUNTIME, not inlined. A NEXT_PUBLIC_* value is
  // constant-folded only when it is defined during `next build`; deploy builds do
  // not define it, so the compiled proxy keeps `process.env.…` and reads it from the
  // server's environment (checked in the built chunk, #4980).
  // `e2e-smoke-real-backend.yml` relies on exactly that: its image is built without
  // the flag and gets it from the container env. What keeps the bypass off in a deploy is
  // that its environment sets neither PLAYWRIGHT_AUTH_BYPASS nor guard 2 or 3 — it
  // takes TWO stray variables to open it, never one.
  //
  // The bypass also requires a session cookie (seeded by the E2E auth helpers, e.g.
  // `seedMockRoleCookies`).
  const isVisualTestBuild = process.env.NEXT_PUBLIC_VISUAL_TEST_FIXTURE_ENABLED === '1';
  const isProductionBypassAllowed = process.env.PLAYWRIGHT_AUTH_BYPASS_ALLOW_PRODUCTION === 'true';
  const isAuthBypassAllowed =
    process.env.NODE_ENV !== 'production' || isProductionBypassAllowed || isVisualTestBuild;
  const isAuthBypassEngaged =
    isAuthBypassAllowed &&
    process.env.PLAYWRIGHT_AUTH_BYPASS === 'true' &&
    Boolean(sessionCookieValue);
  let verificationEmail: string | null = null;
  if (isAuthBypassEngaged) {
    isAuthenticated = true;
  } else if (sessionCookieValue) {
    const validation = await validateSessionCookie(request, sessionCookieValue);
    isAuthenticated = validation.valid;
    verificationEmail = validation.verificationEmail;
  }

  // Check user role (only trusted when we know the session is valid).
  // C4 cookie-versioning resolution order:
  //   1. /auth/me cache (populated by isSessionCookieValid above) — the
  //      authoritative source post-deploy. The v2 cookie value is HMAC-only
  //      and cannot be decoded at the edge.
  //   2. v1 plaintext cookie — kept as a fast path during the grace period
  //      so existing browsers don't have to wait for the cache to warm up.
  //   3. Default 'user' — never elevate privileges by guessing.
  let userRole: string = 'user';
  if (isAuthenticated) {
    const cachedRole = getCachedRole(sessionCookieValue);
    if (cachedRole) {
      userRole = cachedRole;
    } else if (isAuthBypassEngaged) {
      // E2E auth bypass: isSessionCookieValid was skipped above, so the
      // session-validation cache is never warmed and getCachedRole() is null.
      // Resolve the role from the plaintext meepleai_user_role cookie seeded by
      // the E2E auth helpers instead. Unreachable in production: the bypass
      // requires PLAYWRIGHT_AUTH_BYPASS (never set in prod) AND either
      // NODE_ENV!=='production' or one of the two allow variables above (never
      // set in a deploy environment), so a client-set role cookie can never
      // escalate a real user. Restores admin E2E coverage after the v1
      // role-cookie sunset (2026-05-13). See issue #2784.
      //
      // Without that cookie the session may be a REAL one (specs that log in
      // for real): the backend writes only the HMAC v2 role cookie, so ask
      // /auth/me for the role, exactly as without the bypass. A fake token is
      // rejected there and keeps the default 'user'. #4980.
      const bypassRole = request.cookies.get(USER_ROLE_COOKIE_V1)?.value;
      if (bypassRole) {
        userRole = bypassRole;
      } else if (sessionCookieValue && (await isSessionCookieValid(request, sessionCookieValue))) {
        userRole = getCachedRole(sessionCookieValue) ?? userRole;
      }
    } else if (Date.now() < USER_ROLE_COOKIE_V1_SUNSET) {
      const v1 = request.cookies.get(USER_ROLE_COOKIE_V1)?.value;
      if (v1) {
        userRole = v1;
      }
    }
  }
  const isAdmin = isAuthenticated && isAdminRole(userRole);

  // Read view mode cookie — admin users can switch to 'user' shell via toggle.
  // When view mode is 'user', treat the admin as a regular user for redirect
  // purposes (home → /library instead of /admin) to prevent redirect loops when
  // the layout guard detects view_mode=user and sends the user back to '/'.
  const viewModeCookie = request.cookies.get('meepleai_view_mode');
  const isAdminViewMode = isAdmin && viewModeCookie?.value !== 'user';

  // Check if the current route is protected or public auth route
  // Boundary-aware matching: a route matches only on an exact hit or a
  // `route + '/'` sub-path, so protected `/library` no longer swallows the
  // public `/library-public` landing (plain startsWith did). Issue #2846:
  // isProtectedPath also subtracts the public share routes (`/library/shared/*`,
  // `/game-nights/shared/*`, `/play-records/shared/*`) so guests can reach them.
  const isProtectedRoute = isProtectedPath(pathname);
  const isPublicAuthRoute = PUBLIC_AUTH_ROUTES.some(route => pathname === route);
  const isAdminRoute = isAdminPath(pathname);
  const isHomePage = pathname === '/';

  // #4985: a real session refused only for the unverified email goes to the page that explains it
  // and resends the mail, not back to an empty login form.
  if (isProtectedRoute && !isAuthenticated && verificationEmail) {
    const pendingUrl = new URL('/verification-pending', request.url);
    pendingUrl.searchParams.set('email', verificationEmail);
    const response = NextResponse.redirect(pendingUrl);
    return addSecurityHeaders(response, requestOrigin);
  }

  // Redirect unauthenticated users from protected routes to login
  if (isProtectedRoute && !isAuthenticated) {
    const loginUrl = new URL('/login', request.url);
    // Preserve the intended destination for redirect after login. #5354: the query is part of
    // it — `/library/<id>?play=1` opens the «Chi gioca?» sheet, `/sessions/<id>/join?token=…`
    // carries the invite. The login page validates `from` again before navigating.
    loginUrl.searchParams.set('from', pathname + request.nextUrl.search);
    const response = NextResponse.redirect(loginUrl);
    return addSecurityHeaders(response, requestOrigin);
  }

  // Redirect non-admin users from admin routes
  if (isAdminRoute && isAuthenticated && !isAdmin) {
    const homeUrl = new URL('/', request.url);
    const response = NextResponse.redirect(homeUrl);
    return addSecurityHeaders(response, requestOrigin);
  }

  // Redirect authenticated users from login/register pages to dashboard
  if (isPublicAuthRoute && isAuthenticated) {
    // Check if there's a 'from' parameter to redirect back to
    const fromParam = request.nextUrl.searchParams.get('from');
    const defaultDest = isAdminViewMode ? '/admin' : '/library';
    const redirectUrl = resolveReturnUrl(fromParam, request) ?? new URL(defaultDest, request.url);
    const response = NextResponse.redirect(redirectUrl);
    return addSecurityHeaders(response, requestOrigin);
  }

  // Redirect authenticated users from homepage to dashboard.
  // Skip if admin has switched to 'user' view mode — the layout guard already
  // sent them here and we must not bounce them back to /admin.
  if (isHomePage && isAuthenticated && isAdminViewMode) {
    const response = NextResponse.redirect(new URL('/admin', request.url));
    return addSecurityHeaders(response, requestOrigin);
  }

  if (isHomePage && isAuthenticated && !isAdmin) {
    const response = NextResponse.redirect(new URL('/library', request.url));
    return addSecurityHeaders(response, requestOrigin);
  }

  // Allow the request to continue with security headers
  const response = NextResponse.next();
  return addSecurityHeaders(response, requestOrigin);
}

// ============================================================================
// Proxy Configuration
// ============================================================================

/**
 * Configure which routes the proxy should run on
 *
 * Matcher patterns:
 * - Include: Protected routes and public auth routes
 * - Exclude: API routes, static files, and Next.js internals
 */
export const config = {
  matcher: [
    /*
     * Match all request paths except:
     * - api routes (/api/*)
     * - _next/static (static files)
     * - _next/image (image optimization)
     * - favicon.ico
     * - public folder files (*.png, *.jpg, *.svg, etc.)
     * - self-hosted fonts (*.woff2, public/fonts/, #4997): under next/font they lived in _next/static
     */
    '/((?!api|_next/static|_next/image|favicon.ico|.*\\.(?:svg|png|jpg|jpeg|gif|webp|ico|woff2)$).*)',
  ],
};
