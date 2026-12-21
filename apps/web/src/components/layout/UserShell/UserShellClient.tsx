'use client';

import type { ReactNode } from 'react';

import { DashboardEngineProvider } from '@/components/dashboard';
import { StatusBanner } from '@/components/features/status-banner';

import { DesktopShell } from './DesktopShell';

interface UserShellClientProps {
  children: ReactNode;
}

/**
 * #5464: the shell mounts no floating chrome of its own. The «back to the game» button and the contextual hand (the two
 * fixed bottom surfaces that #3146 Slice 2 had to suppress on the immersive routes) are gone: the game in progress is
 * the bar `DesktopShell` mounts under the top bars, which hides itself there.
 */
export function UserShellClient({ children }: UserShellClientProps) {
  return (
    <DesktopShell>
      <StatusBanner />
      <DashboardEngineProvider>{children}</DashboardEngineProvider>
    </DesktopShell>
  );
}
