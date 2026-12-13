/**
 * #5315: `useDocumentTitle`, the title of the tab for a page that knows it only on the client (WCAG 2.4.2).
 *
 * On a client navigation Next mounts the `<title>` of the route's metadata again once the metadata of the new route
 * resolves, which can be after the effects of the page; React puts a new `<title>` before the others, and the tab shows
 * the first one. These tests do what React does (`head.insertBefore(title, head.querySelector('head > title'))`).
 */

import { renderHook, waitFor } from '@testing-library/react';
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
});
