/**
 * @vitest-environment jsdom
 *
 * useRecentCompanions — le persone con cui l'utente ha giocato di recente, per il foglio «Chi gioca?» (#5315).
 */

import { type ReactNode } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import type { RecentCompanionDto } from '@/lib/api/schemas/live-sessions.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import { RECENT_COMPANIONS_STALE_MS, useRecentCompanions } from '../useRecentCompanions';

vi.mock('@/lib/api', () => ({
  api: { liveSessions: { getRecentCompanions: vi.fn() } },
}));

const MARCO: RecentCompanionDto = {
  userId: '55555555-5555-4555-8555-555555555555',
  displayName: 'Marco',
  lastPlayedAt: '2026-12-10T18:00:00Z',
};
const GIULIA: RecentCompanionDto = {
  userId: null,
  displayName: 'Giulia',
  lastPlayedAt: '2026-12-02T20:00:00Z',
};

async function getRecentCompanions(): Promise<Mock> {
  const { api } = await import('@/lib/api');
  return api.liveSessions.getRecentCompanions as Mock;
}

function wrapperFor(queryClient: QueryClient) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
  };
}

function renderCompanions(enabled = true, queryClient: QueryClient = makeQueryClient()) {
  return renderHook(() => useRecentCompanions(enabled), { wrapper: wrapperFor(queryClient) });
}

beforeEach(() => {
  vi.clearAllMocks();
});

afterEach(() => {
  vi.useRealTimers();
});

describe('useRecentCompanions (#5315)', () => {
  it('gives the companions as the server orders them', async () => {
    (await getRecentCompanions()).mockResolvedValue([MARCO, GIULIA]);

    const { result } = renderCompanions();

    await waitFor(() => expect(result.current.data).toEqual([MARCO, GIULIA]));
  });

  it('reads nothing while the sheet is closed', async () => {
    const companions = await getRecentCompanions();

    const { result } = renderCompanions(false);

    expect(result.current.isLoading).toBe(false);
    expect(companions).not.toHaveBeenCalled();
  });

  it('reads again when the sheet opens after a while: a game played meanwhile brings new companions', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-12-12T10:00:00Z'));
    const companions = await getRecentCompanions();
    companions.mockResolvedValueOnce([GIULIA]).mockResolvedValue([MARCO, GIULIA]);
    const queryClient = makeQueryClient();

    const first = renderCompanions(true, queryClient);
    await waitFor(() => expect(first.result.current.data).toEqual([GIULIA]));
    first.unmount();

    vi.setSystemTime(new Date(Date.now() + RECENT_COMPANIONS_STALE_MS + 1));
    const second = renderCompanions(true, queryClient);

    await waitFor(() => expect(second.result.current.data).toEqual([MARCO, GIULIA]));
    expect(companions).toHaveBeenCalledTimes(2);
  });

  it('opening the sheet again at once reads the cache', async () => {
    const companions = await getRecentCompanions();
    companions.mockResolvedValue([MARCO]);
    const queryClient = makeQueryClient();

    const first = renderCompanions(true, queryClient);
    await waitFor(() => expect(first.result.current.data).toEqual([MARCO]));
    first.unmount();

    const second = renderCompanions(true, queryClient);

    expect(second.result.current.data).toEqual([MARCO]);
    await new Promise(resolve => setTimeout(resolve, 20));
    expect(companions).toHaveBeenCalledTimes(1);
  });
});
