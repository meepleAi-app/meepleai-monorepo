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

import { useParams, useSelectedLayoutSegment } from 'next/navigation';
import { describe, it, expect, vi, beforeEach, type Mock } from 'vitest';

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
  it.each(['kb', 'toolkit'])(
    'the page /%s shows the game from a catalog answer the library could not confirm: the title names it',
    segment => {
      (useSelectedLayoutSegment as Mock).mockReturnValue(segment);
      mockUseLibraryGameDetail.mockReturnValue({
        data: { libraryEntryId: '', gameTitle: 'Catan', source: 'catalog-unverified' },
        isLoading: false,
        isError: false,
      });

      renderWithIntl(<LibraryGameHeader />);

      expect(document.title).toBe('Catan · MeepleAI');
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

    expect(document.title).toBe('Catan · MeepleAI');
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

  it('the other pages under the game keep the title of the game', () => {
    (useSelectedLayoutSegment as Mock).mockReturnValue('kb');
    mockUseLibraryGameDetail.mockReturnValue({ data: { gameTitle: 'Catan' }, isLoading: false });

    renderWithIntl(<LibraryGameHeader />);

    expect(document.title).toBe('Catan · MeepleAI');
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
