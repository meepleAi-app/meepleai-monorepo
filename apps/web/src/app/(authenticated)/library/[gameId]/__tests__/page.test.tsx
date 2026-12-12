/**
 * @vitest-environment jsdom
 *
 * `/library/[gameId]` — la pagina del gioco (#5315, tappa 2 di #5297, task C3 del piano).
 *
 * La rotta vera sopra React Query vero (`makeQueryClient`, i default dell'app) e il client finto (`@/lib/api`): le
 * quattro letture di `useLibraryGameDetail` rispondono come il server (un 404 è un `NotFoundError`, mai un `null`).
 *
 * - Un gioco del catalogo nella libreria: la pagina del gioco (`GamePage`), in un solo montaggio.
 * - Un gioco del catalogo che non è nella libreria → `/games/[id]`; un gioco privato → `/library/private/[id]`; un id
 *   che non c'è → «non trovato», senza rimbalzi.
 * - `?tab=aiChat` (le notifiche) → la chat del gioco; `?play=1` apre il foglio «Chi gioca?» e poi esce dall'indirizzo.
 * - Il librogame resta su `LibroGameDetailView`.
 * - Una risposta vecchia in cache non manda altrove: si decide sulla lettura fatta con la pagina montata.
 */

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { libraryKeys, type LibraryGameDetail } from '@/hooks/queries/useLibrary';
import { NotFoundError, ServerError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';

import LibraryGameDetailPage from '../page';

const ID = '22222222-2222-4222-8222-222222222222';
const ENTRY_ID = '44444444-4444-4444-8444-444444444444';
const ME = {
  id: '11111111-1111-4111-8111-111111111111',
  email: 'aaron@example.com',
  displayName: 'Aaron',
  role: 'user',
};

const router = vi.hoisted(() => ({
  replace: vi.fn(),
  push: vi.fn(),
  refresh: vi.fn(),
  back: vi.fn(),
  prefetch: vi.fn(),
}));
const search = vi.hoisted(() => ({ params: new URLSearchParams() }));

vi.mock('next/navigation', () => ({
  useParams: () => ({ gameId: ID }),
  useRouter: () => router,
  useSearchParams: () => search.params,
}));

vi.mock('@/actions/auth', () => ({ getCurrentUser: vi.fn() }));

vi.mock('@/components/layout/Toast', () => ({
  toast: { success: vi.fn(), error: vi.fn(), info: vi.fn(), warning: vi.fn(), loading: vi.fn() },
}));

vi.mock('@/lib/api', () => ({
  api: {
    library: { getGameDetail: vi.fn(), getPrivateGame: vi.fn(), declareOwnership: vi.fn() },
    sharedGames: { getById: vi.fn() },
    knowledgeBase: { getEmbeddingStatus: vi.fn() },
    liveSessions: {
      getGamePlaySummary: vi.fn(),
      getRecentCompanions: vi.fn(),
      createSession: vi.fn(),
    },
    chat: { getThreadsByGame: vi.fn() },
    documents: { getDocumentsByGame: vi.fn() },
    agentMemory: {
      getGameMemory: vi.fn(),
      addHouseRule: vi.fn(),
      updateHouseRule: vi.fn(),
      removeHouseRule: vi.fn(),
    },
    gameToolkit: { getToolkitScoringByGame: vi.fn(), getToolkitScoringByPrivateGame: vi.fn() },
    sessions: { getQuota: vi.fn() },
    pdf: { uploadPdf: vi.fn() },
  },
}));

vi.mock('@/lib/api/gamebooks-list', () => ({ fetchUserGamebooks: vi.fn(async () => []) }));

const BOOK = { id: 'book-1' };
vi.mock('@/hooks/useGameBooks', () => ({
  useGameBooks: vi.fn(() => ({ data: [BOOK], isLoading: false })),
}));

// The libro view has its own tests: here only what the page hands it.
vi.mock('@/components/features/gamebook/LibroGameDetailView', () => ({
  LibroGameDetailView: ({
    gameDetail,
    books,
  }: {
    gameDetail: LibraryGameDetail;
    books: readonly unknown[];
  }) => (
    <div data-testid="libro-view">
      {gameDetail.gameTitle} · {books.length} libri
    </div>
  ),
}));

const LIBRARY_ENTRY = {
  id: ENTRY_ID,
  userId: ME.id,
  gameId: ID,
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
  gameDescription: 'Gli uccelli arrivano nella tua riserva naturale.',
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

const SHARED_GAME = {
  id: ID,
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
  tint: 'Bosco',
  categories: [],
  mechanics: [],
  designers: [],
  publishers: [],
};

const PRIVATE_GAME = {
  id: ID,
  ownerId: ME.id,
  source: 'Manual',
  bggId: null,
  title: 'Il gioco di Marco',
  minPlayers: 2,
  maxPlayers: 6,
  createdAt: '2026-12-01T10:00:00Z',
  tint: 'Terracotta',
};

/** The catalog view `useLibraryGameDetail` left in the cache on a visit made before the game was added. */
const CACHED_CATALOG_VIEW: LibraryGameDetail = {
  libraryEntryId: '',
  userId: '',
  gameId: ID,
  addedAt: '',
  notes: null,
  isFavorite: false,
  currentState: 'Nuovo',
  stateChangedAt: null,
  stateNotes: null,
  isAvailableForPlay: false,
  hasCustomPdf: false,
  hasRagAccess: false,
  gameTitle: 'Wingspan',
  gamePublisher: null,
  gameYearPublished: 2019,
  gameIconUrl: null,
  gameImageUrl: null,
  description: null,
  minPlayers: 1,
  maxPlayers: 5,
  playingTimeMinutes: 70,
  complexityRating: null,
  averageRating: null,
  timesPlayed: 0,
  lastPlayed: null,
  winRate: null,
  avgDuration: null,
  tint: 'Bosco',
  source: 'catalog',
};

function notFound(endpoint: string): NotFoundError {
  return new NotFoundError({ message: 'HTTP 404', endpoint });
}

interface Api {
  getGameDetail: Mock;
  getPrivateGame: Mock;
  getSharedGame: Mock;
}

async function apiMocks(): Promise<Api> {
  const { api } = await import('@/lib/api');
  return {
    getGameDetail: api.library.getGameDetail as Mock,
    getPrivateGame: api.library.getPrivateGame as Mock,
    getSharedGame: api.sharedGames.getById as Mock,
  };
}

/** The server for a catalog game in the user's library. */
async function serveOwned(): Promise<Api> {
  const m = await apiMocks();
  m.getGameDetail.mockResolvedValue(LIBRARY_ENTRY);
  m.getSharedGame.mockResolvedValue(SHARED_GAME);
  m.getPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${ID}`));
  return m;
}

/** The server for a catalog game that is not in the user's library. */
async function serveCatalogOnly(): Promise<Api> {
  const m = await apiMocks();
  m.getGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${ID}`));
  m.getSharedGame.mockResolvedValue(SHARED_GAME);
  m.getPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${ID}`));
  return m;
}

/** The server for a private game of the user: the library answers 404 for it (its entry has no catalog game). */
async function servePrivate(): Promise<Api> {
  const m = await apiMocks();
  m.getGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${ID}`));
  m.getSharedGame.mockRejectedValue(notFound(`/api/v1/shared-games/${ID}`));
  m.getPrivateGame.mockResolvedValue(PRIVATE_GAME);
  return m;
}

function newQueryClient(): QueryClient {
  const queryClient = makeQueryClient();
  const defaults = queryClient.getDefaultOptions();
  queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retry: false } });
  return queryClient;
}

function renderPage(queryClient: QueryClient = newQueryClient()) {
  render(
    <QueryClientProvider client={queryClient}>
      <LibraryGameDetailPage />
    </QueryClientProvider>
  );
  return { queryClient };
}

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(res => {
    resolve = res;
  });
  return { promise, resolve };
}

beforeEach(async () => {
  vi.clearAllMocks();
  search.params = new URLSearchParams();
  const { api } = await import('@/lib/api');
  const { getCurrentUser } = await import('@/actions/auth');
  (getCurrentUser as unknown as Mock).mockResolvedValue({ success: true, user: ME });
  (api.knowledgeBase.getEmbeddingStatus as Mock).mockResolvedValue({
    status: 'Completed',
    progress: 100,
    totalChunks: 40,
    processedChunks: 40,
    indexedDocumentCount: 1,
    readinessErrorCode: null,
  });
  (api.liveSessions.getGamePlaySummary as Mock).mockResolvedValue({
    active: null,
    lastCompleted: null,
  });
  (api.liveSessions.getRecentCompanions as Mock).mockResolvedValue([]);
  (api.chat.getThreadsByGame as Mock).mockResolvedValue([]);
  (api.documents.getDocumentsByGame as Mock).mockResolvedValue([]);
  (api.agentMemory.getGameMemory as Mock).mockResolvedValue(null);
  (api.gameToolkit.getToolkitScoringByGame as Mock).mockResolvedValue([]);
  (api.gameToolkit.getToolkitScoringByPrivateGame as Mock).mockResolvedValue([]);
});

describe('/library/[gameId] — un gioco del catalogo nella libreria', () => {
  it('shows the game page: the band with the title and the two buttons', async () => {
    await serveOwned();
    renderPage();

    expect(await screen.findByRole('heading', { level: 1, name: 'Wingspan' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Gioca adesso/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Chiedi alle regole/ })).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('mounts the page once: one title, one band, at every width', async () => {
    await serveOwned();
    renderPage();

    await screen.findByRole('heading', { level: 1, name: 'Wingspan' });
    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1);
    expect(screen.getAllByRole('button', { name: /Gioca adesso/ })).toHaveLength(1);
  });

  it('builds the page from the library entry: the catalog link and the chat of the game', async () => {
    await serveOwned();
    renderPage();

    await screen.findByRole('heading', { level: 1, name: 'Wingspan' });
    expect(screen.getByRole('link', { name: /Vedi nel catalogo/ })).toHaveAttribute(
      'href',
      `/games/${ID}?vista=catalogo`
    );
    fireEvent.click(screen.getByRole('button', { name: /Chiedi alle regole/ }));
    await waitFor(() => expect(router.push).toHaveBeenCalledWith(`/library/${ID}/agent`));
  });

  it('?tab=aiChat, the link in the notifications, goes to the chat of the game, without the game page', async () => {
    search.params = new URLSearchParams('tab=aiChat');
    await serveOwned();
    renderPage();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/library/${ID}/agent`));
    expect(screen.queryByRole('heading', { level: 1 })).not.toBeInTheDocument();
  });

  it('the other tabs of the old page are ignored: the page opens', async () => {
    search.params = new URLSearchParams('tab=toolbox');
    await serveOwned();
    renderPage();

    expect(await screen.findByRole('heading', { level: 1, name: 'Wingspan' })).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });
});

describe('/library/[gameId] — ?play=1', () => {
  it('opens the sheet «Chi gioca?» on arrival', async () => {
    search.params = new URLSearchParams('play=1');
    await serveOwned();
    renderPage();

    expect(
      await screen.findByRole('dialog', { name: 'Chi gioca a Wingspan?' })
    ).toBeInTheDocument();
  });

  it('then takes play out of the address, so that a reload or the back button does not open it again', async () => {
    search.params = new URLSearchParams('play=1');
    await serveOwned();
    renderPage();

    await screen.findByRole('dialog', { name: 'Chi gioca a Wingspan?' });
    expect(router.replace).toHaveBeenCalledTimes(1);
    expect(router.replace).toHaveBeenCalledWith(`/library/${ID}`, { scroll: false });
  });

  it('keeps the other parameters of the address', async () => {
    search.params = new URLSearchParams('play=1&from=home');
    await serveOwned();
    renderPage();

    await screen.findByRole('dialog', { name: 'Chi gioca a Wingspan?' });
    expect(router.replace).toHaveBeenCalledWith(`/library/${ID}?from=home`, { scroll: false });
  });

  it('without play the sheet stays closed and the address stays as it is', async () => {
    await serveOwned();
    renderPage();

    await screen.findByRole('heading', { level: 1, name: 'Wingspan' });
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });
});

describe('/library/[gameId] — un gioco che non è nella libreria', () => {
  it('a catalog game goes to its catalog page', async () => {
    await serveCatalogOnly();
    renderPage();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/games/${ID}`));
    expect(screen.queryByRole('heading', { level: 1 })).not.toBeInTheDocument();
  });

  it('a private game goes to its page', async () => {
    await servePrivate();
    renderPage();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/library/private/${ID}`));
  });

  it('a private game keeps ?play=1, so that its sheet opens there', async () => {
    search.params = new URLSearchParams('play=1');
    await servePrivate();
    renderPage();

    await waitFor(() =>
      expect(router.replace).toHaveBeenCalledWith(`/library/private/${ID}?play=1`)
    );
  });

  it('an id that is nowhere says «not found», and sends nobody to /games/[id], which would answer 404', async () => {
    const m = await apiMocks();
    m.getGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${ID}`));
    m.getSharedGame.mockRejectedValue(notFound(`/api/v1/shared-games/${ID}`));
    m.getPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${ID}`));
    renderPage();

    expect(await screen.findByText('Gioco non trovato')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Torna alla libreria/ })).toHaveAttribute(
      'href',
      '/library'
    );
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('a library read that failed for another reason is an error, not a trip to the catalog; «Riprova» reads again', async () => {
    const m = await apiMocks();
    m.getGameDetail.mockRejectedValueOnce(
      new ServerError({ message: 'HTTP 500', endpoint: `/api/v1/library/games/${ID}` })
    );
    m.getGameDetail.mockResolvedValue(LIBRARY_ENTRY);
    m.getSharedGame.mockResolvedValue(SHARED_GAME);
    m.getPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${ID}`));
    renderPage();

    expect(await screen.findByText('Il gioco non si è caricato')).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('button', { name: 'Riprova' }));
    expect(await screen.findByRole('heading', { level: 1, name: 'Wingspan' })).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });
});

describe('/library/[gameId] — la cache di una visita di prima', () => {
  // The user opened /library/X when X was not in the library (the catalog view stayed in the cache), added it from
  // /games/X, and came back. `/games/[id]` sends owned games here: deciding on the cache would bounce the two pages.
  it('does not send the user away on an old answer: it reads again, and shows the game', async () => {
    const m = await serveOwned();
    const entry = deferred<typeof LIBRARY_ENTRY>();
    m.getGameDetail.mockReturnValue(entry.promise);
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.gameDetail(ID), CACHED_CATALOG_VIEW);

    renderPage(queryClient);

    await waitFor(() => expect(m.getGameDetail).toHaveBeenCalledTimes(1));
    expect(router.replace).not.toHaveBeenCalled();
    expect(screen.queryByRole('heading', { level: 1 })).not.toBeInTheDocument();

    await act(async () => entry.resolve(LIBRARY_ENTRY));

    expect(await screen.findByRole('heading', { level: 1, name: 'Wingspan' })).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('sends the user to the catalog only once the answer read now says so', async () => {
    const m = await serveCatalogOnly();
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.gameDetail(ID), CACHED_CATALOG_VIEW);

    renderPage(queryClient);

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/games/${ID}`));
    expect(m.getGameDetail).toHaveBeenCalledTimes(1);
  });

  it('shows a game in the library from the cache, without reading it again', async () => {
    const m = await serveOwned();
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.gameDetail(ID), {
      ...CACHED_CATALOG_VIEW,
      libraryEntryId: ENTRY_ID,
      source: 'library',
    } satisfies LibraryGameDetail);

    renderPage(queryClient);

    expect(await screen.findByRole('heading', { level: 1, name: 'Wingspan' })).toBeInTheDocument();
    expect(m.getGameDetail).not.toHaveBeenCalled();
  });
});

describe('/library/[gameId] — il librogame', () => {
  it('stays on its own view, with its books', async () => {
    const m = await serveOwned();
    m.getGameDetail.mockResolvedValue({ ...LIBRARY_ENTRY, gameTitle: 'Nanolith' });
    renderPage();

    expect(await screen.findByTestId('libro-view')).toHaveTextContent('Nanolith · 1 libri');
    expect(screen.queryByRole('button', { name: /Gioca adesso/ })).not.toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });
});
