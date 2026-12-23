/* eslint-disable local/no-hardcoded-color-utility -- text-white / button color on style-prop colored bg or decorative inline gradient; mockup .e-bg pattern. Will be re-evaluated in DS-15 finalization audit. */
/**
 * RequireRole Client Component
 *
 * Issue #1608: Frontend Route Protection
 *
 * Client-side role-based access control component that works with E2E tests.
 * Reads the user through useCurrentUser (getCurrentUser() underneath), which is mockable by Playwright.
 *
 * Security Pattern (defense in depth):
 * - Layer 1: The edge middleware — `apps/web/src/proxy.ts` (Next.js 16 renamed
 *   the `middleware.ts` convention to `proxy.ts`, so there is intentionally NO
 *   `middleware.ts` file) — validates the session cookie server-side and
 *   redirects unauthenticated users off protected routes and non-admins off
 *   `/admin`. Route policy: `lib/routing/protected-routes.ts` (`PROTECTED_ROUTES`).
 * - Layer 2: This component (client-side) blocks unauthorized roles.
 * - Works with E2E test mocks (client-side API calls)
 *
 * Usage:
 * ```tsx
 * export default function AdminPage() {
 *   return (
 *     <RequireRole allowedRoles={['Admin']}>
 *       <AdminClient />
 *     </RequireRole>
 *   );
 * }
 * ```
 */

'use client';

import { useEffect } from 'react';
import type { ReactNode } from 'react';

import { useRouter } from 'next/navigation';

import { useCurrentUser } from '@/hooks/queries/useCurrentUser';
import type { AuthUser } from '@/types/auth';

interface RequireRoleProps {
  /**
   * Array of allowed roles (e.g., ['Admin'], ['Admin', 'Editor'])
   * User must have at least one of these roles to access the content
   */
  allowedRoles: string[];

  /**
   * Content to render if user is authorized
   */
  children: ReactNode;

  /**
   * Optional: Custom redirect URL for unauthorized access
   * @default '/'
   */
  unauthorizedRedirect?: string;

  /**
   * Optional: Custom redirect URL for unauthenticated users
   * @default '/login'
   */
  unauthenticatedRedirect?: string;
}

/**
 * The login URL with the current page in `from`. #5354: path AND query — `/library/<id>?play=1`
 * opens the «Chi gioca?» sheet, and without the query the user comes back to it closed.
 */
function loginRedirectUrl(unauthenticatedRedirect: string): string {
  const currentPath = window.location.pathname + window.location.search;
  return `${unauthenticatedRedirect}?from=${encodeURIComponent(currentPath)}`;
}

type Verdict = 'checking' | 'authorized' | 'unauthorized' | 'unauthenticated';

/**
 * What the guard does with the user `useCurrentUser` has: `undefined` while nothing was read, `null` for an
 * anonymous visitor. A first read that failed (network down, 5xx: `useCurrentUser` has tried twice) sends to the login,
 * as before #5358; a later read that fails keeps the user already read, as `AuthProvider` does (#4190).
 *
 * Only a user who passes is let in on what the cache holds. A refusal waits for the read of this mount (`rereading`):
 * the cache may hold an anonymous visitor who has signed in since, or a role granted since, and before #5358 the guard
 * always decided on a fresh read.
 */
function verdictFor(
  user: AuthUser | null | undefined,
  readFailed: boolean,
  rereading: boolean,
  allowedRoles: readonly string[]
): Verdict {
  if (user === undefined) return readFailed ? 'unauthenticated' : 'checking';
  if (user !== null) {
    // Issue #372: SuperAdmin has all permissions — inherits every role
    const userRole = user.role.toLowerCase();
    if (userRole === 'superadmin' || allowedRoles.some(role => role.toLowerCase() === userRole)) {
      return 'authorized';
    }
  }
  if (rereading) return 'checking';
  return user === null ? 'unauthenticated' : 'unauthorized';
}

/**
 * Client Component that enforces role-based access control
 *
 * This component:
 * 1. Reads the current user from `useCurrentUser`, the query `AuthProvider` keeps for the whole app
 * 2. Shows loading state only while no user was read yet
 * 3. Redirects if unauthenticated or unauthorized
 * 4. Renders children only if authorized
 *
 * #5358: with the user already read, the children are in the first render. Back and Forward run the navigation inside
 * the `popstate` (React commits it there), and the browser restores the scroll right after: a guard that showed its
 * loading state then left a page as tall as the window, and the scroll went back to 0. The query reads the session
 * again on every mount (`refetchOnMount`, `staleTime: 0`), so a session gone meanwhile still sends to the login; and a
 * refusal waits for that read, so a session or a role that arrived meanwhile is not turned away on a stale cache.
 *
 * Compatible with E2E tests using Playwright mocks (`GET /api/v1/auth/me`)
 */
export function RequireRole({
  allowedRoles,
  children,
  unauthorizedRedirect = '/',
  unauthenticatedRedirect = '/login',
}: RequireRoleProps) {
  const router = useRouter();
  const { data: user, isError, isFetching } = useCurrentUser();
  const verdict = verdictFor(user, isError, isFetching, allowedRoles);

  useEffect(() => {
    if (verdict === 'unauthenticated') router.replace(loginRedirectUrl(unauthenticatedRedirect));
    else if (verdict === 'unauthorized') router.replace(unauthorizedRedirect);
  }, [verdict, router, unauthenticatedRedirect, unauthorizedRedirect]);

  // Show loading state while checking authentication
  // Note: We render a minimal loading indicator that doesn't hide the parent layout
  // This allows the navbar/layout to remain visible during auth check
  if (verdict !== 'authorized') {
    return (
      <div className="flex items-center justify-center py-12">
        <div className="text-center">
          <div className="animate-spin rounded-full h-12 w-12 border-b-2 border-gray-900 mx-auto mb-4"></div>
          <p className="text-muted-foreground">Verifica autorizzazioni...</p>
        </div>
      </div>
    );
  }

  // User is authorized - render protected content
  return <>{children}</>;
}
