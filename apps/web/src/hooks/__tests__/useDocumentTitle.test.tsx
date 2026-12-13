/**
 * #5315: `useDocumentTitle`, the title of the tab for a page that knows it only on the client (WCAG 2.4.2).
 *
 * On a client navigation Next mounts the `<title>` of the route's metadata again once the metadata of the new route
 * resolves, which can be after the effects of the page; React puts a new `<title>` before the others, and the tab shows
 * the first one. These tests do what React does (`head.insertBefore(title, head.querySelector('head > title'))`).
 */

import { cleanup, render, renderHook, waitFor } from '@testing-library/react';
import { useEffect } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { useDocumentTitle } from '../useDocumentTitle';

const METADATA = 'MeepleAI - AI-Powered Board Game Rules Assistant';

function mountMetadataTitle(text: string): HTMLTitleElement {
  const title = document.createElement('title');
  title.textContent = text;
  document.head.insertBefore(title, document.head.querySelector('title'));
  return title;
}

/** Lets the MutationObserver callbacks queued so far run. */
async function flushObservers(): Promise<void> {
  await new Promise(resolve => setTimeout(resolve, 0));
}

beforeEach(() => {
  for (const title of document.head.querySelectorAll('title')) title.remove();
  document.title = 'MeepleAI';
});

afterEach(() => {
  // React takes its own `<title>`s away when it unmounts: they must still be in <head> then.
  cleanup();
  for (const title of document.head.querySelectorAll('title')) title.remove();
});

describe('useDocumentTitle (#5315)', () => {
  it('puts the title in the tab', () => {
    renderHook(() => useDocumentTitle('Catan · MeepleAI'));

    expect(document.title).toBe('Catan · MeepleAI');
  });

  it('writes it again over a <title> mounted before the others after it', async () => {
    renderHook(() => useDocumentTitle('Catan · MeepleAI'));

    mountMetadataTitle(METADATA);

    await waitFor(() => expect(document.title).toBe('Catan · MeepleAI'));
  });

  it('writes it again when something else writes document.title', async () => {
    renderHook(() => useDocumentTitle('Catan · MeepleAI'));

    document.title = METADATA;

    await waitFor(() => expect(document.title).toBe('Catan · MeepleAI'));
  });

  it('a new title takes the place of the old one', () => {
    const { rerender } = renderHook(({ title }) => useDocumentTitle(title), {
      initialProps: { title: 'Caricamento gioco — MeepleAI' },
    });

    rerender({ title: 'Catan · MeepleAI' });

    expect(document.title).toBe('Catan · MeepleAI');
  });

  it('when the page goes its title goes too, and the later ones are left alone', async () => {
    const { unmount } = renderHook(() => useDocumentTitle('Catan · MeepleAI'));

    unmount();
    expect(document.title).toBe('MeepleAI');

    mountMetadataTitle('Libreria · MeepleAI');
    await flushObservers();
    expect(document.title).toBe('Libreria · MeepleAI');
  });

  // The private game page, left with the back button: Next had already put the title of the list when the page went,
  // and the tab said «» (the title captured on arrival, while Next's was not there yet, written back over it).
  it('when the page goes, the tab shows the title Next put meanwhile, whatever was there on arrival', async () => {
    for (const title of document.head.querySelectorAll('title')) title.remove();
    const { unmount } = renderHook(() => useDocumentTitle('Catan · MeepleAI'));
    mountMetadataTitle('Giochi privati · MeepleAI');
    await flushObservers();

    unmount();

    expect(document.title).toBe('Giochi privati · MeepleAI');
  });

  it("never writes into a <title> it did not create: Next's keep their text", async () => {
    const metadata = document.head.querySelector('title');
    renderHook(() => useDocumentTitle('Catan · MeepleAI'));
    const later = mountMetadataTitle(METADATA);
    await waitFor(() => expect(document.title).toBe('Catan · MeepleAI'));

    expect(metadata!.textContent).toBe('MeepleAI');
    expect(later.textContent).toBe(METADATA);
  });

  // Every page visit would otherwise leave an observer behind, called on every change of <head> for the life of the tab.
  it('stops watching <head> when the page goes', () => {
    const observe = vi.spyOn(MutationObserver.prototype, 'observe');
    const disconnect = vi.spyOn(MutationObserver.prototype, 'disconnect');
    try {
      const first = renderHook(() => useDocumentTitle('Catan · MeepleAI'));
      const second = renderHook(() => useDocumentTitle('Chiedi alle regole · Catan · MeepleAI'));
      expect(observe).toHaveBeenCalled();

      second.unmount();
      first.unmount();

      expect(new Set(disconnect.mock.contexts)).toEqual(new Set(observe.mock.contexts));
    } finally {
      observe.mockRestore();
      disconnect.mockRestore();
    }
  });

  it('two at once: the last one is in the tab, and the other comes back when it goes', async () => {
    const first = renderHook(() => useDocumentTitle('Catan · MeepleAI'));
    const second = renderHook(() => useDocumentTitle('Chiedi alle regole · Catan · MeepleAI'));
    expect(document.title).toBe('Chiedi alle regole · Catan · MeepleAI');

    mountMetadataTitle(METADATA);
    await waitFor(() => expect(document.title).toBe('Chiedi alle regole · Catan · MeepleAI'));
    // They do not rewrite each other: once settled, the title stays.
    await flushObservers();
    expect(document.title).toBe('Chiedi alle regole · Catan · MeepleAI');

    second.unmount();
    expect(document.title).toBe('Catan · MeepleAI');

    // Both gone: the tab shows the title Next put last.
    first.unmount();
    expect(document.title).toBe(METADATA);
  });

  // A `<title>` React mounts while it hydrates takes the first `<title>` of the document, unless React put it there or
  // it has `itemprop` (react-dom, commit of a hoistable `<title>`). The hook's `<title>` was taken that way on a page
  // loaded directly: React wrote the title of the metadata into it, and took it out of the document with the metadata
  // of the next route («Gestisci»: the announcer read the title of the metadata).
  it("React does not take the hook's <title> for one of its own", () => {
    renderHook(() => useDocumentTitle('Catan · MeepleAI'));
    for (const title of document.head.querySelectorAll('title')) {
      if (title.textContent !== 'Catan · MeepleAI') title.remove();
    }
    const metadata = render(<title>{METADATA}</title>, { hydrate: true });

    const texts = [...document.head.querySelectorAll('title')].map(title => title.textContent);
    expect(texts).toContain(METADATA);
    expect(texts).toContain('Catan · MeepleAI');

    metadata.unmount();
    expect(document.title).toBe('Catan · MeepleAI');
  });
});

/**
 * A layout that names the game has pages under it with a title of their own in their metadata (the libro game, under
 * `/library/[gameId]/play`): there it passes no title, and claims nothing.
 */
describe('useDocumentTitle — no title (#5315)', () => {
  const PLAY = 'Riprendi campagna · Libro game';

  it("null claims nothing: no <title> of the hook, and the tab keeps Next's", async () => {
    const before = [...document.head.querySelectorAll('title')];

    renderHook(() => useDocumentTitle(null));

    expect([...document.head.querySelectorAll('title')]).toEqual(before);
    expect(document.title).toBe('MeepleAI');
    mountMetadataTitle(PLAY);
    await flushObservers();
    expect(document.title).toBe(PLAY);
  });

  it('from a title to none: its <title> goes, and the tab shows the one Next put', async () => {
    const { rerender } = renderHook(({ title }) => useDocumentTitle(title), {
      initialProps: { title: 'Catan · MeepleAI' as string | null },
    });
    mountMetadataTitle(PLAY);
    await waitFor(() => expect(document.title).toBe('Catan · MeepleAI'));

    rerender({ title: null });

    expect(document.title).toBe(PLAY);
    expect([...document.head.querySelectorAll('title')].map(t => t.textContent)).not.toContain(
      'Catan · MeepleAI'
    );
  });

  it('from none to a title: the tab takes it', () => {
    const { rerender } = renderHook(({ title }) => useDocumentTitle(title), {
      initialProps: { title: null as string | null },
    });

    rerender({ title: 'Catan · MeepleAI' });

    expect(document.title).toBe('Catan · MeepleAI');
  });

  it('null next to a page that claims a title: that title stays in the tab', () => {
    renderHook(() => useDocumentTitle('Catan · MeepleAI'));

    renderHook(() => useDocumentTitle(null));

    expect(document.title).toBe('Catan · MeepleAI');
  });
});

/**
 * Next's route announcer (`AppRouterAnnouncer`) reads `document.title` in an effect on the route tree, mounted after
 * the page: in the commit of the navigation, after the effects of the page and before any MutationObserver callback.
 * In the same commit Next can mount the `<title>` of the new route's metadata, and React puts it first. The title the
 * announcer reads is the one a screen reader says.
 */
describe('useDocumentTitle — the title the route announcer reads (#5315)', () => {
  function Announcer({ tree, reads }: { readonly tree: string; readonly reads: string[] }) {
    useEffect(() => {
      reads.push(document.title);
    }, [tree, reads]);
    return null;
  }

  function GameLayout({ segment }: { readonly segment: string }) {
    useDocumentTitle('Root · MeepleAI');
    return <div data-segment={segment} />;
  }

  function App({ route, reads }: { readonly route: string; readonly reads: string[] }) {
    return (
      <>
        <GameLayout segment={route} />
        <title key={route}>{METADATA}</title>
        <Announcer tree={route} reads={reads} />
      </>
    );
  }

  // The game page and its documents (`/kb`), and back: the hook's title does not change, the metadata's is mounted
  // again with the route. The announcer read «MeepleAI - AI-Powered Board Game Rules Assistant».
  it("reads the hook's title in the commit of a navigation that mounts the metadata's again", () => {
    const reads: string[] = [];
    const { rerender } = render(<App route="game" reads={reads} />);

    rerender(<App route="kb" reads={reads} />);
    rerender(<App route="game" reads={reads} />);

    expect(reads).toEqual(['Root · MeepleAI', 'Root · MeepleAI', 'Root · MeepleAI']);
  });

  const PLAY = 'Riprendi campagna · Libro game';

  /** The layout of the game claims no title under `/play`, whose page has its own in its metadata. */
  function GameLayoutWithOwnTitles({ route }: { readonly route: string }) {
    useDocumentTitle(route === 'play' ? null : 'Root · MeepleAI');
    return <div data-segment={route} />;
  }

  function AppWithOwnTitles({
    route,
    reads,
  }: {
    readonly route: string;
    readonly reads: string[];
  }) {
    return (
      <>
        <GameLayoutWithOwnTitles route={route} />
        <title key={route}>{route === 'play' ? PLAY : METADATA}</title>
        <Announcer tree={route} reads={reads} />
      </>
    );
  }

  // The game page, then its libro game, and back: the announcer read «Root · MeepleAI» on /play too.
  it('reads the title of a page with its own in the commit that reaches it, and the game’s on the way back', () => {
    const reads: string[] = [];
    const { rerender } = render(<AppWithOwnTitles route="game" reads={reads} />);

    rerender(<AppWithOwnTitles route="play" reads={reads} />);
    rerender(<AppWithOwnTitles route="game" reads={reads} />);

    expect(reads).toEqual(['Root · MeepleAI', PLAY, 'Root · MeepleAI']);
  });
});
