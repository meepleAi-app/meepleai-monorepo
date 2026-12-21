/**
 * ToolkitHistoryPage — orchestrator smoke tests (Issue #3006, Task A9).
 *
 * Renders the real i18n catalog via `renderWithQuery` (EN messages, matching
 * the established `@/__tests__/utils/query-test-utils` pattern used across
 * the app) so assertions exercise the actual translation ids, not a
 * passthrough mock. `api.sessions.getHistory` and `useSharedGamesByIds` are mocked;
 * `next/navigation`'s `useRouter` is mocked to a `push` spy since the empty
 * state CTA navigates to `/toolkit`.
 */

import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, it, expect, vi, beforeEach } from 'vitest';

import { renderWithQuery } from '@/__tests__/utils/query-test-utils';

import ToolkitHistoryPage from '../client';

const mockGetHistory = vi.hoisted(() => vi.fn());
const pushSpy = vi.hoisted(() => vi.fn());

vi.mock('@/lib/api', () => ({
  api: {
    sessions: {
      getHistory: mockGetHistory,
    },
  },
}));

vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: pushSpy }),
}));

// #4187: i nomi dei giochi si leggono per id dal catalogo, non da una pagina della libreria
// (ne chiedeva 500, il server ne restituisce al massimo 100).
const CATALOG_TITLES: Record<string, string> = {
  'game-1': 'Wingspan',
  'game-2': 'Pandemic',
  'game-far': 'Brass: Birmingham',
};
const mockUseSharedGamesByIds = vi.hoisted(() => vi.fn());
vi.mock('@/hooks/queries/useSharedGames', () => ({
  useSharedGamesByIds: mockUseSharedGamesByIds,
}));

const SESSION_1 = {
  id: 'session-1',
  gameId: 'game-1',
  status: 'Completed',
  startedAt: '2026-07-10T14:30:00Z',
  completedAt: '2026-07-10T16:05:00Z',
  playerCount: 2,
  players: [
    { playerName: 'Alice', playerOrder: 0, color: null },
    { playerName: 'Bob', playerOrder: 1, color: null },
  ],
  winnerName: 'Alice',
  notes: 'Great game!',
  durationMinutes: 95,
  scoringType: null,
  scoreData: JSON.stringify({ Alice: 42, Bob: 30 }),
  turnOrderType: null,
};

const SESSION_2 = {
  id: 'session-2',
  gameId: 'game-2',
  status: 'Completed',
  startedAt: '2026-07-05T10:00:00Z',
  completedAt: '2026-07-05T11:00:00Z',
  playerCount: 2,
  players: [
    { playerName: 'Cara', playerOrder: 0, color: null },
    { playerName: 'Dan', playerOrder: 1, color: null },
  ],
  winnerName: null,
  notes: null,
  durationMinutes: 60,
  scoringType: null,
  scoreData: null,
  turnOrderType: null,
};

function mockHistoryResponse(sessions: unknown[]) {
  mockGetHistory.mockResolvedValue({
    sessions,
    total: sessions.length,
    page: 1,
    pageSize: 500,
  });
}

describe('ToolkitHistoryPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockUseSharedGamesByIds.mockImplementation((ids: readonly string[]) => ({
      gamesById: Object.fromEntries(
        ids.filter(id => CATALOG_TITLES[id]).map(id => [id, { id, title: CATALOG_TITLES[id] }])
      ),
      isLoading: false,
    }));
  });

  it('nomina il gioco di una sessione anche se non sta nella pagina di libreria (#4187)', async () => {
    mockHistoryResponse([{ ...SESSION_2, id: 'session-far', gameId: 'game-far' }]);
    renderWithQuery(<ToolkitHistoryPage />);

    expect(await screen.findByText('Brass: Birmingham')).toBeInTheDocument();
  });

  // #5315: una partita su un gioco privato arriva con `gameId: null`. Il catalogo non la conosce:
  // resta nell'elenco come «gioco sconosciuto», senza chiedere al catalogo un id che non c'è.
  it('mostra una partita su un gioco privato come gioco sconosciuto, senza chiederla al catalogo (#5315)', async () => {
    mockHistoryResponse([SESSION_1, { ...SESSION_2, id: 'session-private', gameId: null }]);
    renderWithQuery(<ToolkitHistoryPage />);

    await waitFor(() => {
      expect(screen.getAllByRole('row')).toHaveLength(3); // 1 header + 2 sessions
    });
    expect(screen.getByText('Wingspan')).toBeInTheDocument();
    expect(screen.getByText('Unknown game')).toBeInTheDocument();
    const askedIds = mockUseSharedGamesByIds.mock.calls.map(([ids]) => ids);
    expect(askedIds).toContainEqual(['game-1']);
    for (const ids of askedIds) expect(ids).not.toContain(null);
  });

  // Il filtro per gioco seleziona per id: una partita senza gioco del catalogo non ne ha uno.
  it('non offre nel filtro dei giochi una voce per la partita senza gioco del catalogo (#5315)', async () => {
    const user = userEvent.setup();
    mockHistoryResponse([SESSION_1, { ...SESSION_2, id: 'session-private', gameId: null }]);
    renderWithQuery(<ToolkitHistoryPage />);

    await screen.findByText('Wingspan');
    await user.click(screen.getByRole('button', { name: 'Games' }));

    expect(await screen.findByRole('checkbox', { name: 'Wingspan' })).toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: 'Unknown game' })).not.toBeInTheDocument();
  });

  it('renders the localized page title', async () => {
    mockHistoryResponse([SESSION_1, SESSION_2]);
    renderWithQuery(<ToolkitHistoryPage />);

    expect(await screen.findByRole('heading', { name: 'Session history' })).toBeInTheDocument();
  });

  it('names the breadcrumb landmark distinctly from the page label', async () => {
    mockHistoryResponse([SESSION_1, SESSION_2]);
    renderWithQuery(<ToolkitHistoryPage />);

    await screen.findByRole('heading', { name: 'Session history' });

    expect(screen.getByRole('navigation', { name: 'Breadcrumb' })).toBeInTheDocument();
  });

  it('renders a table row for each fetched session', async () => {
    mockHistoryResponse([SESSION_1, SESSION_2]);
    renderWithQuery(<ToolkitHistoryPage />);

    await waitFor(() => {
      expect(screen.getAllByRole('row')).toHaveLength(3); // 1 header + 2 sessions
    });
    expect(screen.getByText('Wingspan')).toBeInTheDocument();
    expect(screen.getByText('Pandemic')).toBeInTheDocument();
  });

  it('shows the empty state when there are no sessions', async () => {
    mockHistoryResponse([]);
    renderWithQuery(<ToolkitHistoryPage />);

    expect(await screen.findByText('No sessions yet')).toBeInTheDocument();
  });

  it('shows the error state and retries when the query rejects', async () => {
    mockGetHistory.mockRejectedValue(new Error('network down'));
    renderWithQuery(<ToolkitHistoryPage />);

    expect(await screen.findByRole('alert')).toHaveTextContent('Unable to load history');
    expect(screen.getByRole('button', { name: 'Retry' })).toBeInTheDocument();
  });
});
