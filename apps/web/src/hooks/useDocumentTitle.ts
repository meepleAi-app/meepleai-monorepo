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
 * One title at a time is in the tab: the last one put there. When it goes, the one before it comes back.
 */

import { useEffect } from 'react';

interface Claim {
  readonly title: string;
}

/** The titles of the mounted pages, oldest first: the last one is in the tab. */
const claims: Claim[] = [];
/** The `<title>` of the hook, first in `<head>` while a page claims the tab. */
let element: HTMLTitleElement | null = null;
let observer: MutationObserver | null = null;

function showLastClaim(): void {
  const claim = claims.at(-1);
  if (!claim) return;
  element ??= document.createElement('title');
  if (element.textContent !== claim.title) element.textContent = claim.title;
  const first = document.head.querySelector('title');
  if (first !== element) document.head.insertBefore(element, first);
}

export function useDocumentTitle(title: string): void {
  useEffect(() => {
    const claim: Claim = { title };
    claims.push(claim);
    showLastClaim();
    if (!observer) {
      observer = new MutationObserver(showLastClaim);
      observer.observe(document.head, { childList: true, subtree: true, characterData: true });
    }
    return () => {
      claims.splice(claims.indexOf(claim), 1);
      if (claims.length > 0) {
        showLastClaim();
        return;
      }
      observer?.disconnect();
      observer = null;
      element?.remove();
      element = null;
    };
  }, [title]);
}
