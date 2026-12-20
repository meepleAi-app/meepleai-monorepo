'use client';

/**
 * Library Page Client Content
 *
 * La libreria è la home (#5464, tappa 4 di #5297): «I miei giochi», la ricerca, i filtri e la griglia dei giochi
 * dell'utente, del catalogo e privati (`LibraryHome`), più l'AddGameDrawer, che si apre con `?action=add`. Le schede
 * del vecchio hub (`?tab=…`) non ci sono più. La wishlist resta una rotta a sé, `/library/wishlist`.
 */

import { useEffect } from 'react';

import { LibraryHome } from '@/components/features/library-home';
import { Skeleton } from '@/components/ui/feedback/skeleton';
import { useRecentsStore } from '@/stores/use-recents';

import { AddGameDrawerController } from './AddGameDrawer';

// ── Loading skeleton ──────────────────────────────────────────────────────────

export function LibraryLoadingSkeleton() {
  return (
    <div className="space-y-2 sm:space-y-6">
      <Skeleton className="hidden sm:block h-24 w-full" />
      <Skeleton className="h-12 sm:h-16 w-full" />
      <div className="grid grid-cols-2 md:grid-cols-2 lg:grid-cols-3 gap-2 sm:gap-4">
        {Array.from({ length: 6 }).map((_, i) => (
          <Skeleton key={i} className="h-48 sm:h-64 w-full rounded-lg" />
        ))}
      </div>
    </div>
  );
}

export function LibraryContent() {
  useEffect(() => {
    useRecentsStore.getState().push({
      id: 'section-library',
      entity: 'game',
      title: 'Library',
      href: '/library',
    });
  }, []);

  return (
    <>
      <LibraryHome />
      {/* AddGameDrawer — driven by ?action=add URL param (Issue #5168) */}
      <AddGameDrawerController />
    </>
  );
}
