/* eslint-disable local/no-hardcoded-color-utility -- text-white / button color on style-prop colored bg or decorative inline gradient; mockup .e-bg pattern. Will be re-evaluated in DS-15 finalization audit. */
/**
 * RequireRole Client Component
 *
 * Issue #1608: Frontend Route Protection
 *
 * Client-side role-based access control component that works with E2E tests.
 * Uses getCurrentUser() action which is mockable by Playwright.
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

import { useEffect, useState, useRef } from 'react';
import type { ReactNode } from 'react';

import { useRouter } from 'next/navigation';

import { getCurrentUser } from '@/actions/auth';
import { logger } from '@/lib/logger';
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

/**
 * Client Component that enforces role-based access control
 *
 * This component:
 * 1. Fetches current user via getCurrentUser() action
 * 2. Shows loading state during auth check
 * 3. Redirects if unauthenticated or unauthorized
 * 4. Renders children only if authorized
 *
 * Compatible with E2E tests using Playwright mocks
 */
export function RequireRole({
  allowedRoles,
  children,
  unauthorizedRedirect = '/',
  unauthenticatedRedirect = '/login',
}: RequireRoleProps) {
  const router = useRouter();
  const [_user, setUser] = useState<AuthUser | null>(null);
  const [loading, setLoading] = useState(true);
  const hasChecked = useRef(false);

  useEffect(() => {
    // Prevent duplicate checks
    if (hasChecked.current) return;
    hasChecked.current = true;

    async function checkAuth() {
      try {
        const result = await getCurrentUser();

        // Not authenticated
        if (!result.success || !result.user) {
          router.replace(loginRedirectUrl(unauthenticatedRedirect));
          return;
        }

        // Check authorization (role-based with hierarchy)
        // Issue #372: SuperAdmin has all permissions — inherits every role
        const userRole = result.user.role.toLowerCase();
        const isSuperAdmin = userRole === 'superadmin';
        const hasRequiredRole =
          isSuperAdmin || allowedRoles.some(role => role.toLowerCase() === userRole);

        if (!hasRequiredRole) {
          // Authenticated but not authorized
          router.replace(unauthorizedRedirect);
          return;
        }

        // User is authenticated and authorized
        setUser(result.user);
        setLoading(false);
      } catch (error) {
        logger.error(
          'Auth check failed',
          error instanceof Error ? error : new Error(String(error)),
          { component: 'RequireRole' }
        );
        router.replace(loginRedirectUrl(unauthenticatedRedirect));
      }
    }

    checkAuth();
  }, [allowedRoles, router, unauthorizedRedirect, unauthenticatedRedirect]);

  // Show loading state while checking authentication
  // Note: We render a minimal loading indicator that doesn't hide the parent layout
  // This allows the navbar/layout to remain visible during auth check
  if (loading) {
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
