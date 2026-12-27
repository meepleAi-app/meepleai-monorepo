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

import { ForbiddenError, NetworkError, NotFoundError, ServerError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';

import {
  libraryKeys,
  useAddGameToLibrary,
  useLibraryGameDetail,
  type LibraryGameDetail,
} from '../useLibrary';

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

/**
 * #4755 (3): il gioco privato si chiede solo quando libreria e catalogo non hanno trovato il gioco. Prima le tre letture
 * partivano insieme, e per ogni gioco del catalogo il privato rispondeva 404: la pagina lo gestiva, ma la console del
 * browser lo registrava a ogni apertura della scheda.
 */
describe('useLibraryGameDetail — il gioco privato si chiede solo se serve (#4755)', () => {
  it('a game in the library: the private game is not asked for', async () => {
    mockGetGameDetail.mockResolvedValue(LIBRARY_ENTRY);
    mockGetSharedGameById.mockResolvedValue(sharedGame('Bosco'));

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(makeQueryClient()),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data?.source).toBe('library');
    expect(mockGetPrivateGame).not.toHaveBeenCalled();
  });

  it('a catalog game not in the library: the private game is not asked for', async () => {
    mockGetGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${GAME_ID}`));
    mockGetSharedGameById.mockResolvedValue(sharedGame('Notte'));

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(makeQueryClient()),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data?.source).toBe('catalog');
    expect(mockGetPrivateGame).not.toHaveBeenCalled();
  });

  it('neither the library nor the catalog has it: the private game is asked for, once', async () => {
    mockGetGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${GAME_ID}`));
    mockGetSharedGameById.mockRejectedValue(notFound(`/api/v1/shared-games/${GAME_ID}`));
    mockGetPrivateGame.mockResolvedValue(PRIVATE_GAME);

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(makeQueryClient()),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data?.source).toBe('private');
    expect(mockGetPrivateGame).toHaveBeenCalledTimes(1);
    expect(mockGetPrivateGame).toHaveBeenCalledWith(GAME_ID);
  });
});

/**
 * «Non c'è» (`null`) è una risposta: la pagina la mostra come «Gioco non trovato». Si dà solo quando ogni lettura ha
 * risposto davvero (#5315, revisione di C3): la libreria 404, il catalogo 404, il privato 404 o 403 (il gioco privato
 * di un altro utente). Una lettura che è fallita per un altro motivo (un guasto, la rete) non dice niente: il dettaglio
 * è un errore, che la pagina mostra con «Riprova».
 */
describe('useLibraryGameDetail — «non c’è» solo quando ogni lettura l’ha detto (#5315)', () => {
  function clientWithoutRetry(): QueryClient {
    const queryClient = makeQueryClient();
    const defaults = queryClient.getDefaultOptions();
    queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retry: false } });
    return queryClient;
  }

  function fault(endpoint: string): ServerError {
    return new ServerError({ message: 'HTTP 500', endpoint });
  }

  it('every read answered 404: null, the game is nowhere', async () => {
    mockGetGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${GAME_ID}`));
    mockGetSharedGameById.mockRejectedValue(notFound(`/api/v1/shared-games/${GAME_ID}`));
    mockGetPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${GAME_ID}`));

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(clientWithoutRetry()),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toBeNull();
  });

  it('the private game of another user (403) is not found either', async () => {
    mockGetGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${GAME_ID}`));
    mockGetSharedGameById.mockRejectedValue(notFound(`/api/v1/shared-games/${GAME_ID}`));
    mockGetPrivateGame.mockRejectedValue(
      new ForbiddenError({ message: 'HTTP 403', endpoint: `/api/v1/private-games/${GAME_ID}` })
    );

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(clientWithoutRetry()),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toBeNull();
  });

  it('an id that is not a UUID is not found: the library client refuses it without asking', async () => {
    const id = 'not-a-uuid';
    // What the real clients do with it: the library throws before any request, the catalog answers null.
    mockGetGameDetail.mockRejectedValue(new Error('Invalid game ID'));
    mockGetSharedGameById.mockResolvedValue(null);
    mockGetPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${id}`));

    const { result } = renderHook(() => useLibraryGameDetail(id), {
      wrapper: wrapperFor(clientWithoutRetry()),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toBeNull();
  });

  it('every read failed on the network: an error, not «not found»', async () => {
    const offline = (endpoint: string) =>
      new NetworkError({ message: 'Failed to fetch', endpoint });
    mockGetGameDetail.mockRejectedValue(offline(`/api/v1/library/games/${GAME_ID}`));
    mockGetSharedGameById.mockRejectedValue(offline(`/api/v1/shared-games/${GAME_ID}`));
    mockGetPrivateGame.mockRejectedValue(offline(`/api/v1/private-games/${GAME_ID}`));

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(clientWithoutRetry()),
    });

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(result.current.data).toBeUndefined();
  });

  it('the catalog read failed: an error, it may be a catalog game outside the library', async () => {
    mockGetGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${GAME_ID}`));
    mockGetSharedGameById.mockRejectedValue(fault(`/api/v1/shared-games/${GAME_ID}`));
    mockGetPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${GAME_ID}`));

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(clientWithoutRetry()),
    });

    await waitFor(() => expect(result.current.isError).toBe(true));
  });

  it('the private read failed: an error, it may be a private game of the user', async () => {
    mockGetGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${GAME_ID}`));
    mockGetSharedGameById.mockRejectedValue(notFound(`/api/v1/shared-games/${GAME_ID}`));
    mockGetPrivateGame.mockRejectedValue(fault(`/api/v1/private-games/${GAME_ID}`));

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(clientWithoutRetry()),
    });

    await waitFor(() => expect(result.current.isError).toBe(true));
  });

  it('the library read failed and nothing else found the game: an error', async () => {
    mockGetGameDetail.mockRejectedValue(fault(`/api/v1/library/games/${GAME_ID}`));
    mockGetSharedGameById.mockRejectedValue(notFound(`/api/v1/shared-games/${GAME_ID}`));
    mockGetPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${GAME_ID}`));

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(clientWithoutRetry()),
    });

    await waitFor(() => expect(result.current.isError).toBe(true));
  });
});

/**
 * Un dettaglio che la libreria ha confermato non si perde per una lettura che non ha verificato niente (#5315,
 * revisione di C3). La pagina si rilegge da sola (al ritorno sulla scheda, dopo un'invalidazione): se in quel momento
 * la lettura della libreria fallisce e il catalogo risponde, il dettaglio nuovo sarebbe la vista del catalogo
 * (`catalog-unverified`), e la pagina del gioco, magari con il foglio aperto, sparirebbe per un guasto.
 */
describe('useLibraryGameDetail — una rilettura che non verifica niente (#5315)', () => {
  /** Reads the game once (from the library), then again with `secondLibraryRead`; returns what the cache holds. */
  async function readTwice(
    secondLibraryRead: () => Promise<never>
  ): Promise<LibraryGameDetail | null | undefined> {
    mockGetGameDetail.mockResolvedValueOnce(LIBRARY_ENTRY);
    mockGetSharedGameById.mockResolvedValue(sharedGame('Bosco'));
    mockGetPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${GAME_ID}`));
    const queryClient = makeQueryClient();

    const { result } = renderHook(() => useLibraryGameDetail(GAME_ID), {
      wrapper: wrapperFor(queryClient),
    });
    await waitFor(() => expect(result.current.data?.libraryEntryId).toBe(ENTRY_ID));

    mockGetGameDetail.mockImplementation(secondLibraryRead);
    await act(async () => {
      await result.current.refetch();
    });

    // The cache, not `result.current`: the observer tells React about the new data on its own schedule.
    expect(mockGetGameDetail).toHaveBeenCalledTimes(2);
    return queryClient.getQueryData<LibraryGameDetail | null>(libraryKeys.gameDetail(GAME_ID));
  }

  it('keeps the library entry when the library read fails and the catalog answers', async () => {
    const detail = await readTwice(() =>
      Promise.reject(
        new ServerError({ message: 'HTTP 500', endpoint: `/api/v1/library/games/${GAME_ID}` })
      )
    );

    expect(detail?.libraryEntryId).toBe(ENTRY_ID);
    expect(detail?.source).toBe('library');
  });

  it('a library 404 on the rereading is an answer: the catalog view replaces the entry', async () => {
    const detail = await readTwice(() =>
      Promise.reject(notFound(`/api/v1/library/games/${GAME_ID}`))
    );

    expect(detail?.libraryEntryId).toBe('');
    expect(detail?.source).toBe('catalog');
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
