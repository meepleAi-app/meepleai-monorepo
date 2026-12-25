/**
 * #5357: the title a page sets after Next's route announcer has read `document.title` is said by
 * `RouteTitleAnnouncer`, once it settles, in a polite live region of its own.
 *
 * Next reads the title once per change of the router's tree, in an effect of the navigation's commit. The game page
 * knows the game's name only once the game is read (`useDocumentTitle`), and a page with a title in its metadata gets
 * that `<title>` in a later commit: a screen reader heard «Caricamento gioco — MeepleAI», or nothing.
 */

import { act, render, screen } from '@testing-library/react';
import { StrictMode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { RouteTitleAnnouncer, SETTLE_MS, WATCH_MS } from '../RouteTitleAnnouncer';

const nav = vi.hoisted(() => ({ pathname: '/library' }));

vi.mock('next/navigation', () => ({
  usePathname: () => nav.pathname,
}));

/** The live region of the announcer. */
function region(): HTMLElement {
  const element = document.getElementById('route-title-announcer');
  if (!element) throw new Error('no #route-title-announcer in the document');
  return element;
}

/** What the announcer has said: the text of its live region. */
function said(): string {
  return region().textContent ?? '';
}

/** Lets the `<head>` observer see the last changes, then the clock run on. */
async function wait(ms: number): Promise<void> {
  await act(async () => {
    await Promise.resolve();
    vi.advanceTimersByTime(ms);
  });
}

/** The text of the first `<title>` changed in place, the way React writes the new text of a `<title>` it owns. */
function rewriteTitleInPlace(text: string): void {
  const node = document.head.querySelector('title')?.firstChild;
  if (!node) throw new Error('no <title> with a text in <head>');
  node.nodeValue = text;
}

/** Next's route announcer as it is in the document: a live region inside the shadow root of its own element. */
function nextHasSaid(text: string): void {
  let host = document.getElementsByTagName('next-route-announcer')[0];
  if (!host) {
    host = document.createElement('next-route-announcer');
    const region = document.createElement('div');
    region.id = '__next-route-announcer__';
    host.attachShadow({ mode: 'open' }).appendChild(region);
    document.body.appendChild(host);
  }
  const region = host.shadowRoot?.getElementById('__next-route-announcer__');
  if (region) region.textContent = text;
}

/**
 * The app opened at `pathname`, with `title` already in the tab. Returns the way to go to another route: the title
 * there is what Next's announcer reads in the commit of the navigation.
 */
function openAt(pathname: string, title: string) {
  nav.pathname = pathname;
  document.title = title;
  const { rerender, unmount } = render(<RouteTitleAnnouncer />);
  return {
    unmount,
    navigate(to: string, titleAtTheCommit: string): void {
      document.title = titleAtTheCommit;
      nav.pathname = to;
      rerender(<RouteTitleAnnouncer />);
    },
  };
}

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
  document.getElementsByTagName('next-route-announcer')[0]?.remove();
  document.head.querySelectorAll('title').forEach(title => title.remove());
});

describe('RouteTitleAnnouncer (#5357)', () => {
  it('is a polite live region, out of sight', () => {
    openAt('/library', 'I miei giochi · MeepleAI');

    expect(region()).toHaveAttribute('aria-live', 'polite');
    expect(region()).toHaveAttribute('aria-atomic', 'true');
    expect(region()).toHaveClass('sr-only');
  });

  it('has no role: the toasts and the notices of the pages are the status messages found by their role', () => {
    openAt('/library', 'I miei giochi · MeepleAI');

    expect(region()).not.toHaveAttribute('role');
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });

  it('says nothing on the first load: the screen reader reads the title of the page it opens', async () => {
    openAt('/library/g1', 'Caricamento gioco — MeepleAI');

    document.title = 'Catan · MeepleAI';
    await wait(SETTLE_MS);

    expect(said()).toBe('');
  });

  it('says nothing on the first load in Strict Mode either, which runs the effect twice (next dev)', async () => {
    nav.pathname = '/library/g1';
    document.title = 'Caricamento gioco — MeepleAI';
    render(
      <StrictMode>
        <RouteTitleAnnouncer />
      </StrictMode>
    );

    document.title = 'Catan · MeepleAI';
    await wait(SETTLE_MS);

    expect(said()).toBe('');
  });

  it('hears a title whose text changes in place, as React writes it', async () => {
    const app = openAt('/library', 'I miei giochi · MeepleAI');
    app.navigate('/library/g1', 'Caricamento gioco — MeepleAI');

    rewriteTitleInPlace('Catan · MeepleAI');
    await wait(SETTLE_MS);

    expect(said()).toBe('Catan · MeepleAI');
  });

  it('says a title once: a later change to <head> that keeps it says nothing new', async () => {
    const app = openAt('/library', 'I miei giochi · MeepleAI');
    app.navigate('/library/g1', 'Caricamento gioco — MeepleAI');
    document.title = 'Catan · MeepleAI';
    await wait(SETTLE_MS);
    const first = region().firstElementChild;

    document.head.appendChild(document.createElement('meta'));
    await wait(SETTLE_MS);

    expect(region().firstElementChild).toBe(first);
  });

  it('says the title that arrives after the change of route, once it has settled', async () => {
    const app = openAt('/library', 'I miei giochi · MeepleAI');
    app.navigate('/library/g1', 'Caricamento gioco — MeepleAI');

    document.title = 'Catan · MeepleAI';
    await wait(SETTLE_MS - 1);
    expect(said()).toBe('');

    await wait(1);
    expect(said()).toBe('Catan · MeepleAI');
  });

  it('says titles swapped in a burst once, the last one', async () => {
    const app = openAt('/library', 'I miei giochi · MeepleAI');
    app.navigate('/games/g1', '');

    document.title = 'MeepleAI - AI-Powered Board Game Rules Assistant';
    await wait(SETTLE_MS / 2);
    document.title = 'Catan · MeepleAI';
    await wait(SETTLE_MS / 2);
    expect(said()).toBe('');

    await wait(SETTLE_MS / 2);
    expect(said()).toBe('Catan · MeepleAI');
  });

  it('does not say again a title that was there when the route changed: Next has said it', async () => {
    const app = openAt('/library/g1', 'Catan · MeepleAI');
    app.navigate('/library', 'I miei giochi · MeepleAI');

    // A change to <head> that leaves the title as it is.
    document.head.appendChild(document.createElement('meta'));
    document.title = 'I miei giochi · MeepleAI';
    await wait(SETTLE_MS);

    expect(said()).toBe('');
  });

  it('does not say a title that Next has just said: Next reads it again when its tree changes', async () => {
    const app = openAt('/library', 'I miei giochi · MeepleAI');
    app.navigate('/library/g1', 'Caricamento gioco — MeepleAI');

    document.title = 'Catan · MeepleAI';
    nextHasSaid('Catan · MeepleAI');
    await wait(SETTLE_MS);

    expect(said()).toBe('');
  });

  it('says nothing for an empty title, nor for the title Next read when it comes back after it', async () => {
    const app = openAt('/library', 'I miei giochi · MeepleAI');
    app.navigate('/library/g1', 'Caricamento gioco — MeepleAI');
    const before = region().firstElementChild;

    document.title = '';
    await wait(SETTLE_MS);
    document.title = 'Caricamento gioco — MeepleAI';
    await wait(SETTLE_MS);

    expect(said()).toBe('');
    expect(region().firstElementChild).toBe(before);
  });

  it('listens for a while only: a title that changes later is not the arrival on the page', async () => {
    const app = openAt('/library', 'I miei giochi · MeepleAI');
    app.navigate('/library/g1', 'Caricamento gioco — MeepleAI');

    await wait(WATCH_MS);
    document.title = 'Catan · MeepleAI';
    await wait(SETTLE_MS);

    expect(said()).toBe('');
  });

  it('starts again at the next change of route, and leaves the one before', async () => {
    const app = openAt('/library', 'I miei giochi · MeepleAI');
    app.navigate('/library/g1', 'Caricamento gioco — MeepleAI');
    document.title = 'Catan · MeepleAI';
    await wait(SETTLE_MS / 2);

    // Gone before the title settled: on the new route, that title is what Next reads.
    app.navigate('/library', 'Catan · MeepleAI');
    await wait(SETTLE_MS);
    expect(said()).toBe('');

    document.title = 'I miei giochi · MeepleAI';
    await wait(SETTLE_MS);
    expect(said()).toBe('I miei giochi · MeepleAI');
  });

  it('says the same title again when it arrives late on another visit', async () => {
    const app = openAt('/library', 'I miei giochi · MeepleAI');
    app.navigate('/library/g1', 'Caricamento gioco — MeepleAI');
    document.title = 'Catan · MeepleAI';
    await wait(SETTLE_MS);
    const first = region().firstElementChild;
    expect(said()).toBe('Catan · MeepleAI');

    app.navigate('/library', 'I miei giochi · MeepleAI');
    app.navigate('/library/g1', 'Caricamento gioco — MeepleAI');
    document.title = 'Catan · MeepleAI';
    await wait(SETTLE_MS);

    // A new node in the region: a screen reader says a polite region again when its content is replaced.
    expect(said()).toBe('Catan · MeepleAI');
    expect(region().firstElementChild).not.toBe(first);
  });

  it('stops listening when it goes, and leaves no timer behind', async () => {
    const app = openAt('/library', 'I miei giochi · MeepleAI');
    app.navigate('/library/g1', 'Caricamento gioco — MeepleAI');
    // A title waiting to settle when the announcer goes.
    document.title = 'Catan · MeepleAI';
    await wait(0);
    expect(vi.getTimerCount()).toBeGreaterThan(0);

    app.unmount();
    expect(vi.getTimerCount()).toBe(0);

    document.title = 'Carcassonne · MeepleAI';
    await wait(0);
    expect(vi.getTimerCount()).toBe(0);
  });
});
