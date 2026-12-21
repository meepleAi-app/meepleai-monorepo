/**
 * @vitest-environment jsdom
 *
 * useGamePlaySummary — la partita in corso e l'ultima completata di un gioco, per la pagina del gioco (#5315).
 */

import { type ReactNode } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { NotFoundError } from '@/lib/api/core/errors';
import type { GamePlaySummaryDto } from '@/lib/api/schemas/live-sessions.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import { useGamePlaySummary, type GamePlaySummaryGame } from '../useGamePlaySummary';

vi.mock('@/lib/api', () => ({
  api: { liveSessions: { getGamePlaySummary: vi.fn() } },
}));

const CATALOG: GamePlaySummaryGame = {
  kind: 'catalog',
  id: '22222222-2222-4222-8222-222222222222',
};
const PRIVATE: GamePlaySummaryGame = {
  kind: 'private',
  id: '33333333-3333-4333-8333-333333333333',
};

const SUMMARY: GamePlaySummaryDto = {
  active: {
    id: '11111111-1111-4111-8111-111111111111',
    status: 'InProgress',
    startedAt: '2026-12-10T18:00:00Z',
    playerCount: 3,
  },
  lastCompleted: null,
};

async function getGamePlaySummary(): Promise<Mock> {
  const { api } = await import('@/lib/api');
  return api.liveSessions.getGamePlaySummary as Mock;
}

function wrapperFor(queryClient: QueryClient) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
  };
}

function renderSummary(
  game: GamePlaySummaryGame | null,
  queryClient: QueryClient = makeQueryClient()
) {
  return renderHook(() => useGamePlaySummary(game), { wrapper: wrapperFor(queryClient) });
}

beforeEach(() => {
  vi.clearAllMocks();
});

describe('useGamePlaySummary (#5315)', () => {
  it('reads a catalog game by gameId', async () => {
    const summary = await getGamePlaySummary();
    summary.mockResolvedValue(SUMMARY);

    const { result } = renderSummary(CATALOG);

    await waitFor(() => expect(result.current.data).toEqual(SUMMARY));
    expect(summary).toHaveBeenCalledWith({ gameId: CATALOG.id });
  });

  it('reads a private game by privateGameId', async () => {
    const summary = await getGamePlaySummary();
    summary.mockResolvedValue({ active: null, lastCompleted: null });

    const { result } = renderSummary(PRIVATE);

    await waitFor(() => expect(result.current.data).toEqual({ active: null, lastCompleted: null }));
    expect(summary).toHaveBeenCalledWith({ privateGameId: PRIVATE.id });
  });

  it('reads nothing without a game', async () => {
    const summary = await getGamePlaySummary();

    const { result } = renderSummary(null);

    expect(result.current.isLoading).toBe(false);
    expect(summary).not.toHaveBeenCalled();
  });

  it('a 404 (another user’s private game) is an error, and is not asked again', async () => {
    const summary = await getGamePlaySummary();
    summary.mockRejectedValue(
      new NotFoundError({ message: 'HTTP 404', endpoint: '/api/v1/live-sessions/game-summary' })
    );

    const { result } = renderSummary(PRIVATE);

    expect(result.current.isError).toBe(false);
    await waitFor(() => expect(result.current.isError).toBe(true));
    // The production client retries a failed query once, 1 s later.
    await new Promise(resolve => setTimeout(resolve, 1200));
    expect(summary).toHaveBeenCalledTimes(1);
  });

  it('a failure that is not a 404 is asked once more before it is an error', async () => {
    const summary = await getGamePlaySummary();
    summary.mockRejectedValue(new Error('HTTP 500'));

    const { result } = renderSummary(CATALOG);

    expect(result.current.isError).toBe(false);
    await waitFor(() => expect(result.current.isError).toBe(true), { timeout: 3000 });
    // The first read and one retry, 1 s later: a fault that passes does not hide «Partita in corso».
    expect(summary).toHaveBeenCalledTimes(2);
  });

  it('reads again when the page is opened again: a game finished meanwhile is no longer «in corso»', async () => {
    const summary = await getGamePlaySummary();
    summary.mockResolvedValueOnce(SUMMARY).mockResolvedValue({ active: null, lastCompleted: null });
    const queryClient = makeQueryClient();

    const first = renderSummary(CATALOG, queryClient);
    await waitFor(() => expect(first.result.current.data).toEqual(SUMMARY));
    first.unmount();

    const second = renderSummary(CATALOG, queryClient);

    await waitFor(() => expect(second.result.current.data?.active).toBeNull());
    expect(summary).toHaveBeenCalledTimes(2);
  });
});
