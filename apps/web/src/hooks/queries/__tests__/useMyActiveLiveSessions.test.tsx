/**
 * @vitest-environment jsdom
 *
 * useMyActiveLiveSessions (#4755): le partite live dell'utente per «Le tue partite» (`/sessions`). Con i default
 * dell'app (`refetchOnMount: false`, cinque minuti di freschezza) una partita avviata o finita dopo la prima visita non
 * comparirebbe al ritorno sulla pagina: la lista si rilegge a ogni montaggio.
 */

import type { JSX, ReactNode } from 'react';

import { QueryClientProvider } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { makeQueryClient } from '@/lib/queryClient';

import { myActiveLiveSessionsKey, useMyActiveLiveSessions } from '../useMyActiveLiveSessions';

const getActive = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { liveSessions: { getActive } } }));

function setup() {
  const queryClient = makeQueryClient();
  const wrapper = ({ children }: { children: ReactNode }): JSX.Element => (
    <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
  );
  return { queryClient, wrapper };
}

beforeEach(() => {
  getActive.mockReset();
});

describe('useMyActiveLiveSessions', () => {
  it('legge le partite live dal client e le tiene sotto la sua chiave', async () => {
    const games = [{ id: 'live-1' }];
    getActive.mockResolvedValue(games);
    const { queryClient, wrapper } = setup();

    const { result } = renderHook(() => useMyActiveLiveSessions(), { wrapper });

    await waitFor(() => expect(result.current.data).toBe(games));
    expect(queryClient.getQueryData(myActiveLiveSessionsKey)).toBe(games);
  });

  it("non sta sotto la chiave delle GameSession attive, che usePauseSession riscrive con un'altra forma", () => {
    expect(myActiveLiveSessionsKey[0]).not.toBe('sessions');
  });

  it('si rilegge a ogni ritorno sulla pagina, anche con i dati ancora freschi', async () => {
    getActive
      .mockResolvedValueOnce([{ id: 'live-1' }])
      .mockResolvedValueOnce([{ id: 'live-1' }, { id: 'live-2' }]);
    const { wrapper } = setup();

    const first = renderHook(() => useMyActiveLiveSessions(), { wrapper });
    await waitFor(() => expect(first.result.current.data).toHaveLength(1));
    first.unmount();

    const second = renderHook(() => useMyActiveLiveSessions(), { wrapper });
    await waitFor(() => expect(second.result.current.data).toHaveLength(2));
    expect(getActive).toHaveBeenCalledTimes(2);
  });
});
