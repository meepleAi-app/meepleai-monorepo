/**
 * #5443: the offline notice that every page mounts (`PWAProvider` → `OfflineIndicator`).
 *
 * Four defects: almost white text on a yellow fill (1.77:1), no live region, English words written in the component,
 * and a 32 px «Sync». The words now come from the catalogue: read here in Italian, and in English for the e2e spec,
 * which runs with the browser in `en-US`.
 */

import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { EnglishIntl, ItalianIntl } from '@/test-utils/intl-wrapper';

import { OfflineIndicator } from '../OfflineIndicator';

type SyncStatus = 'idle' | 'syncing' | 'completed' | 'failed';

const mockUsePWA = vi.fn();
vi.mock('@/lib/domain-hooks/usePWA', () => ({
  usePWA: () => mockUsePWA(),
}));

// The notice enters and leaves with framer-motion: here it is there at once, without the animation props on the DOM.
vi.mock('framer-motion', async () => {
  const actual = await vi.importActual('framer-motion');
  return {
    ...actual,
    motion: {
      div: ({
        children,
        initial: _initial,
        animate: _animate,
        exit: _exit,
        transition: _transition,
        ...props
      }: {
        children?: React.ReactNode;
        initial?: unknown;
        animate?: unknown;
        exit?: unknown;
        transition?: unknown;
      }) => <div {...props}>{children}</div>,
    },
    AnimatePresence: ({ children }: { children?: React.ReactNode }) => <>{children}</>,
  };
});

function network(isOnline: boolean, pendingCount = 0, status: SyncStatus = 'idle', sync = vi.fn()) {
  mockUsePWA.mockReturnValue({ isOnline, syncState: { pendingCount, status }, actions: { sync } });
}

const inItalian = () => render(<OfflineIndicator />, { wrapper: ItalianIntl });

/** The notice: the element inside the live region that carries the fill. */
const notice = () => screen.getByTestId('offline-indicator-notice');

beforeEach(() => {
  vi.clearAllMocks();
});

describe('OfflineIndicator — the words, in Italian (#5443)', () => {
  it('offline, with nothing pending', () => {
    network(false);
    inItalian();

    expect(screen.getByText('Sei offline')).toBeInTheDocument();
    expect(
      screen.getByText('Le modifiche si sincronizzeranno al ritorno della connessione')
    ).toBeInTheDocument();
  });

  it.each([
    [1, '1 azione in attesa'],
    [3, '3 azioni in attesa'],
  ])('offline, with %i action pending', (count, text) => {
    network(false, count);
    inItalian();

    expect(screen.getByText(text)).toBeInTheDocument();
  });

  it.each([
    [1, '1 azione rimasta'],
    [2, '2 azioni rimaste'],
  ])('syncing, with %i left', (count, text) => {
    network(true, count, 'syncing');
    inItalian();

    expect(screen.getByText('Sincronizzazione in corso…')).toBeInTheDocument();
    expect(screen.getByText(text)).toBeInTheDocument();
  });

  it('a sync that failed, with the action that failed still pending', () => {
    network(true, 1, 'failed');
    inItalian();

    expect(screen.getByText('Sincronizzazione non riuscita')).toBeInTheDocument();
    expect(screen.getByText('Alcune azioni non sono state sincronizzate')).toBeInTheDocument();
  });

  it('online, with actions waiting, and the button that syncs them', async () => {
    const sync = vi.fn().mockResolvedValue({});
    network(true, 2, 'idle', sync);
    inItalian();

    expect(screen.getByText('Da sincronizzare')).toBeInTheDocument();
    expect(screen.getByText('2 azioni in attesa')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Sincronizza' }));
    await waitFor(() => expect(sync).toHaveBeenCalledTimes(1));
  });

  it('a sync that completed, as the notice shows it for its last two seconds', () => {
    // «Synced» never opens the notice: it is what a notice already on screen says before it goes.
    network(false);
    const { rerender } = inItalian();
    network(true, 0, 'completed');
    rerender(<OfflineIndicator />);

    expect(screen.getByText('Sincronizzato')).toBeInTheDocument();
    expect(screen.getByText('Tutte le modifiche sono salvate')).toBeInTheDocument();
  });

  it('in English the words are those the e2e spec reads', () => {
    network(false);
    render(<OfflineIndicator />, { wrapper: EnglishIntl });

    expect(screen.getByText('You are offline')).toBeInTheDocument();
    expect(screen.getByText('Changes will sync when connected')).toBeInTheDocument();
  });
});

describe('OfflineIndicator — a live region (#5443)', () => {
  it('the region is on the page before the network drops, and the notice arrives in it', () => {
    // A live region announces a change of its content: one that appears together with its message is often
    // not announced at all. So the region is there, empty, while the network is up.
    network(true);
    const { rerender } = inItalian();
    const region = screen.getByRole('status');
    expect(region).toBeEmptyDOMElement();

    network(false);
    rerender(<OfflineIndicator />);

    expect(screen.getByRole('status')).toBe(region);
    expect(region).toHaveTextContent('Sei offline');
  });

  it('when the network comes back, the region says that everything is saved', () => {
    network(false);
    const { rerender } = inItalian();
    const region = screen.getByRole('status');

    network(true, 0, 'completed');
    rerender(<OfflineIndicator />);

    expect(region).toHaveTextContent('Sincronizzato');
  });
});

describe('OfflineIndicator — reads at AA, and its button is a 44 px target (#5443)', () => {
  // The browser measures the pair (e2e/offline-resilience.spec.ts, light and dark). What jsdom can hold is that every
  // state uses that one pair: an opaque popover surface, its foreground, and the muted foreground for the second line.
  // The state shows in the accent border and in the icon, never in the colour of the words.
  it.each([
    ['offline', false, 0, 'idle'],
    ['offline with actions pending', false, 2, 'idle'],
    ['syncing', true, 2, 'syncing'],
    ['failed', true, 1, 'failed'],
    ['waiting', true, 2, 'idle'],
    ['synced', true, 0, 'completed'],
  ] as const)(
    '%s: the words are on the popover surface, in its foreground',
    (_state, isOnline, count, status) => {
      // Every state from a notice already on screen, as «Synced» can only be reached.
      network(false);
      const { rerender } = inItalian();
      network(isOnline, count, status);
      rerender(<OfflineIndicator />);

      const card = notice();
      expect(card).toHaveClass('bg-popover', 'text-popover-foreground');
      // An opaque fill: a translucent one takes its colour from whatever page is behind the notice.
      expect(card.className).not.toMatch(/(^|\s)bg-[^\s]+\/\d+/);
      expect(card.className).not.toMatch(/(^|\s)text-(yellow|blue|red|orange|green)-/);

      const second = screen.getByTestId('offline-indicator-detail');
      expect(second).toHaveClass('text-muted-foreground');
      expect(second.className).not.toMatch(/opacity-/);
    }
  );

  it('«Sincronizza» is at least 44 × 44', () => {
    network(true, 2);
    inItalian();

    const button = screen.getByRole('button', { name: 'Sincronizza' });
    // jsdom has no layout: h-11 and min-w-11 are 2.75rem, 44 px.
    expect(button).toHaveClass('h-11', 'min-w-11');
    expect(button).not.toHaveClass('h-8');
  });
});

describe('OfflineIndicator — does not cover the bottom navigation (#5443)', () => {
  // Measured at 390 × 844 with `elementFromPoint` on the centre of each tab: with `bottom-0` the notice (z-50) sat over
  // the whole MobileBottomBar (z-40), so offline, which is when the notice shows, no section could be opened. The
  // browser measures it (e2e/offline-resilience.spec.ts, mobile); jsdom can hold the anchor.
  it('on the phone it stands above the bar and the cookie banner, from md down to them', () => {
    network(false);
    inItalian();
    const region = screen.getByRole('status');

    expect(region.className).toContain(
      'bottom-[calc(var(--size-mobile-nav-height,4.5rem)+var(--cookie-banner-height,0px))]'
    );
    expect(region.className).toContain('md:bottom-[var(--cookie-banner-height,0px)]');
    // `bottom-0` beside them would win or lose on the order of the stylesheet: it must not come back.
    expect(region.className).not.toMatch(/(^|\s)bottom-0(\s|$)/);
  });

  it('at the top it stays at the top', () => {
    network(false);
    render(<OfflineIndicator position="top" />, { wrapper: ItalianIntl });

    expect(screen.getByRole('status')).toHaveClass('top-0');
    expect(screen.getByRole('status').className).not.toMatch(/bottom-/);
  });
});
