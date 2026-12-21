/**
 * #5315: the title of the tab (WCAG 2.4.2) for a page that knows it only on the client, such as the page of a game
 * once the game is read.
 *
 * The tab shows the first `<title>` of the document. Next renders the title of the route's metadata (the generic one of
 * the root layout) as a React `<title>`, and on a client navigation it can mount it again once the metadata of the new
 * route resolves, after the effects of the page: React puts a new `<title>` before the others. A title written once
 * with `document.title` in an effect was lost that way (`/library/[id]/agent` reached from the game page said «MeepleAI
 * - AI-Powered Board Game Rules Assistant»); and writing it into Next's `<title>` changed an element React owns, which
 * then had to be given back a text captured earlier, sometimes before Next had put any title there.
 *
 * So the hook never writes into a `<title>` it did not create: it keeps one of its own first in `<head>`, moved back to
 * the front whenever a `<title>` arrives before it, for as long as the page is mounted. When the page goes, its
 * `<title>` goes, and the tab shows the one Next keeps for the route.
 *
 * Next's route announcer (`AppRouterAnnouncer`) reads `document.title` in an effect of the commit of a navigation,
 * after the effects of the page and before any MutationObserver callback: what it reads is what a screen reader says.
 * Two things kept it from reading the hook's title.
 * - React reuses the first `<title>` of the document for one it mounts while it hydrates, if React did not put it there
 *   and it has no `itemprop`: it wrote the generic title into the hook's, and took it out of the document with the
 *   metadata of the next route. The hook's `<title>` carries an `itemprop`, so React leaves it alone (with no
 *   `itemscope` around it, it is a property of nothing).
 * - In the same commit Next can mount the `<title>` of the new route, first. The page is rendered again by that
 *   navigation, so after every render of the page, in its layout effects, the hook's `<title>` goes back to the front.
 *
 * One title at a time is in the tab: the last one put there. When it goes, the one before it comes back.
 *
 * A page with a static title in Next's metadata gets that `<title>` only in a later commit than the announcer's
 * reading, on a client navigation: the layout that names its pages claims that title too, with the same text (the
 * libro game under `/library/[gameId]/play`, `_lib/page-titles`).
 */

import { useEffect, useLayoutEffect } from 'react';

interface Claim {
  readonly title: string;
}

/** The titles of the mounted pages, oldest first: the last one is in the tab. */
const claims: Claim[] = [];
/** The `<title>` of the hook: first in `<head>` while a page claims the tab, out of the document otherwise. */
let element: HTMLTitleElement | null = null;

function showLastClaim(): void {
  const claim = claims.at(-1);
  if (!claim) {
    element?.remove();
    return;
  }
  if (!element) {
    element = document.createElement('title');
    element.setAttribute('itemprop', 'name');
  }
  if (element.textContent !== claim.title) element.textContent = claim.title;
  const first = document.head.querySelector('title');
  if (first !== element) document.head.insertBefore(element, first);
}

export function useDocumentTitle(title: string): void {
  // No dependencies: after every render, a `<title>` mounted by the same commit goes behind the hook's.
  useLayoutEffect(() => {
    showLastClaim();
  });
  useEffect(() => {
    const claim: Claim = { title };
    claims.push(claim);
    showLastClaim();
    // Each mounted page watches `<head>`, and puts back the same title: the last claim's.
    const observer = new MutationObserver(showLastClaim);
    observer.observe(document.head, { childList: true, subtree: true });
    return () => {
      observer.disconnect();
      claims.splice(claims.indexOf(claim), 1);
      showLastClaim();
    };
  }, [title]);
}
