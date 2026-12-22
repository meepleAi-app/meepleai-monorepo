/**
 * @vitest-environment jsdom
 */
import { type ReactNode } from 'react';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach } from 'vitest';

import { makeQueryClient } from '@/lib/queryClient';

import {
  useAddGameToLibrary,
  useLibrary,
  useLibraryStats,
  useLibraryGameDetail,
  useRemoveGameFromLibrary,
  libraryKeys,
} from '../useLibrary';
import { useMyConversations } from '../useMyConversations';

// ── Mocks ─────────────────────────────────────────────────────────────────────

vi.mock('@/lib/api', () => ({
  api: {
    library: {
      getLibrary: vi.fn(),
      getStats: vi.fn(),
      getGameDetail: vi.fn(),
      getPrivateGame: vi.fn(),
      addGame: vi.fn(),
      removeGame: vi.fn(),
    },
    sharedGames: {
      getById: vi.fn(),
    },
    chat: {
      getMyConversations: vi.fn(),
    },
  },
}));

// useLibraryGameDetail reads the gamebook counters outside `@/lib/api`. No gamebook: the `[]` its
// `.catch(() => [])` gave when the request failed (#5548).
vi.mock('@/lib/api/gamebooks-list', () => ({
  fetchUserGamebooks: vi.fn(async () => []),
}));

vi.mock('@/hooks/queries/useCurrentUser', () => ({
  useCurrentUser: vi.fn(() => ({ data: { id: 'u1' } })),
}));

import { api } from '@/lib/api';

const mockGetLibrary = api.library.getLibrary as ReturnType<typeof vi.fn>;
const mockGetStats = api.library.getStats as ReturnType<typeof vi.fn>;
const mockGetGameDetail = api.library.getGameDetail as ReturnType<typeof vi.fn>;
const mockGetPrivateGame = api.library.getPrivateGame as ReturnType<typeof vi.fn>;
const mockGetSharedGameById = api.sharedGames.getById as ReturnType<typeof vi.fn>;
const mockAddGame = api.library.addGame as ReturnType<typeof vi.fn>;
const mockRemoveGame = api.library.removeGame as ReturnType<typeof vi.fn>;
const mockGetMyConversations = api.chat.getMyConversations as ReturnType<typeof vi.fn>;

// ── Helpers ───────────────────────────────────────────────────────────────────

function createWrapper() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  return function Wrapper({ children }: { children: ReactNode }) {
    return <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
  };
}

// ── Tests ─────────────────────────────────────────────────────────────────────

describe('libraryKeys', () => {
  it('returns stable key for list with no params', () => {
    const key = libraryKeys.list(undefined);
    expect(key[0]).toBe('library');
  });

  it('returns stable key for stats', () => {
    expect(libraryKeys.stats()).toContain('library');
  });
});

describe('useLibrary', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('returns paginated library data on success', async () => {
    const mockResponse = {
      items: [{ id: 'g1', title: 'Wingspan' }],
      total: 1,
      page: 1,
      pageSize: 20,
    };
    mockGetLibrary.mockResolvedValue(mockResponse);

    const { result } = renderHook(() => useLibrary(), { wrapper: createWrapper() });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));

    expect(result.current.data).toEqual(mockResponse);
    expect(mockGetLibrary).toHaveBeenCalledTimes(1);
  });

  it('passes params to the API', async () => {
    mockGetLibrary.mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 10 });
    const params = { page: 2, pageSize: 10 };

    const { result } = renderHook(() => useLibrary(params), { wrapper: createWrapper() });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));

    expect(mockGetLibrary).toHaveBeenCalledWith(params);
  });

  it('does not fetch when disabled', () => {
    const { result } = renderHook(() => useLibrary(undefined, false), {
      wrapper: createWrapper(),
    });

    expect(result.current.fetchStatus).toBe('idle');
    expect(mockGetLibrary).not.toHaveBeenCalled();
  });

  it('enters error state on API failure', async () => {
    mockGetLibrary.mockRejectedValue(new Error('Unauthorized'));

    const { result } = renderHook(() => useLibrary(), { wrapper: createWrapper() });

    await waitFor(() => expect(result.current.isError).toBe(true));

    expect(result.current.error?.message).toBe('Unauthorized');
  });
});

describe('useLibraryStats', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('returns stats on success', async () => {
    const mockStats = { totalGames: 42, playedGames: 10, wishlistGames: 5 };
    mockGetStats.mockResolvedValue(mockStats);

    const { result } = renderHook(() => useLibraryStats(), { wrapper: createWrapper() });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));

    expect(result.current.data).toEqual(mockStats);
  });

  it('does not fetch when disabled', () => {
    const { result } = renderHook(() => useLibraryStats(false), {
      wrapper: createWrapper(),
    });

    expect(result.current.fetchStatus).toBe('idle');
    expect(mockGetStats).not.toHaveBeenCalled();
  });
});

describe('useLibraryGameDetail', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  // Issue #1068 (WS-B Mockup Conformity): the unified `/library/[gameId]` route after
  // PR #1037 IA consolidation must serve PrivateGame entries (e.g. Nanolith dogfood
  // game) the same way it serves SharedGame entries — neither getGameDetail (library
  // shared entry) nor sharedGames.getById (catalog) returns data for a private game
  // UUID, so the hook MUST also probe getPrivateGame and map its DTO to
  // LibraryGameDetail. Without this fallback, page.tsx:76 collapses `!gameDetail`
  // into a misleading "Gioco non trovato" state for a game Aaron actually owns.
  it('returns mapped LibraryGameDetail when only getPrivateGame resolves (private game fallback)', async () => {
    const privateGameId = '11111111-1111-4111-8111-111111111111';
    const privateGame = {
      id: privateGameId,
      ownerId: '22222222-2222-4222-8222-222222222222',
      source: 'Manual' as const,
      bggId: 462362,
      title: 'Nanolith',
      minPlayers: 1,
      maxPlayers: 4,
      yearPublished: 2025,
      description: 'A libro game adventure',
      playingTimeMinutes: 60,
      minAge: 12,
      complexityRating: 3.5,
      imageUrl: 'https://example.com/nanolith.png',
      thumbnailUrl: 'https://example.com/nanolith-thumb.png',
      createdAt: '2026-01-15T10:30:00Z',
      updatedAt: null,
      bggSyncedAt: null,
    };

    mockGetGameDetail.mockResolvedValue(null);
    mockGetSharedGameById.mockResolvedValue(null);
    mockGetPrivateGame.mockResolvedValue(privateGame);

    const { result } = renderHook(() => useLibraryGameDetail(privateGameId), {
      wrapper: createWrapper(),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));

    expect(result.current.data).not.toBeNull();
    expect(result.current.data?.gameId).toBe(privateGameId);
    expect(result.current.data?.gameTitle).toBe('Nanolith');
    expect(result.current.data?.libraryEntryId).toBe('');
    expect(result.current.data?.minPlayers).toBe(1);
    expect(result.current.data?.maxPlayers).toBe(4);
    expect(result.current.data?.gameImageUrl).toBe('https://example.com/nanolith.png');
    expect(result.current.data?.bggId).toBe(462362);
    expect(result.current.data?.playingTimeMinutes).toBe(60);
    expect(result.current.data?.complexityRating).toBe(3.5);
  });

  // #4085 — community variant (game NOT in the user's library): this branch built the
  // LibraryGameDetail object inline from `sharedGame` rather than mapping a backend DTO.
  // It read `sharedGame.imageUrl`, the #2123 tombstone column that the BGG user-side
  // asset ban leaves permanently empty — so EVERY game a user hadn't added yet rendered
  // the 🎲 placeholder regardless of whether the backend had resolved a real cover.
  it('#4085: uses coverUrl (not the imageUrl tombstone) for a game not yet in the library', async () => {
    const gameId = '33333333-3333-4333-8333-333333333333';
    const sharedGame = {
      id: gameId,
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
      imageUrl: '', // #2123 tombstone — always empty in practice
      thumbnailUrl: '',
      coverUrl: 'https://r2.example.test/covers/wingspan.webp', // what CoverUrlResolver actually produces
      categories: [],
      mechanics: [],
      designers: [],
      publishers: [],
    };

    mockGetGameDetail.mockResolvedValue(null);
    mockGetPrivateGame.mockResolvedValue(null);
    mockGetSharedGameById.mockResolvedValue(sharedGame);

    const { result } = renderHook(() => useLibraryGameDetail(gameId), {
      wrapper: createWrapper(),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));

    expect(result.current.data).not.toBeNull();
    expect(result.current.data?.libraryEntryId).toBe(''); // community variant sentinel
    expect(result.current.data?.gameImageUrl).toBe('https://r2.example.test/covers/wingspan.webp');
  });
});

// #5400: «Le tue conversazioni» elenca i thread di un gioco del catalogo solo se il gioco è nella libreria. L'hub di
// `/library` resta montato mentre si toglie o si aggiunge un gioco, e legge l'elenco sulla stessa cache di `/chat`
// (`useMyConversations`): le due mutazioni lo rileggono, o la riga resterebbe (o mancherebbe) fino al prossimo montaggio.
describe('useRemoveGameFromLibrary / useAddGameToLibrary — «Le tue conversazioni» (#5400)', () => {
  const GAME_ID = '33333333-3333-4333-8333-333333333333';
  const WITH_ROW = { items: [{ id: 'thread-1' }], totalCount: 1, page: 1, pageSize: 50 };
  const WITHOUT_ROW = { items: [], totalCount: 0, page: 1, pageSize: 50 };

  function wrapperFor(queryClient: QueryClient) {
    return function Wrapper({ children }: { children: ReactNode }) {
      return <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
    };
  }

  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('removing a game reads the conversations list again, so the row of its thread leaves the open hub', async () => {
    mockGetMyConversations.mockResolvedValueOnce(WITH_ROW).mockResolvedValue(WITHOUT_ROW);
    mockRemoveGame.mockResolvedValue(undefined);

    const { result } = renderHook(
      () => ({ conversations: useMyConversations(), remove: useRemoveGameFromLibrary() }),
      { wrapper: wrapperFor(makeQueryClient()) }
    );
    await waitFor(() => expect(result.current.conversations.data).toEqual(WITH_ROW));

    await act(async () => {
      await result.current.remove.mutateAsync(GAME_ID);
    });

    await waitFor(() => expect(result.current.conversations.data).toEqual(WITHOUT_ROW));
    expect(mockGetMyConversations).toHaveBeenCalledTimes(2);
  });

  it('adding a game back reads the conversations list again, so the row of its thread returns to the open hub', async () => {
    mockGetMyConversations.mockResolvedValueOnce(WITHOUT_ROW).mockResolvedValue(WITH_ROW);
    mockAddGame.mockResolvedValue({ id: 'entry-1', gameId: GAME_ID });

    const { result } = renderHook(
      () => ({ conversations: useMyConversations(), add: useAddGameToLibrary() }),
      { wrapper: wrapperFor(makeQueryClient()) }
    );
    await waitFor(() => expect(result.current.conversations.data).toEqual(WITHOUT_ROW));

    await act(async () => {
      await result.current.add.mutateAsync({ gameId: GAME_ID });
    });

    await waitFor(() => expect(result.current.conversations.data).toEqual(WITH_ROW));
    expect(mockGetMyConversations).toHaveBeenCalledTimes(2);
  });
});
