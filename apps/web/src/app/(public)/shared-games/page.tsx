/**
 * /shared-games — public catalog index (Issue #596).
 *
 * Server component shell — exports SEO metadata + ISR `revalidate = 60`
 * (aligned with backend HybridCache TTL, see Wave A.3a spec §3.6) and seeds
 * the client body with three SSR reads (`load-initial-data.ts`):
 *   - searchSharedGames({ pageSize: 100 }) → initial paged catalog
 *   - getTopContributors(5)                → sidebar leaderboard
 *   - getCategories()                      → name→Guid map for genre filter
 *
 * #5253: a failed CATALOG or CATEGORIES read at runtime propagates, so Next
 * keeps the last good page instead of caching an empty catalogue or genre
 * map; both are tolerated only during the build and in development. The
 * contributors leaderboard is decorative and always tolerated, with a
 * warning in the log.
 *
 * Mockup parity: `admin-mockups/design_files/sp3-shared-games.jsx`
 * Spec: `docs/superpowers/specs/2026-04-28-v2-migration-wave-a-3b-shared-games-fe.md` §3.5
 */

import { Suspense, type JSX } from 'react';

import { loadInitialData } from './load-initial-data';
import { SharedGamesPageClient } from './page-client';

import type { Metadata } from 'next';

export const revalidate = 60;

export const metadata: Metadata = {
  title: 'Catalogo community — MeepleAI',
  description:
    'Esplora i giochi condivisi dalla community: toolkit, agenti AI e knowledge base creati per ogni titolo. Filtra per genere, scopri i top contributors e trova ispirazione.',
  robots: { index: true, follow: true },
  openGraph: {
    title: 'Catalogo community — MeepleAI',
    description: 'Esplora i giochi condivisi dalla community: toolkit, agenti AI e knowledge base.',
    type: 'website',
  },
};

export default async function SharedGamesPage(): Promise<JSX.Element> {
  const { initial, contributors, categories } = await loadInitialData();

  return (
    <Suspense fallback={<SharedGamesPageFallback />}>
      <SharedGamesPageClient
        initial={initial}
        contributors={contributors}
        categories={categories}
      />
    </Suspense>
  );
}

function SharedGamesPageFallback(): JSX.Element {
  return (
    <main aria-busy="true" aria-live="polite" className="min-h-screen bg-background">
      <div className="mx-auto max-w-[1280px] px-4 py-12 sm:px-8" />
    </main>
  );
}
