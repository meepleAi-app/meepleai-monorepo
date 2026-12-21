/**
 * @vitest-environment jsdom
 *
 * useInProgressLiveSession (#5464, tappa 4 di #5297): la lettura della barra della partita in corso e il gesto che la
 * rinnova. Una mutazione di una partita (avvia, pausa, riprendi, completa) deve invalidare la chiave: con i default
 * dell'app (`refetchOnMount: false`, 5 minuti di freschezza) la barra altrimenti direbbe «In corso» per una partita
 * già finita fino al giro successivo.
 */

import type { JSX, ReactNode } from 'react';

import { QueryClientProvider } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { libraryHomeKey } from '@/lib/library/library-home-cache';
import { getQueryClient, makeQueryClient } from '@/lib/queryClient';

import {
  inProgressLiveSessionKey,
  invalidateLiveSessionDependents,
  useInProgressLiveSession,
  useInvalidateInProgressLiveSession,
} from '../useInProgressLiveSession';

const getInProgress = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { liveSessions: { getInProgress } } }));

function setup() {
  const queryClient = makeQueryClient();
  const wrapper = ({ children }: { children: ReactNode }): JSX.Element => (
    <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
  );
  return { queryClient, wrapper };
}

beforeEach(() => {
  getInProgress.mockReset();
});

describe('inProgressLiveSessionKey', () => {
  it('è la chiave che le mutazioni invalidano', () => {
    expect(inProgressLiveSessionKey).toEqual(['live-sessions', 'in-progress']);
  });
});

describe('useInProgressLiveSession', () => {
  it('legge la partita dal client e la tiene sotto la chiave', async () => {
    const found = { id: 's1' };
    getInProgress.mockResolvedValue(found);
    const { queryClient, wrapper } = setup();

    const { result } = renderHook(() => useInProgressLiveSession(), { wrapper });

    await waitFor(() => expect(result.current.data).toBe(found));
    expect(queryClient.getQueryData(inProgressLiveSessionKey)).toBe(found);
  });

  it('nessuna partita è null, non un errore', async () => {
    getInProgress.mockResolvedValue(null);
    const { wrapper } = setup();

    const { result } = renderHook(() => useInProgressLiveSession(), { wrapper });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toBeNull();
  });

  it('i tempi: fresca 30 s, riletta ogni 60 s e al ritorno sulla finestra, un solo nuovo tentativo', async () => {
    getInProgress.mockResolvedValue(null);
    const { queryClient, wrapper } = setup();

    renderHook(() => useInProgressLiveSession(), { wrapper });
    await waitFor(() => expect(getInProgress).toHaveBeenCalled());

    const options = queryClient
      .getQueryCache()
      .find({ queryKey: inProgressLiveSessionKey })?.options;
    expect(options).toMatchObject({
      staleTime: 30_000,
      refetchInterval: 60_000,
      refetchOnWindowFocus: true,
      retry: 1,
    });
  });
});

// Le letture che dipendono dalle partite sono due: la barra e la home della libreria («in corso» e giorno dell'ultima
// partita di una carta). Un punto che ne invalidasse una sola lascerebbe la carta e la barra in disaccordo fino a due
// minuti: per questo le rinnova un gesto solo, e questi test chiedono **entrambe** (#5464).
describe('invalidateLiveSessionDependents', () => {
  function seed(queryClient: ReturnType<typeof makeQueryClient>) {
    queryClient.setQueryData(inProgressLiveSessionKey, null);
    queryClient.setQueryData(libraryHomeKey, { games: [] });
  }
  const isInvalidated = (queryClient: ReturnType<typeof makeQueryClient>, key: readonly string[]) =>
    queryClient.getQueryState(key)?.isInvalidated === true;

  it('invalida la barra e la home della libreria', () => {
    const queryClient = makeQueryClient();
    seed(queryClient);
    const invalidate = vi.spyOn(queryClient, 'invalidateQueries');

    invalidateLiveSessionDependents(queryClient);

    expect(invalidate).toHaveBeenCalledWith({ queryKey: inProgressLiveSessionKey });
    expect(invalidate).toHaveBeenCalledWith({ queryKey: libraryHomeKey });
    expect(isInvalidated(queryClient, inProgressLiveSessionKey)).toBe(true);
    expect(isInvalidated(queryClient, libraryHomeKey)).toBe(true);
  });

  it('senza un client usa quello del browser, lo stesso che monta QueryProvider', () => {
    const browser = getQueryClient();
    seed(browser);

    invalidateLiveSessionDependents();

    expect(isInvalidated(browser, inProgressLiveSessionKey)).toBe(true);
    expect(isInvalidated(browser, libraryHomeKey)).toBe(true);
  });

  it('non tocca le altre letture', () => {
    const queryClient = makeQueryClient();
    seed(queryClient);
    queryClient.setQueryData(['library', 'stats'], {});

    invalidateLiveSessionDependents(queryClient);

    expect(isInvalidated(queryClient, ['library', 'stats'])).toBe(false);
  });
});

describe('useInvalidateInProgressLiveSession', () => {
  it('invalida la barra e la home della libreria', () => {
    const { queryClient, wrapper } = setup();
    queryClient.setQueryData(inProgressLiveSessionKey, null);
    queryClient.setQueryData(libraryHomeKey, { games: [] });
    const invalidate = vi.spyOn(queryClient, 'invalidateQueries');

    const { result } = renderHook(() => useInvalidateInProgressLiveSession(), { wrapper });
    result.current();

    expect(invalidate).toHaveBeenCalledWith({ queryKey: inProgressLiveSessionKey });
    expect(invalidate).toHaveBeenCalledWith({ queryKey: libraryHomeKey });
    expect(queryClient.getQueryState(inProgressLiveSessionKey)?.isInvalidated).toBe(true);
    expect(queryClient.getQueryState(libraryHomeKey)?.isInvalidated).toBe(true);
  });

  it('è lo stesso gesto a ogni render: chi lo mette fra le dipendenze non rilegge per niente', () => {
    const { wrapper } = setup();

    const { result, rerender } = renderHook(() => useInvalidateInProgressLiveSession(), {
      wrapper,
    });
    const first = result.current;
    rerender();

    expect(result.current).toBe(first);
  });
});
