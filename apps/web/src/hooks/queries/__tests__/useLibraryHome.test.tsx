/**
 * @vitest-environment jsdom
 */
/**
 * La home «I miei giochi» (#5464, tappa 4 di #5297) e le scritture che la cambiano.
 *
 * `/library` legge `GET /api/v1/library/home` e al ritorno sulla pagina rilegge solo una voce segnata da rileggere o
 * scaduta (`refetchOnMount: true`, provato in `LibraryHome.test`): se una scrittura non la segna, la pagina mostra
 * l'elenco in cache — con un link morto per un gioco privato cancellato.
 * Le mutazioni della libreria invalidavano sotto-chiavi strette (`lists()`, `stats()`, `gameStatus()`…) e nessuna
 * è un prefisso di `['library', 'home']`. Qui: ognuna, a scrittura riuscita, segna la home come da rileggere; a
 * scrittura fallita no. Si semina la chiave su un `makeQueryClient()` (i default dell'app) e si legge
 * `isInvalidated`.
 */
import { type ReactNode } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { invalidateLibraryHome } from '@/lib/library/library-home-cache';
import { makeQueryClient } from '@/lib/queryClient';

import {
  libraryKeys,
  useAddGameToLibrary,
  useAddPrivateGameFromBgg,
  useRemoveGameFromLibrary,
  useToggleLibraryFavorite,
  useUpdateGameState,
  useUpdateLibraryEntry,
} from '../useLibrary';
import { libraryHomeKey, useLibraryHome } from '../useLibraryHome';

vi.mock('@/lib/api', () => ({
  api: {
    library: {
      addGame: vi.fn(),
      removeGame: vi.fn(),
      updateEntry: vi.fn(),
      updateGameState: vi.fn(),
      addPrivateGame: vi.fn(),
      getLibraryHome: vi.fn(),
    },
  },
}));

vi.mock('@/hooks/queries/useCurrentUser', () => ({
  useCurrentUser: vi.fn(() => ({ data: { id: 'u1' } })),
}));

import { api } from '@/lib/api';

const library = api.library as unknown as Record<string, ReturnType<typeof vi.fn>>;

const HOME = { games: [] };
const GAME_ID = '11111111-1111-4111-8111-111111111111';

function setup() {
  const queryClient = makeQueryClient();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
  );
  queryClient.setQueryData(libraryHomeKey, HOME);
  return { queryClient, wrapper };
}

function homeIsInvalidated(queryClient: QueryClient): boolean {
  return queryClient.getQueryState(libraryHomeKey)?.isInvalidated === true;
}

beforeEach(() => {
  vi.clearAllMocks();
});

describe('la chiave della home', () => {
  it('sta sotto libraryKeys.all: chi invalida tutta la libreria la rinnova', async () => {
    const queryClient = makeQueryClient();
    queryClient.setQueryData(libraryHomeKey, HOME);

    expect([...libraryHomeKey]).toEqual([...libraryKeys.all, 'home']);
    expect([...libraryKeys.home()]).toEqual([...libraryHomeKey]);

    await queryClient.invalidateQueries({ queryKey: libraryKeys.all });

    expect(homeIsInvalidated(queryClient)).toBe(true);
  });

  it('le sotto-chiavi strette delle mutazioni NON la raggiungono: è il difetto che le scritture sotto correggono', async () => {
    const queryClient = makeQueryClient();
    queryClient.setQueryData(libraryHomeKey, HOME);

    await queryClient.invalidateQueries({ queryKey: libraryKeys.lists() });
    await queryClient.invalidateQueries({ queryKey: libraryKeys.stats() });
    await queryClient.invalidateQueries({ queryKey: libraryKeys.gameStatus(GAME_ID) });

    expect(homeIsInvalidated(queryClient)).toBe(false);
  });

  it('invalidateLibraryHome rinnova solo la home, non le altre chiavi della libreria', async () => {
    const queryClient = makeQueryClient();
    queryClient.setQueryData(libraryHomeKey, HOME);
    queryClient.setQueryData(libraryKeys.stats(), { totalGames: 1 });

    await invalidateLibraryHome(queryClient);

    expect(homeIsInvalidated(queryClient)).toBe(true);
    expect(queryClient.getQueryState(libraryKeys.stats())?.isInvalidated).toBe(false);
  });
});

describe('useLibraryHome', () => {
  it('legge la home dal client e la tiene sotto la sua chiave', async () => {
    library.getLibraryHome.mockResolvedValue(HOME);
    const { queryClient, wrapper } = setup();
    queryClient.removeQueries({ queryKey: libraryHomeKey });

    const { result } = renderHook(() => useLibraryHome(), { wrapper });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toEqual(HOME);
    expect(queryClient.getQueryData(libraryHomeKey)).toEqual(HOME);
  });

  it('una home invalidata mentre la pagina è aperta si rilegge', async () => {
    library.getLibraryHome.mockResolvedValue({ games: [] });
    const { queryClient, wrapper } = setup();
    queryClient.removeQueries({ queryKey: libraryHomeKey });
    const { result } = renderHook(() => useLibraryHome(), { wrapper });
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(library.getLibraryHome).toHaveBeenCalledTimes(1);

    await act(async () => {
      await invalidateLibraryHome(queryClient);
    });

    await waitFor(() => expect(library.getLibraryHome).toHaveBeenCalledTimes(2));
  });
});

// Ogni scrittura: la chiamata che fa riuscire o fallire, e come si lancia.
const WRITES: ReadonlyArray<{
  name: string;
  api: string;
  run: (
    queryClient: QueryClient,
    wrapper: ({ children }: { children: ReactNode }) => ReactNode
  ) => Promise<unknown>;
}> = [
  {
    name: 'useAddGameToLibrary',
    api: 'addGame',
    run: async (_qc, wrapper) => {
      const { result } = renderHook(() => useAddGameToLibrary(), { wrapper });
      return act(() => result.current.mutateAsync({ gameId: GAME_ID }));
    },
  },
  {
    name: 'useRemoveGameFromLibrary',
    api: 'removeGame',
    run: async (_qc, wrapper) => {
      const { result } = renderHook(() => useRemoveGameFromLibrary(), { wrapper });
      return act(() => result.current.mutateAsync(GAME_ID));
    },
  },
  {
    name: 'useUpdateLibraryEntry',
    api: 'updateEntry',
    run: async (_qc, wrapper) => {
      const { result } = renderHook(() => useUpdateLibraryEntry(), { wrapper });
      return act(() =>
        result.current.mutateAsync({ gameId: GAME_ID, request: { notes: 'ok' } as never })
      );
    },
  },
  {
    name: 'useToggleLibraryFavorite',
    api: 'updateEntry',
    run: async (_qc, wrapper) => {
      const { result } = renderHook(() => useToggleLibraryFavorite(), { wrapper });
      return act(() => result.current.mutateAsync({ gameId: GAME_ID, isFavorite: true }));
    },
  },
  {
    name: 'useUpdateGameState',
    api: 'updateGameState',
    run: async (_qc, wrapper) => {
      const { result } = renderHook(() => useUpdateGameState(), { wrapper });
      return act(() =>
        result.current.mutateAsync({ gameId: GAME_ID, request: { newState: 'Owned' } as never })
      );
    },
  },
  {
    // Già sotto `libraryKeys.all`: non cambia nulla, ma la prova resta, perché è il modo di creare un gioco
    // privato da BGG e un domani qualcuno potrebbe stringerla.
    name: 'useAddPrivateGameFromBgg',
    api: 'addPrivateGame',
    run: async (_qc, wrapper) => {
      library.addGame.mockResolvedValue({ id: 'entry' });
      const { result } = renderHook(() => useAddPrivateGameFromBgg(), { wrapper });
      return act(() => result.current.mutateAsync({ source: 'Manual', title: 'X' } as never));
    },
  },
];

describe.each(WRITES)('$name', ({ api: apiName, run }) => {
  it('a scrittura riuscita rinnova la home', async () => {
    library[apiName]!.mockResolvedValue(apiName === 'addPrivateGame' ? { id: 'p1' } : {});
    const { queryClient, wrapper } = setup();
    expect(homeIsInvalidated(queryClient)).toBe(false);

    await run(queryClient, wrapper);

    expect(homeIsInvalidated(queryClient)).toBe(true);
  });

  it('a scrittura fallita non la tocca', async () => {
    library[apiName]!.mockRejectedValue(new Error('rifiutata'));
    const { queryClient, wrapper } = setup();

    await run(queryClient, wrapper).catch(() => undefined);

    expect(homeIsInvalidated(queryClient)).toBe(false);
  });
});
