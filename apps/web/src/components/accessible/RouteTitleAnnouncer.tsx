/**
 * #5357: says the title of a page that arrives after Next's route announcer has read it.
 *
 * Next's announcer (`next/dist/client/components/app-router-announcer.js`) reads `document.title` in an effect of the
 * commit that changes the router's tree, and says it if it changed. A title set later is never read:
 * - the game page knows the game's name once the game is read (`useDocumentTitle`): a screen reader heard «Caricamento
 *   gioco — MeepleAI»;
 * - on `router.push` the `<title>` of the new page's metadata arrives in a later commit: it heard the title of the page
 *   left, the generic one of the app, or nothing.
 *
 * So, from each change of route and for `WATCH_MS`, this watches `<head>`. When the title has stayed the same for
 * `SETTLE_MS` (`useDocumentTitle` and Next swap `<title>` in bursts) and differs from the one Next read, it is said, in a
 * polite live region of its own, `#route-title-announcer`. Where Next read a provisional title the screen reader hears two: «Caricamento gioco —
 * MeepleAI», then «Catan · MeepleAI». A title that Next's region already holds is not said twice: Next reads the title
 * again at every change of its tree, even without a change of route (`history.replaceState`, #5573).
 *
 * The first load says nothing: a screen reader reads the title of the page it opens. What this takes from Next's
 * announcer is fixed by `__tests__/RouteTitleAnnouncer.next-contract.test.ts`.
 *
 * The region has no `role`: it is on every page, and `role="status"` is what the toasts and the notices of the pages are
 * found by (`getByRole('status')`, `[role="status"]` in the e2e specs).
 */

'use client';

import { useEffect, useRef, useState, type JSX } from 'react';

import { usePathname } from 'next/navigation';

/** How long the title must stay the same before it is said. */
export const SETTLE_MS = 400;
/** How long after a change of route a title that arrives is still the arrival on that route. */
export const WATCH_MS = 10_000;

/** What Next's announcer has said last: the text of its live region, in the shadow root of its element. */
function saidByNext(): string {
  const host = document.getElementsByTagName('next-route-announcer')[0];
  return host?.shadowRoot?.getElementById('__next-route-announcer__')?.textContent ?? '';
}

interface Announcement {
  readonly text: string;
  /** A new node for every announcement: a screen reader says the same text again only in a new node. */
  readonly key: number;
}

export function RouteTitleAnnouncer(): JSX.Element {
  const pathname = usePathname();
  const [announcement, setAnnouncement] = useState<Announcement>({ text: '', key: 0 });
  const route = useRef<string | null>(null);

  useEffect(() => {
    // Development mounts every effect twice: the same route is not a change of route.
    if (route.current === pathname) return;
    const firstLoad = route.current === null;
    route.current = pathname;
    if (firstLoad) return;

    // What Next's announcer has just read. Without a title it reads the first `<h1>`: no title of the app is the text
    // of an `<h1>` (they end in « · MeepleAI»), and a title Next said is in its region.
    let heard = document.title;
    let settling: ReturnType<typeof setTimeout> | undefined;
    const sayIfNew = (): void => {
      const title = document.title;
      if (!title || title === heard) return;
      heard = title;
      if (title === saidByNext()) return;
      setAnnouncement(previous => ({ text: title, key: previous.key + 1 }));
    };
    const observer = new MutationObserver(() => {
      clearTimeout(settling);
      settling = setTimeout(sayIfNew, SETTLE_MS);
    });
    observer.observe(document.head, { childList: true, subtree: true, characterData: true });
    const done = setTimeout(() => observer.disconnect(), WATCH_MS);
    return () => {
      observer.disconnect();
      clearTimeout(settling);
      clearTimeout(done);
    };
  }, [pathname]);

  return (
    <div id="route-title-announcer" aria-live="polite" aria-atomic="true" className="sr-only">
      <span key={announcement.key}>{announcement.text}</span>
    </div>
  );
}
