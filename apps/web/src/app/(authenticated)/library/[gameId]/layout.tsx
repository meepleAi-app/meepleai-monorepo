/**
 * Library Game Detail Layout
 * Issue #5042 — Library + Game Detail Hub
 *   (#4105: that number resolves to nothing in this repository — it belongs to
 *   a family of #50xx references across the codebase whose origin is not this
 *   issue tracker. The verifiable history of this file is #2158 and #1816
 *   below; do not spend time chasing #5042.)
 *
 * Canonical route: /library/[gameId]
 *
 * #2158 (Fix #2 codemod + visual-smoke follow-up): the legacy `PageHeader`
 * (h1 + tabs + primaryAction) was the pre-Asse-B header. After codemod the
 * first attempt was to register the breadcrumb + 4 tabs via `useMiniNavConfig`,
 * but visual smoke showed that the page already rendered the game title as a
 * big hero and its own tab nav, so the MiniNavSlot strip was duplicating
 * navigation. Same pattern as `/library` (LibraryHome): the page owns its title
 * — the layout no longer consumes MiniNavSlot. Since #5315 the page is the game
 * page (`GamePage`): its band carries the title, and there are no tabs.
 *
 * #1816 P2-2 — `document.title` still resolves the game name from
 * `useLibraryGameDetail` (3-state: loading / loaded / 404). The page itself
 * also calls `useLibraryGameDetail` — React Query dedupes via the shared
 * `libraryKeys.gameDetail(gameId)` key, so no duplicate fetch.
 */

'use client';

import { Suspense, type ReactNode } from 'react';

import { useParams, useSelectedLayoutSegments } from 'next/navigation';

import { useLibraryGameDetail } from '@/hooks/queries/useLibrary';
import { useDocumentTitle } from '@/hooks/useDocumentTitle';
import { useTranslation } from '@/hooks/useTranslation';

import { libraryGameRoute } from './_lib/library-game-route';
import { ownPageTitle } from './_lib/page-titles';

const DOCUMENT_TITLE = 'pages.library.gameDetail.documentTitle';

/**
 * #5315: the title of a page of the game that says which page it is: the chat, the documents, the scoresheet. Next's
 * route announcer says the title of the page it arrives on, and nothing when that title is the one of the page it
 * left: from the game page to its documents and back a screen reader heard nothing. The libro-game pages (`/play` and
 * below) have titles of their own in their metadata, and the layout claims the same text (`ownPageTitle`): with a client
 * navigation Next puts that `<title>` in the document only after the announcer has read.
 */
const PAGE_TITLE_FORMAT: ReadonlyMap<string, string> = new Map([
  ['agent', `${DOCUMENT_TITLE}.chatFormat`],
  ['kb', `${DOCUMENT_TITLE}.kbFormat`],
  ['toolkit', `${DOCUMENT_TITLE}.toolkitFormat`],
]);

// Exported for unit testing the 3-state document.title resolution (#1816 P2-2)
// without forcing tests through the Suspense boundary.
export function LibraryGameHeader() {
  const { gameId } = useParams<{ gameId: string }>();
  const { t } = useTranslation();
  // #5315: the chat of the game (`/agent`) is a page of its own, and says so in its title (WCAG 2.4.2).
  const segments = useSelectedLayoutSegments();
  const segment = segments[0] ?? null;

  const { data: gameDetail, isLoading, isError } = useLibraryGameDetail(gameId);

  // State resolution for browser document.title (a11y + SEO), so that the title says what the page says. #5315: the
  // game page and its chat (`/agent`) follow `libraryGameRoute`, where a catalog answer the library could not confirm
  // is a failed read, not the game. `isFresh`: the layout only names, it never sends the user anywhere, so an answer
  // from the cache is decided as the page will decide it once read again. The other pages under the game (the
  // documents, the scoresheet) show the game from any answer: their title names it, and says «did not load» only when
  // there is no answer at all.
  const followsRoute = segment === null || segment === 'agent';
  const route = followsRoute
    ? libraryGameRoute(gameId, { data: gameDetail, isError, isFresh: true })
    : null;
  let documentTitle: string;
  if (route ? route.kind === 'loading' : isLoading) {
    documentTitle = t('pages.library.gameDetail.documentTitle.loading');
  } else if (route ? route.kind === 'error' : isError && !gameDetail?.gameTitle) {
    // #5315: a read that failed is not «not found» — the page says the game did not load.
    documentTitle = t('pages.library.gameDetail.documentTitle.error');
  } else if (route?.kind !== 'not-found' && gameDetail?.gameTitle) {
    const format = PAGE_TITLE_FORMAT.get(segment ?? '') ?? `${DOCUMENT_TITLE}.format`;
    documentTitle = t(format, { gameName: gameDetail.gameTitle });
  } else {
    documentTitle = t('pages.library.gameDetail.documentTitle.notFound');
  }

  // Document title — it goes with the layout, so the browser tab does not
  // retain the game name when navigating to a non-library surface. #5315: kept
  // over the `<title>` Next mounts again after a client navigation; under a page
  // with a title of its own in its metadata, that title, already in the commit
  // of the navigation the route announcer reads.
  useDocumentTitle(ownPageTitle(segments) ?? documentTitle);

  return null;
}

export default function LibraryGameDetailLayout({ children }: { children: ReactNode }) {
  return (
    <>
      <Suspense fallback={null}>
        <LibraryGameHeader />
      </Suspense>
      {children}
    </>
  );
}
