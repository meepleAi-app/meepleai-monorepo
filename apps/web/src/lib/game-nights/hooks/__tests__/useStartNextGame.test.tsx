/**
 * @vitest-environment jsdom
 *
 * useStartNextGame unit tests — #2633 WS1 DEC-10.
 */

import { type ReactNode } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach } from 'vitest';

import { inProgressLiveSessionKey } from '@/hooks/queries/useInProgressLiveSession';
import { libraryHomeKey } from '@/lib/library/library-home-cache';
import { ConflictError, createApiError, NotFoundError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';

import {
  isKbNotReadyError,
  isMaxLiveBlockedError,
  KB_NOT_READY,
  MAX_LIVE_SESSIONS_EXCEEDED,
  useStartNextGame,
} from '../useStartNextGame';

const startNextGameMock = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({
  api: { gameNights: { startNextGame: startNextGameMock } },
}));

const GN_ID = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';

function createWrapper(queryClient: QueryClient = makeQueryClient()) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
  };
}

describe('isMaxLiveBlockedError', () => {
  it('is true only for a ConflictError carrying the MAX_LIVE code', () => {
    expect(
      isMaxLiveBlockedError(new ConflictError({ message: 'x', code: MAX_LIVE_SESSIONS_EXCEEDED }))
    ).toBe(true);
    expect(isMaxLiveBlockedError(new ConflictError({ message: 'x', code: 'other' }))).toBe(false);
    expect(isMaxLiveBlockedError(new ConflictError({ message: 'x' }))).toBe(false);
    expect(isMaxLiveBlockedError(new NotFoundError({ message: 'x' }))).toBe(false);
    expect(isMaxLiveBlockedError(new Error('x'))).toBe(false);
  });
});

describe('isKbNotReadyError (#4729)', () => {
  it('is true for the 422 the server sends when the game has no ready rulebook, as the HTTP client builds it', async () => {
    // The real path: a 422 whose body carries `error: "kb_not_ready"` goes through createApiError.
    const response = new Response(
      JSON.stringify({ error: KB_NOT_READY, message: 'KB not ready' }),
      {
        status: 422,
        headers: { 'Content-Type': 'application/json' },
      }
    );

    const error = await createApiError('/api/v1/game-nights/x/sessions', response);

    expect(isKbNotReadyError(error)).toBe(true);
    expect(isMaxLiveBlockedError(error)).toBe(false);
  });

  it('is false for another 422, for the max-live 409, and for anything that is not an API error', async () => {
    const otherValidation = await createApiError(
      '/x',
      new Response(JSON.stringify({ error: 'validation_failed' }), { status: 422 })
    );

    expect(isKbNotReadyError(otherValidation)).toBe(false);
    expect(
      isKbNotReadyError(new ConflictError({ message: 'x', code: MAX_LIVE_SESSIONS_EXCEEDED }))
    ).toBe(false);
    expect(isKbNotReadyError(new Error(KB_NOT_READY))).toBe(false);
    expect(isKbNotReadyError(null)).toBe(false);
  });
});

describe('useStartNextGame', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('delegates to api.gameNights.startNextGame with the game id + title', async () => {
    startNextGameMock.mockResolvedValue({
      sessionId: 's1',
      gameNightSessionId: 'gns1',
      sessionCode: 'ABC',
      playOrder: 2,
    });

    const { result } = renderHook(() => useStartNextGame(GN_ID), { wrapper: createWrapper() });
    result.current.mutate({ gameId: 'g1', gameTitle: 'Catan' });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(startNextGameMock).toHaveBeenCalledWith(GN_ID, 'g1', 'Catan');
  });

  // #4780 PR 4
  it('passes on the guests the organizer chose to seat', async () => {
    startNextGameMock.mockResolvedValue({
      sessionId: 's1',
      gameNightSessionId: 'gns1',
      sessionCode: 'ABC',
      playOrder: 2,
    });

    const { result } = renderHook(() => useStartNextGame(GN_ID), { wrapper: createWrapper() });
    result.current.mutate({ gameId: 'g1', gameTitle: 'Catan', guestInvitationIds: ['inv1'] });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(startNextGameMock).toHaveBeenCalledWith(GN_ID, 'g1', 'Catan', ['inv1']);
  });

  it('surfaces the ConflictError so the view can discriminate the max-live 409', async () => {
    startNextGameMock.mockRejectedValue(
      new ConflictError({ message: 'blocked', code: MAX_LIVE_SESSIONS_EXCEEDED })
    );

    const { result } = renderHook(() => useStartNextGame(GN_ID), { wrapper: createWrapper() });
    result.current.mutate({ gameId: 'g1', gameTitle: 'Catan' });

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(isMaxLiveBlockedError(result.current.error)).toBe(true);
  });
});

describe('useStartNextGame — la barra della partita in corso (#5464)', () => {
  // La partita avviata da una serata è anche una LiveGameSession: la barra in cima a ogni pagina la legge dal server.
  // Con i default dell'app (`makeQueryClient`: cinque minuti di freschezza, niente rilettura al montaggio) non la
  // vedrebbe fino alla lettura successiva, se chi avvia non lo dicesse. Lo stesso vale per la carta della home della
  // libreria («in corso», e la partita giocata di recente).
  const result = { sessionId: 's1', gameNightSessionId: 'gns1', sessionCode: 'ABC', playOrder: 1 };

  function seededClient(): QueryClient {
    const queryClient = makeQueryClient();
    queryClient.setQueryData(inProgressLiveSessionKey, null);
    queryClient.setQueryData(libraryHomeKey, { games: [] });
    return queryClient;
  }

  beforeEach(() => vi.clearAllMocks());

  it('invalida la lettura della barra e la home della libreria quando la partita è partita', async () => {
    startNextGameMock.mockResolvedValue(result);
    const queryClient = seededClient();
    const { result: hook } = renderHook(() => useStartNextGame(GN_ID), {
      wrapper: createWrapper(queryClient),
    });

    hook.current.mutate({ gameId: 'g1', gameTitle: 'Catan' });

    await waitFor(() => expect(hook.current.isSuccess).toBe(true));
    expect(queryClient.getQueryState(inProgressLiveSessionKey)?.isInvalidated).toBe(true);
    expect(queryClient.getQueryState(libraryHomeKey)?.isInvalidated).toBe(true);
  });

  it('non la tocca se il server rifiuta (409 max-live): nessuna partita è partita', async () => {
    startNextGameMock.mockRejectedValue(
      new ConflictError({ message: 'blocked', code: MAX_LIVE_SESSIONS_EXCEEDED })
    );
    const queryClient = seededClient();
    const { result: hook } = renderHook(() => useStartNextGame(GN_ID), {
      wrapper: createWrapper(queryClient),
    });

    hook.current.mutate({ gameId: 'g1', gameTitle: 'Catan' });

    await waitFor(() => expect(hook.current.isError).toBe(true));
    expect(queryClient.getQueryState(inProgressLiveSessionKey)?.isInvalidated).toBe(false);
    expect(queryClient.getQueryState(libraryHomeKey)?.isInvalidated).toBe(false);
  });

  it("l'invalidazione non toglie la richiamata del chiamante (GamePickerDialog)", async () => {
    startNextGameMock.mockResolvedValue(result);
    const onSuccess = vi.fn();
    const queryClient = seededClient();
    const { result: hook } = renderHook(() => useStartNextGame(GN_ID, { onSuccess }), {
      wrapper: createWrapper(queryClient),
    });

    hook.current.mutate({ gameId: 'g1', gameTitle: 'Catan' });

    await waitFor(() => expect(onSuccess).toHaveBeenCalledWith(result));
    expect(queryClient.getQueryState(inProgressLiveSessionKey)?.isInvalidated).toBe(true);
    expect(queryClient.getQueryState(libraryHomeKey)?.isInvalidated).toBe(true);
  });
});
