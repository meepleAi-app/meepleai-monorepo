/**
 * Library toolkit session page — #4114: a sync failure is shown next to the content, it does not
 * replace the page. Before, any SSE error replaced the whole page with «Error · SSE connection
 * failed», though the session's data had loaded.
 */

import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import SessionPage from '../page';

const useSessionSyncMock = vi.hoisted(() => vi.fn());
const storeState = vi.hoisted(() => ({ current: {} as Record<string, unknown> }));

const routerPush = vi.hoisted(() => vi.fn());
const scoreInputProps = vi.hoisted(() => ({ current: null as Record<string, unknown> | null }));
const currentUser = vi.hoisted(() => ({ current: null as { id: string } | null }));

vi.mock('next/navigation', () => ({
  useParams: () => ({ gameId: 'game-1', sessionId: 'live-1' }),
  useRouter: () => ({ push: routerPush }),
}));
vi.mock('sonner', () => ({ toast: { error: vi.fn(), info: vi.fn(), success: vi.fn() } }));
vi.mock('@/hooks/queries/useCurrentUser', () => ({
  useCurrentUser: () => ({ data: currentUser.current }),
}));
vi.mock('@/lib/domain-hooks/useSessionSync', () => ({
  useSessionSync: () => useSessionSyncMock(),
}));
vi.mock('@/lib/stores/session-store', () => ({ useSessionStore: () => storeState.current }));
vi.mock('@/components/session', () => ({
  // Like the real SessionHeader, a command shows only with its handler.
  SessionHeader: ({
    session,
    onPause,
    onFinalize,
  }: {
    session: { sessionCode: string };
    onPause?: () => void;
    onFinalize?: () => void;
  }) => (
    <div data-testid="session-header">
      {session.sessionCode}
      {onPause && (
        <button type="button" onClick={onPause}>
          Pause
        </button>
      )}
      {onFinalize && (
        <button type="button" onClick={onFinalize}>
          Finalize
        </button>
      )}
    </div>
  ),
  MeepleParticipantCard: () => null,
  ScoreInput: (props: Record<string, unknown>) => {
    scoreInputProps.current = props;
    return null;
  },
  Scoreboard: () => null,
}));

const ACTIVE_SESSION = {
  id: 'live-1',
  sessionCode: 'ABC123',
  gameId: 'game-1',
  gameName: 'Azul',
  status: 'InProgress',
  createdByUserId: 'user-creator',
  createdAt: '2026-10-14T10:00:00Z',
  startedAt: '2026-10-14T10:00:00Z',
  players: [],
  // What the «Chi gioca?» sheet sends: the dimensions of the game's toolkit, or «Punti».
  scoringConfig: { enabledDimensions: ['Uccelli', 'Uova'], dimensionUnits: {} },
};

function store(overrides: Record<string, unknown> = {}) {
  return {
    activeSession: ACTIVE_SESSION,
    scores: [],
    loadSession: vi.fn().mockResolvedValue(undefined),
    recordScore: vi.fn(),
    pauseSession: vi.fn(),
    resumeSession: vi.fn(),
    completeSession: vi.fn(),
    handleScoreUpdate: vi.fn(),
    isLoading: false,
    error: null,
    ...overrides,
  };
}

describe('Library toolkit session page — #4114', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    currentUser.current = { id: 'user-creator' };
    storeState.current = store();
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ ok: false }));
  });

  it('keeps the session content and shows the sync banner when the stream fails', () => {
    useSessionSyncMock.mockReturnValue({
      isConnected: false,
      error: new Error('SSE connection failed'),
      scores: [],
    });

    render(<SessionPage />);

    expect(screen.getByTestId('session-header')).toHaveTextContent('ABC123');
    expect(screen.getByTestId('sync-unavailable-banner')).toBeInTheDocument();
    expect(screen.queryByText('SSE connection failed')).toBeNull();
  });

  it('shows no banner while the stream is fine', () => {
    useSessionSyncMock.mockReturnValue({ isConnected: true, error: null, scores: [] });

    render(<SessionPage />);

    expect(screen.getByTestId('session-header')).toBeInTheDocument();
    expect(screen.queryByTestId('sync-unavailable-banner')).toBeNull();
  });

  it('still replaces the page when the session itself fails', () => {
    useSessionSyncMock.mockReturnValue({ isConnected: false, error: null, scores: [] });
    storeState.current = store({ error: 'Session not found' });

    render(<SessionPage />);

    expect(screen.getByText('Session not found')).toBeInTheDocument();
    expect(screen.queryByTestId('session-header')).toBeNull();
  });

  it('finalize goes back to the game without waiting for the stream', async () => {
    useSessionSyncMock.mockReturnValue({
      isConnected: false,
      error: new Error('SSE connection failed'),
      scores: [],
    });
    const completeSession = vi.fn().mockResolvedValue(undefined);
    storeState.current = store({ completeSession });

    render(<SessionPage />);
    fireEvent.click(screen.getByRole('button', { name: 'Finalize' }));

    await waitFor(() => expect(routerPush).toHaveBeenCalledWith('/library/game-1'));
    expect(completeSession).toHaveBeenCalledTimes(1);
  });

  // #4763: the server lets only the creator pause or end the game. Offering them to anyone else
  // would earn a 403, whose store error replaces this whole page.
  // #5315: the server records a score only on a dimension of the session's scoring config
  // (LiveGameSession.RecordScore). The page took its categories from a template found by the game's name, or from the
  // scores already there, and sent «score» without one: every score of a game started by the sheet was refused.
  it('scores on the dimensions of the game, one of them always chosen', async () => {
    useSessionSyncMock.mockReturnValue({ isConnected: true, error: null, scores: [] });
    const recordScore = vi.fn().mockResolvedValue(undefined);
    storeState.current = store({ recordScore });

    render(<SessionPage />);

    expect(scoreInputProps.current).toMatchObject({
      categories: ['Uccelli', 'Uova'],
      requireCategory: true,
    });
    const onSubmit = scoreInputProps.current!.onSubmit as (data: unknown) => Promise<void>;
    await act(async () => {
      await onSubmit({ participantId: 'p1', roundNumber: 2, category: 'Uova', scoreValue: 3 });
    });
    expect(recordScore).toHaveBeenCalledWith({
      playerId: 'p1',
      round: 2,
      dimension: 'Uova',
      value: 3,
    });
  });

  it('offers pause and finalize to the creator', () => {
    useSessionSyncMock.mockReturnValue({ isConnected: true, error: null, scores: [] });

    render(<SessionPage />);

    expect(screen.getByRole('button', { name: 'Pause' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Finalize' })).toBeInTheDocument();
  });

  it('offers neither pause nor finalize to a participant who did not create the session', () => {
    useSessionSyncMock.mockReturnValue({ isConnected: true, error: null, scores: [] });
    currentUser.current = { id: 'user-other-player' };

    render(<SessionPage />);

    expect(screen.getByTestId('session-header')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Pause' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Finalize' })).toBeNull();
  });
});
