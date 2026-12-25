/**
 * @vitest-environment jsdom
 *
 * `/games/[id]` — la pagina del catalogo e la pagina del gioco (#5315, tappa 2 di #5297, task C5 del piano).
 *
 * `GameDetailView` vero sopra React Query vero (`makeQueryClient`, i default dell'app) e il client finto (`@/lib/api`):
 * le quattro letture di `useLibraryGameDetail` rispondono come il server (un 404 è un `NotFoundError`, mai un `null`).
 * Le sezioni che leggono altro (documenti, regole, classifica, regole della casa) hanno i loro test.
 *
 * - Un gioco nella libreria (anche nella lista dei desideri) → `/library/[gameId]`, con `router.replace`; un gioco
 *   privato → `/library/private/[id]`. `?vista=catalogo` tiene la pagina del catalogo.
 * - Chi non ha il gioco trova «Aggiungi alla libreria» al posto della chat; dopo l'aggiunta va alla pagina del gioco,
 *   che legge il dettaglio nuovo.
 * - Una risposta vecchia in cache non manda altrove: si decide sulla lettura fatta con la pagina montata.
 */

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { libraryKeys, type LibraryGameDetail } from '@/hooks/queries/useLibrary';
import { NotFoundError, ServerError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';
import { ItalianIntl } from '@/test-utils/intl-wrapper';

import { GameDetailView } from '../GameDetailView';

const ID = '22222222-2222-4222-8222-222222222222';
const ENTRY_ID = '44444444-4444-4444-8444-444444444444';
const USER_ID = '11111111-1111-4111-8111-111111111111';

const router = vi.hoisted(() => ({
  replace: vi.fn(),
  push: vi.fn(),
  refresh: vi.fn(),
  back: vi.fn(),
  prefetch: vi.fn(),
}));
const search = vi.hoisted(() => ({ params: new URLSearchParams() }));

vi.mock('next/navigation', () => ({
  useRouter: () => router,
  useSearchParams: () => search.params,
  usePathname: () => `/games/${ID}`,
}));

vi.mock('@/components/layout/Toast', () => ({
  toast: { success: vi.fn(), error: vi.fn(), info: vi.fn(), warning: vi.fn(), loading: vi.fn() },
}));

vi.mock('@/lib/api', () => ({
  api: {
    library: {
      getGameDetail: vi.fn(),
      getPrivateGame: vi.fn(),
      addGame: vi.fn(),
      declareOwnership: vi.fn(),
    },
    sharedGames: { getById: vi.fn() },
  },
}));

vi.mock('@/lib/api/gamebooks-list', () => ({ fetchUserGamebooks: vi.fn(async () => []) }));

// The sections that read something else have their own tests: here they answer nothing.
const idle = { data: undefined, isLoading: false, isFetching: false, isError: false };
vi.mock('@/hooks/useSharedGameDetail', () => ({ useSharedGameDetail: () => idle }));
vi.mock('@/lib/domain-hooks/useGameRules', async () => {
  const actual = await vi.importActual<typeof import('@/lib/domain-hooks/useGameRules')>(
    '@/lib/domain-hooks/useGameRules'
  );
  return { ...actual, useGameRules: () => idle };
});
vi.mock('@/lib/domain-hooks/useGameLeaderboard', () => ({ useGameLeaderboard: () => idle }));
vi.mock('@/lib/domain-hooks/useGameMemory', () => ({
  useGameMemory: () => idle,
  useAddHouseRule: () => ({ mutate: vi.fn() }),
  useUpdateHouseRule: () => ({ mutate: vi.fn() }),
  useRemoveHouseRule: () => ({ mutate: vi.fn() }),
}));
vi.mock('@/lib/analytics/track-event', () => ({ trackEvent: vi.fn() }));

const LIBRARY_ENTRY = {
  id: ENTRY_ID,
  userId: USER_ID,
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
  ownerId: USER_ID,
  source: 'Manual',
  bggId: null,
  title: 'Il gioco di Marco',
  minPlayers: 2,
  maxPlayers: 6,
  createdAt: '2026-12-01T10:00:00Z',
  tint: 'Terracotta',
};

/** The detail `useLibraryGameDetail` left in the cache on a visit made while the game was in the library. */
const CACHED_LIBRARY_VIEW: LibraryGameDetail = {
  libraryEntryId: ENTRY_ID,
  userId: USER_ID,
  gameId: ID,
  addedAt: '2026-12-01T10:00:00Z',
  notes: null,
  isFavorite: false,
  currentState: 'Owned',
  stateChangedAt: null,
  stateNotes: null,
  isAvailableForPlay: true,
  hasCustomPdf: false,
  hasRagAccess: true,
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
  source: 'library',
};

/** The detail `useLibraryGameDetail` left in the cache on a visit made while the game was not in the library. */
const CACHED_CATALOG_VIEW: LibraryGameDetail = {
  ...CACHED_LIBRARY_VIEW,
  libraryEntryId: '',
  source: 'catalog',
};

function notFound(endpoint: string): NotFoundError {
  return new NotFoundError({ message: 'HTTP 404', endpoint });
}

function fault(endpoint: string): ServerError {
  return new ServerError({ message: 'HTTP 500', endpoint });
}

interface Api {
  getGameDetail: Mock;
  getPrivateGame: Mock;
  getSharedGame: Mock;
  addGame: Mock;
}

async function apiMocks(): Promise<Api> {
  const { api } = await import('@/lib/api');
  return {
    getGameDetail: api.library.getGameDetail as Mock,
    getPrivateGame: api.library.getPrivateGame as Mock,
    getSharedGame: api.sharedGames.getById as Mock,
    addGame: api.library.addGame as Mock,
  };
}

/** The server for a catalog game in the user's library. */
async function serveOwned(entry: object = LIBRARY_ENTRY): Promise<Api> {
  const m = await apiMocks();
  m.getGameDetail.mockResolvedValue(entry);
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

/** The server for a private game of the user: the library and the catalog answer 404 for it. */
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

function renderView(queryClient: QueryClient = newQueryClient()) {
  render(
    <QueryClientProvider client={queryClient}>
      <GameDetailView gameId={ID} />
    </QueryClientProvider>,
    { wrapper: ItalianIntl }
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

/** The hero of the catalog page: its title. */
function catalogTitle() {
  return screen.findByRole('heading', { level: 1, name: 'Wingspan' });
}

function openChatTab(): HTMLElement {
  fireEvent.click(screen.getByRole('tab', { name: 'Chat AI' }));
  return screen.getByRole('tabpanel', { name: 'Chat AI' });
}

beforeEach(() => {
  vi.clearAllMocks();
  search.params = new URLSearchParams();
});

describe('/games/[id] — un gioco nella libreria', () => {
  it('goes to the game page, replacing the address', async () => {
    await serveOwned();
    renderView();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/library/${ID}`));
    expect(router.push).not.toHaveBeenCalled();
    // The catalog page does not flash before leaving.
    expect(screen.queryByRole('heading', { level: 1 })).not.toBeInTheDocument();
  });

  it('a game in the wishlist goes there too: /library/[gameId] shows it', async () => {
    await serveOwned({ ...LIBRARY_ENTRY, currentState: 'Wishlist' });
    renderView();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/library/${ID}`));
  });

  it('?vista=catalogo, «Vedi nel catalogo ›» of the game page, keeps the catalog page', async () => {
    search.params = new URLSearchParams('vista=catalogo');
    await serveOwned();
    renderView();

    expect(await catalogTitle()).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('with ?vista=catalogo the chat tab opens the chat of the game page, whatever the gamebooks say', async () => {
    search.params = new URLSearchParams('vista=catalogo');
    await serveOwned();
    renderView();
    await catalogTitle();

    openChatTab();
    expect(screen.getByRole('link', { name: 'Apri la chat' })).toHaveAttribute(
      'href',
      `/library/${ID}/agent`
    );
    expect(screen.queryByRole('button', { name: /Aggiungi/ })).not.toBeInTheDocument();
  });

  it('with ?vista=catalogo «Gioca ora» opens the sheet «Chi gioca?» of the game page, the one way to start a game', async () => {
    search.params = new URLSearchParams('vista=catalogo');
    await serveOwned();
    renderView();
    await catalogTitle();

    fireEvent.click(screen.getByRole('button', { name: 'Gioca ora' }));

    expect(router.push).toHaveBeenCalledWith(`/library/${ID}?play=1`);
  });

  it('with ?vista=catalogo «Nuova partita» of the games tab opens the same sheet', async () => {
    search.params = new URLSearchParams('vista=catalogo');
    await serveOwned();
    renderView();
    await catalogTitle();

    fireEvent.click(screen.getByRole('tab', { name: 'Partite' }));
    fireEvent.click(
      within(screen.getByRole('tabpanel', { name: 'Partite' })).getByRole('button', {
        name: '+ Nuova partita',
      })
    );

    expect(router.push).toHaveBeenCalledWith(`/library/${ID}?play=1`);
  });

  it('with ?vista=catalogo the chat tab does not say «no messages» to a user who has asked questions', async () => {
    // The preview is not a live thread: it never lists the questions, which the game page shows under «Le tue
    // domande». It says where the questions are, which holds with or without them.
    search.params = new URLSearchParams('vista=catalogo');
    await serveOwned({ ...LIBRARY_ENTRY, chatThreadCount: 2 });
    renderView();
    await catalogTitle();

    const panel = openChatTab();
    expect(panel).not.toHaveTextContent('Nessun messaggio');
    expect(panel).toHaveTextContent('Le domande sulle regole si fanno nella chat del gioco.');
  });
});

describe('/games/[id] — un gioco privato', () => {
  it('goes to the page of the private game', async () => {
    await servePrivate();
    renderView();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/library/private/${ID}`));
  });

  it('the private libro game goes to /library/[gameId], which shows it in its own view', async () => {
    const m = await servePrivate();
    m.getPrivateGame.mockResolvedValue({ ...PRIVATE_GAME, title: 'Nanolith' });
    renderView();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/library/${ID}`));
    expect(router.replace).toHaveBeenCalledTimes(1);
  });
});

describe('/games/[id] — un gioco che non è nella libreria', () => {
  it('stays on the catalog page', async () => {
    await serveCatalogOnly();
    renderView();

    expect(await catalogTitle()).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('a library read that failed for another reason says nothing about the library: an error, with «Riprova»', async () => {
    // The catalog page would offer «Aggiungi alla libreria» to a user who may have the game, and the addition
    // would fail. `/library/[gameId]` answers the same read with an error too.
    const m = await serveCatalogOnly();
    m.getGameDetail.mockRejectedValue(fault(`/api/v1/library/games/${ID}`));
    renderView();

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Impossibile caricare il gioco' })
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Aggiungi/ })).not.toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();

    // The library answers again, and says the game is not there: the catalog page.
    m.getGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${ID}`));
    fireEvent.click(screen.getByRole('button', { name: 'Riprova' }));

    expect(await catalogTitle()).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('the chat tab offers «Aggiungi alla libreria» instead of the chat', async () => {
    await serveCatalogOnly();
    renderView();
    await catalogTitle();

    const panel = openChatTab();
    expect(panel).toHaveTextContent('Chiedi alle regole');
    expect(
      within(panel).getByRole('button', { name: '+ Aggiungi alla libreria' })
    ).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Apri la chat' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Apri la chat' })).not.toBeInTheDocument();
  });

  it('the «Aggiungi» of the chat tab and the one of the hero say the same thing', async () => {
    await serveCatalogOnly();
    renderView();
    await catalogTitle();

    openChatTab();
    const labels = screen.getAllByRole('button', { name: /Aggiungi/ }).map(b => b.textContent);
    expect(labels).toEqual(['+ Aggiungi alla libreria', '+ Aggiungi alla libreria']);
  });

  it('after adding it, goes to the game page, which reads the new detail', async () => {
    const m = await serveCatalogOnly();
    m.addGame.mockImplementation(async () => {
      // From now on the server has the game in the library.
      m.getGameDetail.mockResolvedValue(LIBRARY_ENTRY);
      return { id: ENTRY_ID };
    });
    const { queryClient } = renderView();
    await catalogTitle();

    const panel = openChatTab();
    fireEvent.click(within(panel).getByRole('button', { name: '+ Aggiungi alla libreria' }));

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/library/${ID}`));
    expect(m.addGame).toHaveBeenCalledTimes(1);
    expect(m.addGame.mock.calls[0]?.[0]).toBe(ID);
    expect(router.push).not.toHaveBeenCalled();
    // The detail was read again after the addition: /library/[gameId] finds the game in the library.
    await waitFor(() =>
      expect(
        queryClient.getQueryData<LibraryGameDetail>(libraryKeys.gameDetail(ID))?.libraryEntryId
      ).toBe(ENTRY_ID)
    );
    expect(m.getGameDetail).toHaveBeenCalledTimes(2);
  });
});

describe('/games/[id] — la cache di una visita di prima', () => {
  // The user opened the game page when the game was in the library (the library view stayed in the cache), removed it,
  // and opened /games/X. `/library/[gameId]` sends the games outside the library here: deciding on the cache would
  // bounce the two pages.
  it('does not send the user away on an old answer: it reads again, and stays on the catalog', async () => {
    const m = await serveCatalogOnly();
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.gameDetail(ID), CACHED_LIBRARY_VIEW);

    renderView(queryClient);

    expect(await catalogTitle()).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
    // Read again once, not once more after the answer came.
    expect(m.getGameDetail).toHaveBeenCalledTimes(1);
  });

  it('sends the user to the game page only once the answer read now says so', async () => {
    const m = await serveOwned();
    const entry = deferred<typeof LIBRARY_ENTRY>();
    m.getGameDetail.mockReturnValue(entry.promise);
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.gameDetail(ID), CACHED_LIBRARY_VIEW);

    renderView(queryClient);

    await waitFor(() => expect(m.getGameDetail).toHaveBeenCalledTimes(1));
    expect(router.replace).not.toHaveBeenCalled();
    expect(screen.queryByRole('heading', { level: 1 })).not.toBeInTheDocument();

    await act(async () => entry.resolve(LIBRARY_ENTRY));

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/library/${ID}`));
    expect(m.getGameDetail).toHaveBeenCalledTimes(1);
  });

  it('reads a game outside the library again, and stays when the answer agrees', async () => {
    const m = await serveCatalogOnly();
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.gameDetail(ID), CACHED_CATALOG_VIEW);

    renderView(queryClient);

    expect(await catalogTitle()).toBeInTheDocument();
    expect(m.getGameDetail).toHaveBeenCalledTimes(1);
    expect(router.replace).not.toHaveBeenCalled();
  });

  // The cache said «not in the library» about a game the user has added since, from a path that does not invalidate
  // the detail (the add-game sheet, onboarding, the wizard). The app does not reread on mount.
  it('a game added since the cached answer goes to the game page', async () => {
    await serveOwned();
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.gameDetail(ID), CACHED_CATALOG_VIEW);

    renderView(queryClient);

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/library/${ID}`));
    expect(screen.queryByRole('button', { name: /Aggiungi/ })).not.toBeInTheDocument();
  });

  it('a rereading that fails everywhere verifies nothing: the error, and the user stays', async () => {
    const m = await apiMocks();
    m.getGameDetail.mockRejectedValue(fault(`/api/v1/library/games/${ID}`));
    m.getSharedGame.mockRejectedValue(fault(`/api/v1/shared-games/${ID}`));
    m.getPrivateGame.mockRejectedValue(fault(`/api/v1/private-games/${ID}`));
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.gameDetail(ID), CACHED_LIBRARY_VIEW);

    renderView(queryClient);

    await waitFor(() => expect(m.getGameDetail).toHaveBeenCalledTimes(1));
    expect(
      await screen.findByRole('heading', { level: 1, name: 'Impossibile caricare il gioco' })
    ).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });

  // The library read fails and the catalog answers: `useLibraryGameDetail` keeps the entry the library confirmed
  // before (`keepConfirmedLibraryEntry`) instead of turning the game into one outside the library, and the read
  // counts as done. The game page shows that same entry from the cache, so the user is sent there: no bounce.
  it('a rereading where only the library fails keeps the confirmed entry: the game page, which shows it', async () => {
    const m = await serveOwned();
    m.getGameDetail.mockRejectedValue(fault(`/api/v1/library/games/${ID}`));
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.gameDetail(ID), CACHED_LIBRARY_VIEW);

    renderView(queryClient);

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/library/${ID}`));
    expect(m.getGameDetail).toHaveBeenCalledTimes(1);
    expect(
      queryClient.getQueryData<LibraryGameDetail>(libraryKeys.gameDetail(ID))?.libraryEntryId
    ).toBe(ENTRY_ID);
  });
});

describe('/games/[id] — il titolo della scheda (#5357)', () => {
  // The tab said the generic title of the app on the catalog page: a screen reader arriving there heard nothing of the
  // game. The title says the catalog, since the game page of the same game says only the game's name.
  it('names the game and the catalog', async () => {
    await serveCatalogOnly();
    renderView();

    expect(await catalogTitle()).toBeInTheDocument();
    expect(document.title).toBe('Wingspan · Catalogo · MeepleAI');
  });

  it('?vista=catalogo of a game in the library names the catalog too', async () => {
    search.params = new URLSearchParams('vista=catalogo');
    await serveOwned();
    renderView();

    expect(await catalogTitle()).toBeInTheDocument();
    expect(document.title).toBe('Wingspan · Catalogo · MeepleAI');
  });

  it('says the game is loading while it is read', async () => {
    const m = await serveCatalogOnly();
    const shared = deferred<typeof SHARED_GAME>();
    m.getSharedGame.mockReturnValue(shared.promise);
    renderView();

    await waitFor(() => expect(document.title).toBe('Caricamento gioco — MeepleAI'));

    await act(async () => shared.resolve(SHARED_GAME));
    await waitFor(() => expect(document.title).toBe('Wingspan · Catalogo · MeepleAI'));
  });

  it('says the game is loading while an answer from the cache is read again', async () => {
    const m = await serveCatalogOnly();
    const entry = deferred<never>();
    m.getGameDetail.mockReturnValue(entry.promise);
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.gameDetail(ID), CACHED_CATALOG_VIEW);

    renderView(queryClient);

    await waitFor(() => expect(m.getGameDetail).toHaveBeenCalledTimes(1));
    expect(document.title).toBe('Caricamento gioco — MeepleAI');
  });

  it('a game going to its own page is loading until it leaves: that page names it', async () => {
    await serveOwned();
    renderView();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/library/${ID}`));
    expect(document.title).toBe('Caricamento gioco — MeepleAI');
  });

  it('says the game did not load when the read failed', async () => {
    const m = await serveCatalogOnly();
    m.getGameDetail.mockRejectedValue(fault(`/api/v1/library/games/${ID}`));
    renderView();

    await screen.findByRole('heading', { level: 1, name: 'Impossibile caricare il gioco' });
    expect(document.title).toBe('Il gioco non si è caricato — MeepleAI');
  });

  it('says the game was not found when nothing has it', async () => {
    const m = await serveCatalogOnly();
    m.getSharedGame.mockRejectedValue(notFound(`/api/v1/shared-games/${ID}`));
    renderView();

    await screen.findByRole('heading', { level: 1, name: 'Gioco non trovato' });
    expect(document.title).toBe('Gioco non trovato — MeepleAI');
  });

  it('says what the page shows under ?state=, not the game it has read', async () => {
    search.params = new URLSearchParams('state=not-found');
    await serveCatalogOnly();
    const { queryClient } = renderView();

    // The game read: the page has it, and shows what `?state=` says.
    await waitFor(() =>
      expect(queryClient.getQueryData(libraryKeys.gameDetail(ID))).toMatchObject({
        gameTitle: 'Wingspan',
      })
    );
    expect(
      screen.getByRole('heading', { level: 1, name: 'Gioco non trovato' })
    ).toBeInTheDocument();
    expect(document.title).toBe('Gioco non trovato — MeepleAI');
  });

  it('takes its title away when the page goes', async () => {
    await serveCatalogOnly();
    document.title = 'MeepleAI - AI-Powered Board Game Rules Assistant';
    const { unmount } = render(
      <QueryClientProvider client={newQueryClient()}>
        <GameDetailView gameId={ID} />
      </QueryClientProvider>,
      { wrapper: ItalianIntl }
    );
    await catalogTitle();

    unmount();

    expect(document.title).toBe('MeepleAI - AI-Powered Board Game Rules Assistant');
  });
});
