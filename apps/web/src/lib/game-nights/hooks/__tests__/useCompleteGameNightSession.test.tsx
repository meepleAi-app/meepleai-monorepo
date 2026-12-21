/**
 * @vitest-environment jsdom
 *
 * useCompleteGameNightSession unit tests — #2634 C4.
 */

import { type ReactNode } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach } from 'vitest';

import { inProgressLiveSessionKey } from '@/hooks/queries/useInProgressLiveSession';
import { libraryHomeKey } from '@/lib/library/library-home-cache';
import { ConflictError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';

import { useCompleteGameNightSession } from '../useCompleteGameNightSession';

const completeSessionMock = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api/clients/gameNightSessionClient', () => ({
  gameNightSessionClient: { completeSession: completeSessionMock },
}));

const GN = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';

function wrapper(qc: QueryClient = makeQueryClient()) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return <QueryClientProvider client={qc}>{children}</QueryClientProvider>;
  };
}

describe('useCompleteGameNightSession', () => {
  beforeEach(() => vi.clearAllMocks());

  it('completes with the winner participant id', async () => {
    completeSessionMock.mockResolvedValue(undefined);
    const { result } = renderHook(() => useCompleteGameNightSession(GN), { wrapper: wrapper() });

    result.current.mutate({ winnerId: 'participant-1' });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(completeSessionMock).toHaveBeenCalledWith(GN, 'participant-1');
  });

  it('completes with no winner (undefined)', async () => {
    completeSessionMock.mockResolvedValue(undefined);
    const { result } = renderHook(() => useCompleteGameNightSession(GN), { wrapper: wrapper() });

    result.current.mutate({});

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(completeSessionMock).toHaveBeenCalledWith(GN, undefined);
  });

  it('surfaces the error so the view can discriminate 409 vs 403', async () => {
    completeSessionMock.mockRejectedValue(new ConflictError({ message: 'no live session' }));
    const { result } = renderHook(() => useCompleteGameNightSession(GN), { wrapper: wrapper() });

    result.current.mutate({});

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(result.current.error).toBeInstanceOf(ConflictError);
  });
});

describe('useCompleteGameNightSession — la barra della partita in corso (#5464)', () => {
  // La partita completata non è più «in corso»: la barra in cima a ogni pagina la legge dal server e, con i default
  // dell'app (`makeQueryClient`), direbbe «In corso» fino alla lettura successiva se chi completa non lo dicesse. Lo
  // stesso vale per la carta della home della libreria: «in corso» e giorno dell'ultima partita.
  function seededClient(): QueryClient {
    const qc = makeQueryClient();
    qc.setQueryData(inProgressLiveSessionKey, null);
    qc.setQueryData(libraryHomeKey, { games: [] });
    return qc;
  }

  beforeEach(() => vi.clearAllMocks());

  it('invalida la lettura della barra e la home della libreria quando la partita è completata', async () => {
    completeSessionMock.mockResolvedValue(undefined);
    const qc = seededClient();
    const { result } = renderHook(() => useCompleteGameNightSession(GN), { wrapper: wrapper(qc) });

    result.current.mutate({ winnerId: 'participant-1' });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(qc.getQueryState(inProgressLiveSessionKey)?.isInvalidated).toBe(true);
    expect(qc.getQueryState(libraryHomeKey)?.isInvalidated).toBe(true);
  });

  it('non la tocca se il server rifiuta: la partita è ancora in corso', async () => {
    completeSessionMock.mockRejectedValue(new ConflictError({ message: 'no live session' }));
    const qc = seededClient();
    const { result } = renderHook(() => useCompleteGameNightSession(GN), { wrapper: wrapper(qc) });

    result.current.mutate({});

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(qc.getQueryState(inProgressLiveSessionKey)?.isInvalidated).toBe(false);
    expect(qc.getQueryState(libraryHomeKey)?.isInvalidated).toBe(false);
  });
});
