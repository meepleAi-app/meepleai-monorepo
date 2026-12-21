'use client';

/**
 * useLogout — «Esci».
 *
 * One place for the sequence the avatar menu used to carry on its own: call `logoutAction()` and, when it
 * reports success, send the user to `/login`. The avatar menu and the «Tu» page both use it (#5464).
 *
 * `isPending` is true from the call until `logoutAction()` has answered, so a caller can disable its
 * button and show «Disconnessione…» instead of letting a second tap start a second logout.
 */

import { useCallback, useTransition } from 'react';

import { useRouter } from 'next/navigation';

import { logoutAction } from '@/actions/auth';

export interface UseLogoutReturn {
  /** Logs out; on success navigates to `/login`. */
  logout: () => void;
  /** True while the logout is in flight. */
  isPending: boolean;
}

export function useLogout(): UseLogoutReturn {
  const router = useRouter();
  const [isPending, startTransition] = useTransition();

  const logout = useCallback(() => {
    startTransition(async () => {
      const result = await logoutAction();
      if (result.success) {
        router.push('/login');
      }
    });
  }, [router]);

  return { logout, isPending };
}
