/**
 * @vitest-environment jsdom
 *
 * useLibrary — ciò che la pagina del gioco legge dal dettaglio della libreria (#5315).
 *
 * - La tinta del gioco, per la fascia: dal gioco del catalogo (`SharedGameDetail.tint`) o dal gioco privato.
 * - Dopo «Aggiungi alla libreria» il dettaglio si rilegge: prima restava in cache la vista del catalogo (nessuna voce
 *   di libreria) per due minuti, e la pagina del gioco l'avrebbe letta come un gioco non posseduto.
 * - Da quale lettura viene il dettaglio (`source`), per i reindirizzamenti di `/library/[gameId]`.
 */

import { type ReactNode } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { NotFoundError, ServerError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';

import { useAddGameToLibrary, useLibraryGameDetail } from '../useLibrary';

vi.mock('@/lib/api', () => ({
  api: {
    library: {
      getGameDetail: vi.fn(),
      getPrivateGame: vi.fn(),
      addGame: vi.fn(),
    },
    sharedGames: {
      getById: vi.fn(),
    },
  },
}));

vi.mock('@/lib/api/gamebooks-list', () => ({
  fetchUserGamebooks: vi.fn(async () => []),
}));

vi.mock('@/hooks/queries/useCurrentUser', () => ({
  useCurrentUser: vi.fn(() => ({ data: { id: 'u1' } })),
}));

import { api } from '@/lib/api';

const mockGetGameDetail = api.library.getGameDetail as ReturnType<typeof vi.fn>;
const mockGetPrivateGame = api.library.getPrivateGame as ReturnType<typeof vi.fn>;
const mockAddGame = api.library.addGame as ReturnType<typeof vi.fn>;
const mockGetSharedGameById = api.sharedGames.getById as ReturnType<typeof vi.fn>;

const GAME_ID = '33333333-3333-4333-8333-333333333333';
const USER_ID = '22222222-2222-4222-8222-222222222222';
const ENTRY_ID = '44444444-4444-4444-8444-444444444444';

function sharedGame(tint: string) {
  return {
    id: GAME_ID,
    title: 'Wingspan',
    bggId: 266192,
    yearPublished: 2019,
    description: null,
    minPlayers: 1,
    maxPlayers: 5,
    playingTimeMinutes: 70,
    minAge: 10,
    complexityRating: 2.4,
    averageRating: 8.1,
    imageUrl: '',
    thumbnailUrl: '',
    coverUrl: null,
    tint,
    categories: [],
    mechanics: [],
    designers: [],
    publishers: [],
  };
}

const LIBRARY_ENTRY = {
  id: ENTRY_ID,
  userId: USER_ID,
  gameId: GAME_ID,
  addedAt: '2026-12-01T10:00:00Z',
  notes: null,
  isFavorite: false,
  currentState: 'Owned',
  stateChangedAt: null,
  stateNotes: null,
  isAvailableForPlay: true,
  customPdf: null,
  hasRagAccess: true,
  gameTitle: 'Wingspan',
  gamePublisher: null,
  gameYearPublished: 2019,
  gameIconUrl: null,
  gameImageUrl: null,
  gameDescription: null,
  minPlayers: 1,
  maxPlayers: 5,
  playTimeMinutes: 70,
  complexityRating: 2.4,
  averageRating: 8.1,
  timesPlayed: 0,
  lastPlayed: null,
  winRate: null,
  avgDuration: null,
  recentSessions: null,
  customCoverR2Key: null,
  chatThreadCount: 0,
};

function wrapperFor(queryClient: QueryClient) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
  };
}

beforeEach(() => {
  vi.clearAllMocks();
});

describe('useLibraryGameDetail — la tinta del gioco (#5315)', () => {
  it('a game in the library takes the tint of its catalog game', async () => {
    mockGetGameDetail.mockResolvedValue(LIBRARY_ENTRY);
    mockGetSharedGameById.mockResolvedValue(sharedGame('Bosco'));
    mockGetPrivateGame.mockResolvedValue(null);

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(makeQueryClient()),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data?.libraryEntryId).toBe(ENTRY_ID);
    expect(result.current.data?.tint).toBe('Bosco');
  });

  it('a catalog game not in the library takes its tint too', async () => {
    mockGetGameDetail.mockResolvedValue(null);
    mockGetSharedGameById.mockResolvedValue(sharedGame('Notte'));
    mockGetPrivateGame.mockResolvedValue(null);

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(makeQueryClient()),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data?.libraryEntryId).toBe('');
    expect(result.current.data?.tint).toBe('Notte');
  });

  it('a private game takes the tint of the private game', async () => {
    mockGetGameDetail.mockResolvedValue(null);
    mockGetSharedGameById.mockResolvedValue(null);
    mockGetPrivateGame.mockResolvedValue({
      id: GAME_ID,
      ownerId: USER_ID,
      source: 'Manual',
      bggId: null,
      title: 'Il gioco di casa',
      minPlayers: 2,
      maxPlayers: 4,
      createdAt: '2026-12-01T10:00:00Z',
      tint: 'Viola',
    });

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(makeQueryClient()),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data?.gameTitle).toBe('Il gioco di casa');
    expect(result.current.data?.tint).toBe('Viola');
  });
});

const PRIVATE_GAME = {
  id: GAME_ID,
  ownerId: USER_ID,
  source: 'Manual',
  bggId: null,
  title: 'Il gioco di casa',
  minPlayers: 2,
  maxPlayers: 4,
  createdAt: '2026-12-01T10:00:00Z',
  tint: 'Viola',
};

function notFound(endpoint: string): NotFoundError {
  return new NotFoundError({ message: 'HTTP 404', endpoint });
}

/**
 * La pagina `/library/[gameId]` decide dove portare dal dettaglio (#5315, C3): un gioco del catalogo che non è nella
 * libreria va alla sua pagina del catalogo, un gioco privato alla sua. Per farlo deve sapere da quale lettura viene il
 * dettaglio, e se la lettura della libreria ha detto davvero «non c'è» (il 404) o è solo fallita.
 */
describe('useLibraryGameDetail — da dove viene il dettaglio (#5315)', () => {
  it('the library entry: source library', async () => {
    mockGetGameDetail.mockResolvedValue(LIBRARY_ENTRY);
    mockGetSharedGameById.mockResolvedValue(sharedGame('Bosco'));
    mockGetPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${GAME_ID}`));

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(makeQueryClient()),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data?.source).toBe('library');
  });

  it('a private game of the user: source private', async () => {
    // GET /library/games/{id} answers 404 for a private id: the entry exists, but has no catalog game.
    mockGetGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${GAME_ID}`));
    mockGetSharedGameById.mockRejectedValue(notFound(`/api/v1/shared-games/${GAME_ID}`));
    mockGetPrivateGame.mockResolvedValue(PRIVATE_GAME);

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(makeQueryClient()),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data?.source).toBe('private');
  });

  it('a catalog game the library answered 404 for: source catalog', async () => {
    mockGetGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${GAME_ID}`));
    mockGetSharedGameById.mockResolvedValue(sharedGame('Notte'));
    mockGetPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${GAME_ID}`));

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(makeQueryClient()),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data?.libraryEntryId).toBe('');
    expect(result.current.data?.source).toBe('catalog');
  });

  it('a catalog game whose library read failed for another reason: the catalog view, but not «not in the library»', async () => {
    mockGetGameDetail.mockRejectedValue(
      new ServerError({ message: 'HTTP 500', endpoint: `/api/v1/library/games/${GAME_ID}` })
    );
    mockGetSharedGameById.mockResolvedValue(sharedGame('Notte'));
    mockGetPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${GAME_ID}`));

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(makeQueryClient()),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    // The other pages keep the catalog view they had; only the source says the library was not read.
    expect(result.current.data?.libraryEntryId).toBe('');
    expect(result.current.data?.gameTitle).toBe('Wingspan');
    expect(result.current.data?.source).toBe('catalog-unverified');
  });
});

describe('useAddGameToLibrary — il dettaglio dopo l’aggiunta (#5315)', () => {
  it('reads the detail again, so the page sees the library entry instead of the catalog view', async () => {
    mockGetSharedGameById.mockResolvedValue(sharedGame('Bosco'));
    mockGetPrivateGame.mockResolvedValue(null);
    mockGetGameDetail.mockResolvedValueOnce(null).mockResolvedValue(LIBRARY_ENTRY);
    mockAddGame.mockResolvedValue({ id: ENTRY_ID, gameId: GAME_ID });

    const { result } = renderHook(
      () => ({ detail: useLibraryGameDetail(GAME_ID), add: useAddGameToLibrary() }),
      { wrapper: wrapperFor(makeQueryClient()) }
    );
    await waitFor(() => expect(result.current.detail.data?.libraryEntryId).toBe(''));

    await act(async () => {
      await result.current.add.mutateAsync({ gameId: GAME_ID });
    });

    await waitFor(() => expect(result.current.detail.data?.libraryEntryId).toBe(ENTRY_ID));
    expect(mockGetGameDetail).toHaveBeenCalledTimes(2);
  });

  it('marks the detail to be read again even when no page shows it', async () => {
    mockAddGame.mockResolvedValue({ id: ENTRY_ID, gameId: GAME_ID });
    const queryClient = makeQueryClient();
    queryClient.setQueryData(['library', 'detail', GAME_ID], { libraryEntryId: '' });

    const { result } = renderHook(() => useAddGameToLibrary(), {
      wrapper: wrapperFor(queryClient),
    });
    await act(async () => {
      await result.current.mutateAsync({ gameId: GAME_ID });
    });

    expect(queryClient.getQueryState(['library', 'detail', GAME_ID])?.isInvalidated).toBe(true);
  });
});
