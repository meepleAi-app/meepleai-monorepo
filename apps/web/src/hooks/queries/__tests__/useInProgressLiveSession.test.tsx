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

import { makeQueryClient } from '@/lib/queryClient';

import {
  inProgressLiveSessionKey,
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

describe('useInvalidateInProgressLiveSession', () => {
  it('invalida la chiave della barra', () => {
    const { queryClient, wrapper } = setup();
    const invalidate = vi.spyOn(queryClient, 'invalidateQueries');

    const { result } = renderHook(() => useInvalidateInProgressLiveSession(), { wrapper });
    result.current();

    expect(invalidate).toHaveBeenCalledWith({ queryKey: inProgressLiveSessionKey });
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
