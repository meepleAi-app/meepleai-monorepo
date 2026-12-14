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
import { useEffect } from 'react';

import { useParams, useSelectedLayoutSegments } from 'next/navigation';
import { describe, it, expect, vi, beforeEach, afterEach, type Mock } from 'vitest';

import { renderWithIntl } from '../../../../../__tests__/fixtures/common-fixtures';

import { LibraryGameHeader } from '../layout';

// ── Mocks ────────────────────────────────────────────────────────────────────

vi.mock('next/navigation', () => ({
  useParams: vi.fn(),
  useSelectedLayoutSegments: vi.fn(),
}));

/** The segments below the layout, as Next gives them: none on the game page, `['play', '<id>']` on a campaign. */
function setSegments(...segments: string[]): void {
  (useSelectedLayoutSegments as Mock).mockReturnValue(segments);
}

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
  setSegments();
});

describe('LibraryGameHeader — #5315', () => {
  it('a read that failed is not «not found»: the title says the game did not load', () => {
    mockUseLibraryGameDetail.mockReturnValue({ data: undefined, isLoading: false, isError: true });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Game failed to load — MeepleAI');
  });

  it('the chat of the game (`/agent`) has its own title, not the one of the game page', () => {
    setSegments('agent');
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
    setSegments('agent');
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
    ['toolkit/session-1', 'Scoresheet · Catan · MeepleAI'],
  ])(
    'the page /%s shows the game from a catalog answer the library could not confirm: the title names it',
    (place, title) => {
      setSegments(...place.split('/'));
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
    setSegments('kb');
    mockUseLibraryGameDetail.mockReturnValue({
      data: { libraryEntryId: 'entry-1', gameTitle: 'Catan', source: 'library' },
      isLoading: false,
      isError: true,
    });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Knowledge Base · Catan · MeepleAI');
  });

  it('under the other pages the first read in progress says the game is loading', () => {
    setSegments('kb');
    mockUseLibraryGameDetail.mockReturnValue({ data: undefined, isLoading: true, isError: false });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Loading game — MeepleAI');
  });

  it('under the other pages a failed read with no answer still says the game did not load', () => {
    setSegments('kb');
    mockUseLibraryGameDetail.mockReturnValue({ data: undefined, isLoading: false, isError: true });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Game failed to load — MeepleAI');
  });

  // Next's route announcer says the title of the page it arrives on, and nothing when the title is the same as the
  // page it left: from the game page to its documents and back, a screen reader heard nothing. The pages under the game
  // that the game page opens say which page of the game they are, as the chat does.
  it.each([
    ['kb', 'Knowledge Base · Catan · MeepleAI'],
    ['toolkit/session-1', 'Scoresheet · Catan · MeepleAI'],
  ])('the page /%s says which page of the game it is', (place, title) => {
    setSegments(...place.split('/'));
    mockUseLibraryGameDetail.mockReturnValue({ data: { gameTitle: 'Catan' }, isLoading: false });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe(title);
  });
});

/**
 * The libro-game pages (`/play` and below) have titles of their own in their metadata. On a client navigation
 * (`router.push`, the way the app reaches them) Next mounts that `<title>` in a later commit than the navigation's, and
 * its route announcer reads `document.title` in the navigation's: from the game page to `/play` a screen reader heard
 * nothing, or the generic title of the app (browser, revisione di F57). The layout is mounted already and renders again
 * in that commit: it claims the page's own title, the same text, and the announcer reads it.
 */
describe('LibraryGameHeader — the libro-game pages (#5315)', () => {
  const CAMPAIGN_ID = '9f0c2c55-6a4e-4a43-9d8e-1f3f7a7c0b11';
  const PLAY = 'Riprendi campagna · Libro game';
  const CAMPAIGN = 'Campagna libro game';
  const GENERIC = 'MeepleAI - AI-Powered Board Game Rules Assistant';

  afterEach(() => {
    for (const title of document.head.querySelectorAll('title[data-test-metadata]')) title.remove();
  });

  it.each([
    [['play'], PLAY],
    [['play', CAMPAIGN_ID], CAMPAIGN],
    [['play', CAMPAIGN_ID, 'translate'], 'Traduci pagina libro game'],
    [['play', CAMPAIGN_ID, 'encounter'], 'Encounter Book | MeepleAI'],
  ])(
    'under /%s the layout claims the page’s own title, before Next mounts it',
    (segments, title) => {
      setSegments(...segments);
      mockUseLibraryGameDetail.mockReturnValue({ data: { gameTitle: 'Catan' }, isLoading: false });
      mountMetadataTitle(GENERIC);

      renderWithIntl(<LibraryGameHeader />);

      expect(document.title).toBe(title);
    }
  );

  it.each([
    ['the game being read', { data: undefined, isLoading: true, isError: false }],
    ['the read failed', { data: undefined, isLoading: false, isError: true }],
    ['the game not found', { data: null, isLoading: false, isError: false }],
  ])('the title of a libro-game page does not wait for the game (%s)', (_label, read) => {
    setSegments('play');
    mockUseLibraryGameDetail.mockReturnValue(read);

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe(PLAY);
  });

  /** Next's route announcer: it reads `document.title` in an effect on the route tree, after the effects of the page. */
  function Announcer({ route, reads }: { readonly route: string; readonly reads: string[] }) {
    useEffect(() => {
      reads.push(document.title);
    }, [route, reads]);
    return null;
  }

  function WithAnnouncer({ route, reads }: { readonly route: string; readonly reads: string[] }) {
    return (
      <>
        <LibraryGameHeader />
        <Announcer route={route} reads={reads} />
      </>
    );
  }

  it('the route announcer reads the page’s title in the commit of a client navigation, the game’s on the way back', () => {
    const reads: string[] = [];
    mockUseLibraryGameDetail.mockReturnValue({ data: { gameTitle: 'Catan' }, isLoading: false });
    // The root layout's title, the only one Next has in the document in the commit of a navigation.
    mountMetadataTitle(GENERIC);
    setSegments();
    const view = renderWithIntl(<WithAnnouncer route="game" reads={reads} />);

    setSegments('play');
    view.rerender(<WithAnnouncer route="play" reads={reads} />);
    // Next mounts the page's own `<title>` in a later commit: the announcer has read already.
    mountMetadataTitle(PLAY);

    setSegments('play', CAMPAIGN_ID);
    view.rerender(<WithAnnouncer route="campaign" reads={reads} />);
    mountMetadataTitle(CAMPAIGN);

    setSegments();
    view.rerender(<WithAnnouncer route="game" reads={reads} />);

    expect(reads).toEqual(['Catan · MeepleAI', PLAY, CAMPAIGN, 'Catan · MeepleAI']);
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
    setSegments('agent');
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
