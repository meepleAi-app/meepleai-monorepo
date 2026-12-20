/**
 * User Library Page
 * Issue #574 — Wave B.3 brownfield migration
 *
 * Renders LibraryHome («I miei giochi»: ricerca, tre filtri, la griglia dei
 * giochi del catalogo e privati). Since #5464 (stage 4 of #5297) the library
 * is the home of the user's games, no longer a multi-tab hub. Mobile/desktop
 * responsive behaviour lives inside the feature components themselves.
 *
 * MiniNav tabs + ActionBar are registered by layout.tsx via LibraryNavConfig.
 */

import { Suspense } from 'react';

import { RequireRole } from '@/components/auth/RequireRole';

import { LibraryContent, LibraryLoadingSkeleton } from './_content';

export default function LibraryPage() {
  return (
    <RequireRole allowedRoles={['User', 'Editor', 'Admin']}>
      <Suspense fallback={<LibraryLoadingSkeleton />}>
        <LibraryContent />
      </Suspense>
    </RequireRole>
  );
}
