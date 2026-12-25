/**
 * Library toolkit session page — #4114: a sync failure is shown next to the content, it does not
 * replace the page. Before, any SSE error replaced the whole page with «Error · SSE connection
 * failed», though the session's data had loaded.
 */

import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { toast } from 'sonner';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { ForbiddenError, NotFoundError, ServerError } from '@/lib/api/core/errors';
import { ItalianIntl } from '@/test-utils/intl-wrapper';

import SessionPage from '../page';

const useSessionSyncMock = vi.hoisted(() => vi.fn());
const storeState = vi.hoisted(() => ({ current: {} as Record<string, unknown> }));

const routerPush = vi.hoisted(() => vi.fn());
const routeParams = vi.hoisted(() => ({ current: { gameId: 'game-1', sessionId: 'live-1' } }));
const scoreInputProps = vi.hoisted(() => ({ current: null as Record<string, unknown> | null }));
const currentUser = vi.hoisted(() => ({ current: null as { id: string } | null }));

vi.mock('next/navigation', () => ({
  useParams: () => routeParams.current,
  useRouter: () => ({ push: routerPush }),
}));
vi.mock('sonner', () => ({ toast: { error: vi.fn(), info: vi.fn(), success: vi.fn() } }));
vi.mock('@/hooks/queries/useCurrentUser', () => ({
  useCurrentUser: () => ({ data: currentUser.current }),
}));
vi.mock('@/lib/domain-hooks/useSessionSync', () => ({
  useSessionSync: (options: unknown) => useSessionSyncMock(options),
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

beforeEach(() => {
  routeParams.current = { gameId: 'game-1', sessionId: 'live-1' };
});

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

    render(<SessionPage />, { wrapper: ItalianIntl });

    expect(screen.getByTestId('session-header')).toHaveTextContent('ABC123');
    expect(screen.getByTestId('sync-unavailable-banner')).toHaveTextContent(
      'Aggiornamento in tempo reale non disponibile'
    );
    expect(screen.queryByText('SSE connection failed')).toBeNull();
  });

  it('shows no banner while the stream is fine', () => {
    useSessionSyncMock.mockReturnValue({ isConnected: true, error: null, scores: [] });

    render(<SessionPage />, { wrapper: ItalianIntl });

    expect(screen.getByTestId('session-header')).toBeInTheDocument();
    expect(screen.queryByTestId('sync-unavailable-banner')).toBeNull();
  });

  // #5351: the store's error is also the one a refused score, pause or end leaves behind. It replaced the page, and
  // the host lost the score sheet over one refused score. The action's own toast says it failed.
  it('keeps the page when an action fails: its toast says so', () => {
    useSessionSyncMock.mockReturnValue({ isConnected: false, error: null, scores: [] });
    storeState.current = store({ error: 'Dimension not enabled' });

    render(<SessionPage />, { wrapper: ItalianIntl });

    expect(screen.getByTestId('session-header')).toHaveTextContent('ABC123');
    expect(screen.queryByText('Dimension not enabled')).toBeNull();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('finalize goes back to the game without waiting for the stream', async () => {
    useSessionSyncMock.mockReturnValue({
      isConnected: false,
      error: new Error('SSE connection failed'),
      scores: [],
    });
    const completeSession = vi.fn().mockResolvedValue(undefined);
    storeState.current = store({ completeSession });

    render(<SessionPage />, { wrapper: ItalianIntl });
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

    render(<SessionPage />, { wrapper: ItalianIntl });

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

    render(<SessionPage />, { wrapper: ItalianIntl });

    expect(screen.getByRole('button', { name: 'Pause' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Finalize' })).toBeInTheDocument();
  });

  it('offers neither pause nor finalize to a participant who did not create the session', () => {
    useSessionSyncMock.mockReturnValue({ isConnected: true, error: null, scores: [] });
    currentUser.current = { id: 'user-other-player' };

    render(<SessionPage />, { wrapper: ItalianIntl });

    expect(screen.getByTestId('session-header')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Pause' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Finalize' })).toBeNull();
  });
});

/**
 * #5351: a session that did not load showed a toast and sent the user back to the game, who bounced without
 * knowing why. The page stays, and says why, in Italian, with the way back and a retry.
 */
describe('Library toolkit session page — a session that does not load (#5351)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    currentUser.current = { id: 'user-creator' };
    useSessionSyncMock.mockReturnValue({ isConnected: true, error: null, scores: [] });
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ ok: false }));
  });

  /** What the real store holds after a failed load: no session, its message, not loading. */
  function failedLoad(error: Error) {
    const loadSession = vi.fn().mockRejectedValue(error);
    storeState.current = store({ activeSession: null, loadSession, error: error.message });
    return loadSession;
  }

  it('a session that no longer exists: it stays here and says so, with the way back to the game', async () => {
    failedLoad(new NotFoundError({ message: 'LiveGameSession with id live-1 was not found' }));

    render(<SessionPage />, { wrapper: ItalianIntl });

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Non riesco ad aprire la partita');
    expect(alert).toHaveTextContent('Questa partita non esiste più.');
    expect(screen.getByRole('link', { name: 'Torna al gioco' })).toHaveAttribute(
      'href',
      '/library/game-1'
    );
    expect(routerPush).not.toHaveBeenCalled();
    expect(toast.error).not.toHaveBeenCalled();
    // The server's words are for the logs, not for the table.
    expect(screen.queryByText(/LiveGameSession/)).toBeNull();
  });

  it('a session the user is not part of: it says so', async () => {
    failedLoad(new ForbiddenError({ message: 'Forbidden' }));

    render(<SessionPage />, { wrapper: ItalianIntl });

    expect(await screen.findByRole('alert')).toHaveTextContent('Non fai parte di questa partita.');
    expect(screen.queryByRole('button', { name: 'Riprova' })).toBeNull();
    expect(routerPush).not.toHaveBeenCalled();
  });

  it('any other failure offers to try again, and trying again opens the game', async () => {
    const loadSession = vi
      .fn()
      .mockRejectedValueOnce(new ServerError({ message: 'Service Unavailable', statusCode: 503 }))
      .mockResolvedValueOnce(undefined);
    storeState.current = store({ activeSession: null, loadSession, error: 'Service Unavailable' });

    render(<SessionPage />, { wrapper: ItalianIntl });

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Controlla la connessione e riprova.'
    );
    // The second load brings the session, as the real store would.
    storeState.current = { ...storeState.current, activeSession: ACTIVE_SESSION, error: null };
    fireEvent.click(screen.getByRole('button', { name: 'Riprova' }));

    expect(await screen.findByTestId('session-header')).toHaveTextContent('ABC123');
    expect(loadSession).toHaveBeenCalledTimes(2);
    expect(screen.queryByRole('alert')).toBeNull();
  });

  // The page stays mounted when the route moves to another session: the first load may answer after the second.
  it('a load overtaken by another session does not speak for it', async () => {
    let rejectFirst!: (error: Error) => void;
    const loadSession = vi
      .fn()
      .mockReturnValueOnce(new Promise<void>((_, reject) => (rejectFirst = reject)))
      .mockResolvedValueOnce(undefined);
    storeState.current = store({ loadSession });

    const { rerender } = render(<SessionPage />, { wrapper: ItalianIntl });
    routeParams.current = { gameId: 'game-1', sessionId: 'live-2' };
    rerender(<SessionPage />);
    await waitFor(() => expect(loadSession).toHaveBeenLastCalledWith('live-2'));

    await act(async () => rejectFirst(new NotFoundError({ message: 'gone' })));

    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.getByTestId('session-header')).toBeInTheDocument();
  });

  // The game's name only picks the scoring template: without it the session is all there.
  it('the game name failing to arrive does not fail the session', async () => {
    const loadSession = vi.fn().mockResolvedValue(undefined);
    storeState.current = store({ loadSession });
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')));

    render(<SessionPage />, { wrapper: ItalianIntl });

    await waitFor(() => expect(fetch).toHaveBeenCalledTimes(1));
    await act(async () => {});
    expect(screen.getByTestId('session-header')).toBeInTheDocument();
    expect(screen.queryByRole('alert')).toBeNull();
    expect(routerPush).not.toHaveBeenCalled();
    expect(toast.error).not.toHaveBeenCalled();
  });
});

describe('Library toolkit session page — in Italian, on the tokens (#5351)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    currentUser.current = { id: 'user-creator' };
    storeState.current = store();
    useSessionSyncMock.mockReturnValue({ isConnected: true, error: null, scores: [] });
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ ok: false }));
  });

  function syncOptions(): Record<string, () => void> {
    return useSessionSyncMock.mock.calls.at(-1)![0] as Record<string, () => void>;
  }

  it('names the players and the scoring rules in Italian', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue({ ok: true, json: () => Promise.resolve({ title: 'Catan' }) })
    );

    render(<SessionPage />, { wrapper: ItalianIntl });

    expect(screen.getByRole('heading', { name: 'Giocatori' })).toBeInTheDocument();
    expect(await screen.findByText('Regole di punteggio')).toBeInTheDocument();
  });

  it('says in Italian what the stream reports', () => {
    render(<SessionPage />, { wrapper: ItalianIntl });

    act(() => syncOptions().onPaused());
    expect(toast.info).toHaveBeenLastCalledWith('Partita in pausa');
    act(() => syncOptions().onResumed());
    expect(toast.info).toHaveBeenLastCalledWith('Partita ripresa');
    act(() => syncOptions().onFinalized());
    expect(toast.success).toHaveBeenLastCalledWith('Partita conclusa');
  });

  it('says in Italian that a score was not saved, not with the server words', async () => {
    const recordScore = vi.fn().mockRejectedValue(new Error("Dimension 'score' is not enabled"));
    storeState.current = store({ recordScore });

    render(<SessionPage />, { wrapper: ItalianIntl });
    const onSubmit = scoreInputProps.current!.onSubmit as (data: unknown) => Promise<void>;
    await act(async () => {
      await onSubmit({ participantId: 'p1', roundNumber: 1, category: 'Uova', scoreValue: 3 });
    });

    expect(toast.error).toHaveBeenCalledWith('Punteggio non salvato, riprova');
  });

  it('says in Italian that pausing or ending failed', async () => {
    const pauseSession = vi.fn().mockRejectedValue(new Error('boom'));
    const completeSession = vi.fn().mockRejectedValue(new Error('boom'));
    storeState.current = store({ pauseSession, completeSession });

    render(<SessionPage />, { wrapper: ItalianIntl });
    fireEvent.click(screen.getByRole('button', { name: 'Pause' }));
    await waitFor(() =>
      expect(toast.error).toHaveBeenLastCalledWith('Pausa non riuscita, riprova')
    );
    fireEvent.click(screen.getByRole('button', { name: 'Finalize' }));
    await waitFor(() =>
      expect(toast.error).toHaveBeenLastCalledWith('Non riesco a chiudere la partita, riprova')
    );
    expect(routerPush).not.toHaveBeenCalled();
  });

  it('names its spinner while the session loads', () => {
    storeState.current = store({ activeSession: null, isLoading: true });

    render(<SessionPage />, { wrapper: ItalianIntl });

    expect(screen.getByRole('status', { name: 'Apro la partita…' })).toBeInTheDocument();
  });

  it('paints with the semantic tokens, not with fixed colours', () => {
    const source = readFileSync(resolve(__dirname, '..', 'page.tsx'), 'utf8');

    expect(source.match(/\b(?:bg|text|border)-(?:red|blue|green|yellow)-\d/g)).toBeNull();
  });
});
