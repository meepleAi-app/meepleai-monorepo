/**
 * @vitest-environment jsdom
 *
 * usePrivateGame — il gioco privato della pagina `/library/private/[id]` (#5315, task C4 del piano).
 *
 * «Il gioco non c'è» è una risposta, non un guasto: un 404, o il 403 del gioco privato di un altro utente, danno
 * `null`, letto una volta sola (la pagina dice «non trovato»). Un altro errore resta un errore (la pagina «Riprova»).
 * Il client vero di React Query con i default dell'app (`makeQueryClient`, che rilegge una volta un errore).
 */

import { type ReactNode } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { ForbiddenError, NotFoundError, ServerError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';

import { usePrivateGame } from '../useLibrary';

vi.mock('@/lib/api', () => ({
  api: { library: { getPrivateGame: vi.fn() } },
}));

const ID = '33333333-3333-4333-8333-333333333333';
const ENDPOINT = `/api/v1/private-games/${ID}`;

const PRIVATE_GAME = {
  id: ID,
  ownerId: '22222222-2222-4222-8222-222222222222',
  source: 'Manual',
  bggId: null,
  title: 'Il gioco di Marco',
  minPlayers: 2,
  maxPlayers: 6,
  createdAt: '2026-12-01T10:00:00Z',
  tint: 'Terracotta',
};

async function getPrivateGame(): Promise<Mock> {
  const { api } = await import('@/lib/api');
  return api.library.getPrivateGame as Mock;
}

function renderPrivateGame(queryClient: QueryClient = makeQueryClient()) {
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
  );
  return renderHook(() => usePrivateGame(ID), { wrapper });
}

beforeEach(() => {
  vi.clearAllMocks();
});

describe('usePrivateGame', () => {
  it('gives the private game of the user', async () => {
    (await getPrivateGame()).mockResolvedValue(PRIVATE_GAME);
    const { result } = renderPrivateGame();

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toEqual(PRIVATE_GAME);
  });

  it('a 404 is an answer: null, read once', async () => {
    const read = await getPrivateGame();
    read.mockRejectedValue(new NotFoundError({ message: 'HTTP 404', endpoint: ENDPOINT }));
    const { result } = renderPrivateGame();

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toBeNull();
    expect(read).toHaveBeenCalledTimes(1);
  });

  it('the private game of another user (403) is not there for this user either: null, read once', async () => {
    const read = await getPrivateGame();
    read.mockRejectedValue(new ForbiddenError({ message: 'HTTP 403', endpoint: ENDPOINT }));
    const { result } = renderPrivateGame();

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toBeNull();
    expect(read).toHaveBeenCalledTimes(1);
  });

  it('a fault is not «not there»: it stays an error', async () => {
    (await getPrivateGame()).mockRejectedValue(
      new ServerError({ message: 'HTTP 500', endpoint: ENDPOINT })
    );
    const queryClient = makeQueryClient();
    const defaults = queryClient.getDefaultOptions();
    queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retry: false } });
    const { result } = renderPrivateGame(queryClient);

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(result.current.data).toBeUndefined();
    expect(result.current.error).toBeInstanceOf(ServerError);
  });
});
