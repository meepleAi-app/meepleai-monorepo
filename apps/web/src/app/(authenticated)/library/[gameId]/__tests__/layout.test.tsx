/**
 * Library Game Detail Layout — #1816 P2-2 + #2158 regression
 *
 * #1816 P2-2 introduced 3-state document.title resolution:
 *   - loading: document.title "Loading game — MeepleAI"
 *   - loaded:  document.title "Catan · MeepleAI"
 *   - 404:     document.title "Game not found — MeepleAI"
 *
 * #2158 (Fix #2 codemod + visual-smoke follow-up) retired the legacy
 * `PageHeader` (h1 + tabs + primaryAction). The visual smoke pass also
 * surfaced that the page already owned BOTH the title hero AND a 5-tab nav,
 * so the post-codemod MiniNavSlot strip would have shown a duplicate (4-tab)
 * navigation. The layout therefore neither renders an h1 nor registers a
 * MiniNavSlot config — it only manages `document.title`. Since #5315 the page
 * is the game page: its band carries the h1, and there are no tabs.
 *
 * Test scope: the inner `LibraryGameHeader` (exported for this purpose).
 */

import { waitFor } from '@testing-library/react';
import { useParams, useSelectedLayoutSegment } from 'next/navigation';
import { describe, it, expect, vi, beforeEach, afterEach, type Mock } from 'vitest';

import { renderWithIntl } from '../../../../../__tests__/fixtures/common-fixtures';

import { LibraryGameHeader } from '../layout';

// ── Mocks ────────────────────────────────────────────────────────────────────

vi.mock('next/navigation', () => ({
  useParams: vi.fn(),
  useSelectedLayoutSegment: vi.fn(),
}));

const mockUseLibraryGameDetail = vi.fn();
vi.mock('@/hooks/queries/useLibrary', () => ({
  useLibraryGameDetail: (...args: unknown[]) => mockUseLibraryGameDetail(...args),
}));

const useMiniNavConfigMock = vi.fn();
vi.mock('@/hooks/useMiniNavConfig', () => ({
  useMiniNavConfig: (cfg: unknown) => useMiniNavConfigMock(cfg),
}));

beforeEach(() => {
  vi.clearAllMocks();
  (useParams as Mock).mockReturnValue({ gameId: 'cc1678e8-f460-4b53-81f6-6d6539f82b65' });
  // The game page itself: no segment below the layout.
  (useSelectedLayoutSegment as Mock).mockReturnValue(null);
});

describe('LibraryGameHeader — #5315', () => {
  it('a read that failed is not «not found»: the title says the game did not load', () => {
    mockUseLibraryGameDetail.mockReturnValue({ data: undefined, isLoading: false, isError: true });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Game failed to load — MeepleAI');
  });

  it('the chat of the game (`/agent`) has its own title, not the one of the game page', () => {
    (useSelectedLayoutSegment as Mock).mockReturnValue('agent');
    mockUseLibraryGameDetail.mockReturnValue({ data: { gameTitle: 'Catan' }, isLoading: false });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Ask the rules · Catan · MeepleAI');
  });

  // The library read failed and the catalog answered: the page says the game did not load (libraryGameRoute), and so
  // does the title, not the name of a game the page does not show.
  it('a catalog answer that the library could not confirm is a failed read: the title says so', () => {
    mockUseLibraryGameDetail.mockReturnValue({
      data: { libraryEntryId: '', gameTitle: 'Catan', source: 'catalog-unverified' },
      isLoading: false,
      isError: false,
    });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Game failed to load — MeepleAI');
  });

  // `/agent` decides from libraryGameRoute too, and shows the same failed read.
  it('the chat of the game: a catalog answer the library could not confirm is a failed read there too', () => {
    (useSelectedLayoutSegment as Mock).mockReturnValue('agent');
    mockUseLibraryGameDetail.mockReturnValue({
      data: { libraryEntryId: '', gameTitle: 'Catan', source: 'catalog-unverified' },
      isLoading: false,
      isError: false,
    });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Game failed to load — MeepleAI');
  });

  // The documents (`/kb`) and the scoresheet (`/toolkit/[sessionId]`) do not follow libraryGameRoute: they show the
  // game from the same answer, so the title names it, as before #5315.
  it.each([
    ['kb', 'Knowledge Base · Catan · MeepleAI'],
    ['toolkit', 'Scoresheet · Catan · MeepleAI'],
  ])(
    'the page /%s shows the game from a catalog answer the library could not confirm: the title names it',
    (segment, title) => {
      (useSelectedLayoutSegment as Mock).mockReturnValue(segment);
      mockUseLibraryGameDetail.mockReturnValue({
        data: { libraryEntryId: '', gameTitle: 'Catan', source: 'catalog-unverified' },
        isLoading: false,
        isError: false,
      });

      renderWithIntl(<LibraryGameHeader />);

      expect(document.title).toBe(title);
    }
  );

  // React Query keeps the last answer when a rereading fails: the page still shows the game, and so does the title.
  it('under the other pages a rereading that failed keeps the title of the game shown', () => {
    (useSelectedLayoutSegment as Mock).mockReturnValue('kb');
    mockUseLibraryGameDetail.mockReturnValue({
      data: { libraryEntryId: 'entry-1', gameTitle: 'Catan', source: 'library' },
      isLoading: false,
      isError: true,
    });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Knowledge Base · Catan · MeepleAI');
  });

  it('under the other pages the first read in progress says the game is loading', () => {
    (useSelectedLayoutSegment as Mock).mockReturnValue('kb');
    mockUseLibraryGameDetail.mockReturnValue({ data: undefined, isLoading: true, isError: false });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Loading game — MeepleAI');
  });

  it('under the other pages a failed read with no answer still says the game did not load', () => {
    (useSelectedLayoutSegment as Mock).mockReturnValue('kb');
    mockUseLibraryGameDetail.mockReturnValue({ data: undefined, isLoading: false, isError: true });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Game failed to load — MeepleAI');
  });

  // Next's route announcer says the title of the page it arrives on, and nothing when the title is the same as the
  // page it left: from the game page to its documents and back, a screen reader heard nothing. The pages under the game
  // that the game page opens say which page of the game they are, as the chat does.
  it.each([
    ['kb', 'Knowledge Base · Catan · MeepleAI'],
    ['toolkit', 'Scoresheet · Catan · MeepleAI'],
  ])('the page /%s says which page of the game it is', (segment, title) => {
    (useSelectedLayoutSegment as Mock).mockReturnValue(segment);
    mockUseLibraryGameDetail.mockReturnValue({ data: { gameTitle: 'Catan' }, isLoading: false });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe(title);
  });
});

/**
 * The libro-game pages (`/play` and below) have titles of their own in their metadata: «Riprendi campagna · Libro
 * game», «Campagna libro game», «Encounter Book | MeepleAI», «Traduci pagina libro game». The layout claimed the title
 * of the game over them, on a direct load and after every navigation, and the route announcer read «Catan · MeepleAI».
 */
describe('LibraryGameHeader — the libro-game pages keep their own title (#5315)', () => {
  const PLAY = 'Riprendi campagna · Libro game';

  afterEach(() => {
    for (const title of document.head.querySelectorAll('title[data-test-metadata]')) title.remove();
  });

  it.each([
    ['the game read', { data: { gameTitle: 'Catan' }, isLoading: false, isError: false }],
    ['the game being read', { data: undefined, isLoading: true, isError: false }],
    ['the read failed', { data: undefined, isLoading: false, isError: true }],
    ['the game not found', { data: null, isLoading: false, isError: false }],
  ])('under /play the layout claims no title (%s): the tab shows the page’s', (_label, read) => {
    (useSelectedLayoutSegment as Mock).mockReturnValue('play');
    mockUseLibraryGameDetail.mockReturnValue(read);
    mountMetadataTitle(PLAY);

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe(PLAY);
    // The hook's own `<title>` (it carries `itemprop`) is not created at all.
    expect(document.head.querySelector('title[itemprop]')).toBeNull();
  });

  // The game page, then its libro game: the layout stays mounted, and its segment changes.
  it('from the game page to /play the title of the game goes, and comes back on the way back', async () => {
    mockUseLibraryGameDetail.mockReturnValue({ data: { gameTitle: 'Catan' }, isLoading: false });
    const view = renderWithIntl(<LibraryGameHeader />);
    expect(document.title).toBe('Catan · MeepleAI');

    (useSelectedLayoutSegment as Mock).mockReturnValue('play');
    mountMetadataTitle(PLAY);
    view.rerender(<LibraryGameHeader />);
    await waitFor(() => expect(document.title).toBe(PLAY));

    (useSelectedLayoutSegment as Mock).mockReturnValue(null);
    view.rerender(<LibraryGameHeader />);
    expect(document.title).toBe('Catan · MeepleAI');
  });
});

/**
 * What Next does on a client navigation: it mounts the `<title>` of the route's metadata (here the generic one of the
 * root layout) again once the metadata of the new route resolves, which can be after the effects of the page. React
 * puts a new `<title>` before the others (`head.insertBefore(title, head.querySelector('head > title'))`), and the tab
 * shows the first one.
 */
function mountMetadataTitle(text: string): void {
  const title = document.createElement('title');
  title.dataset.testMetadata = '';
  title.textContent = text;
  document.head.insertBefore(title, document.head.querySelector('title'));
}

describe('LibraryGameHeader — the title Next mounts after a client navigation (#5315)', () => {
  afterEach(() => {
    for (const title of document.head.querySelectorAll('title[data-test-metadata]')) title.remove();
  });

  // «Chiedi alle regole» from the game page: the tab said «MeepleAI - AI-Powered Board Game Rules Assistant».
  it('the chat of the game keeps its title over the <title> of the metadata mounted after it', async () => {
    (useSelectedLayoutSegment as Mock).mockReturnValue('agent');
    mockUseLibraryGameDetail.mockReturnValue({ data: { gameTitle: 'Catan' }, isLoading: false });
    renderWithIntl(<LibraryGameHeader />);
    expect(document.title).toBe('Ask the rules · Catan · MeepleAI');

    mountMetadataTitle('MeepleAI - AI-Powered Board Game Rules Assistant');

    await waitFor(() => expect(document.title).toBe('Ask the rules · Catan · MeepleAI'));
  });

  it('the game page keeps its title over the <title> of the metadata mounted after it', async () => {
    mockUseLibraryGameDetail.mockReturnValue({ data: { gameTitle: 'Catan' }, isLoading: false });
    renderWithIntl(<LibraryGameHeader />);

    mountMetadataTitle('MeepleAI - AI-Powered Board Game Rules Assistant');

    await waitFor(() => expect(document.title).toBe('Catan · MeepleAI'));
  });
});

describe('LibraryGameHeader — document.title 3-state machine', () => {
  it('renders null and sets the loading document.title while the query is pending', () => {
    mockUseLibraryGameDetail.mockReturnValue({ data: undefined, isLoading: true });

    const { container } = renderWithIntl(<LibraryGameHeader />);

    expect(container.firstChild).toBeNull();
    expect(document.title).toBe('Loading game — MeepleAI');
  });

  it('uses the game title in document.title once data resolves', () => {
    mockUseLibraryGameDetail.mockReturnValue({
      data: { gameTitle: 'Catan' },
      isLoading: false,
    });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Catan · MeepleAI');
  });

  it('falls back to the 404 document.title when the query resolves to null', () => {
    mockUseLibraryGameDetail.mockReturnValue({ data: null, isLoading: false });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Game not found — MeepleAI');
  });

  it('uses the catalog-fallback game title (F4.1 #1974) for document.title', () => {
    // F4.1 regression guard: when a user opens /library/[gameId] for a
    // SharedGame that is NOT in their personal library, `useLibraryGameDetail`
    // falls back to the shared-catalog payload (libraryEntryId === ''). The
    // browser tab title must still surface the catalog game name.
    mockUseLibraryGameDetail.mockReturnValue({
      data: {
        libraryEntryId: '', // catalog fallback sentinel
        gameId: 'shared-catan-uuid',
        gameTitle: 'Catan',
        userId: '',
        source: 'catalog',
      },
      isLoading: false,
    });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Catan · MeepleAI');
  });

  it('does NOT register a mini-nav config (#2158 visual-smoke follow-up)', () => {
    // The MiniNavSlot strip from the initial codemod was suppressed after
    // visual smoke showed it duplicated the tab nav the page owned then. The
    // page has no tabs since #5315; the layout still consumes no MiniNavSlot.
    mockUseLibraryGameDetail.mockReturnValue({
      data: { gameTitle: 'Catan' },
      isLoading: false,
    });

    renderWithIntl(<LibraryGameHeader />);

    expect(useMiniNavConfigMock).not.toHaveBeenCalled();
  });
});
