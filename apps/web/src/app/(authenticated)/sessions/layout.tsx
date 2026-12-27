/**
 * Sessions Section Layout
 *
 * #2158 (Fix #2 codemod): migrated from legacy PageHeader to MiniNavSlot via
 * useMiniNavConfig. The title "Sessioni" + CTA "Nuova Sessione" already live
 * in `SessionsHero` (rendered by `SessionsLibraryView` in `page.tsx`); the
 * legacy PageHeader was duplicating both.
 *
 * Tabs: Attive · Storico. «Attive» is this page, the user's live games not yet finished; «Storico»
 * leads to the registry, where the finished games have their winner and duration (#4755). It
 * pointed to `/sessions?tab=history` before, which the page ignored: it showed the same list.
 */

'use client';

import type { ReactNode } from 'react';

import { useMiniNavConfig } from '@/hooks/useMiniNavConfig';

function SessionsNav() {
  useMiniNavConfig({
    breadcrumb: 'Sessioni',
    tabs: [
      { id: 'active', label: 'Attive', href: '/sessions' },
      { id: 'history', label: 'Storico', href: '/play-records' },
    ],
    activeTabId: 'active',
  });

  return null;
}

export default function SessionsLayout({ children }: { children: ReactNode }) {
  return (
    <>
      <SessionsNav />
      {children}
    </>
  );
}
