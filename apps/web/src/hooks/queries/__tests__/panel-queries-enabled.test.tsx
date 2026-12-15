/**
 * #4187 — `useGames` si può tenere ferma (`enabled`).
 *
 * Il pannello chat di allora, montato su ogni pagina autenticata, la chiamava prima di sapere se era
 * aperto: una richiesta a ogni pagina, a pannello chiuso. L'altra lettura che teneva ferma, l'elenco
 * su `chat_sessions`, è uscita con #5367.
 */

import { QueryClientProvider } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';

import { createTestQueryClient } from '@/__tests__/utils/query-test-utils';

const api = vi.hoisted(() => ({
  getAll: vi.fn(),
}));

vi.mock('@/lib/api', () => ({
  api: {
    games: { getAll: (...a: unknown[]) => api.getAll(...a) },
  },
}));

import { useGames } from '../useGames';

function wrapper({ children }: { children: ReactNode }) {
  return <QueryClientProvider client={createTestQueryClient()}>{children}</QueryClientProvider>;
}

beforeEach(() => {
  vi.clearAllMocks();
  api.getAll.mockResolvedValue({ games: [], total: 0, page: 1, pageSize: 50, totalPages: 0 });
});

describe('useGames (#4187)', () => {
  it('does not fetch when disabled', async () => {
    const { result } = renderHook(() => useGames(undefined, 1, 50, false), { wrapper });
    await new Promise(r => setTimeout(r, 20));
    expect(result.current.fetchStatus).toBe('idle');
    expect(api.getAll).not.toHaveBeenCalled();
  });

  it('fetches by default', async () => {
    renderHook(() => useGames(undefined, 1, 50), { wrapper });
    await waitFor(() => expect(api.getAll).toHaveBeenCalledWith(undefined, 1, 50));
  });
});
