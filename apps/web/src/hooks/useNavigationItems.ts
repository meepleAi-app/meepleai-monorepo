/**
 * useNavigationItems Hook
 * The auth state the navigation chrome needs: is the session still loading, is there a user.
 *
 * Until #5464 this also split `UNIFIED_NAV_ITEMS` per surface (top bar / bottom tabs / overflow).
 * That split is gone with the five-link bar: the sections come from `PRIMARY_SECTIONS` and the
 * links under «Tu» / «Altro» from `ME_DAILY_LINKS` / `ME_MORE_LINKS`, filtered with
 * `linksForRole`. What is left is the auth flag pair the public header and the avatar menu read.
 */

'use client';

import { useCurrentUser } from '@/hooks/queries/useCurrentUser';

export interface UseNavigationItemsReturn {
  /** Whether the auth state is still loading. */
  isAuthLoading: boolean;
  /** Whether the user is authenticated. */
  isAuthenticated: boolean;
}

/**
 * @example
 * ```tsx
 * const { isAuthLoading, isAuthenticated } = useNavigationItems();
 * ```
 */
export function useNavigationItems(): UseNavigationItemsReturn {
  const { data: user, isLoading: isAuthLoading } = useCurrentUser();

  return { isAuthLoading, isAuthenticated: !!user };
}
