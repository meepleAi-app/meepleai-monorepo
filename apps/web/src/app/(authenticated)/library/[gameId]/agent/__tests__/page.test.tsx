/**
 * @vitest-environment jsdom
 *
 * `/library/[gameId]/agent` — la chat del gioco a tutta pagina (#5315, decisione 10 del piano), fino alla chat per
 * gioco della tappa 3. Prima reindirizzava a `?tab=aiChat`, la scheda della vecchia pagina; ora è la chat di oggi
 * (`GameChatTab`), con un titolo e il ritorno alla pagina del gioco. Ci portano «Chiedi alle regole» della pagina del
 * gioco e il vecchio `?tab=aiChat` delle notifiche: nessun ciclo fra i due.
 *
 * La chat si apre quando lo stato delle regole lo permette (`GET /knowledge-base/{id}/status`, come la pastiglia della
 * fascia): altrimenti la pagina dice perché, come «Chiedi alle regole». Dove porta un id che non è un gioco del catalogo
 * nella libreria lo decide `libraryGameRoute`, come per la pagina del gioco.
 */

import { QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { NotFoundError, ServerError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';

import LibraryGameChatPage from '../page';

const ID = '22222222-2222-4222-8222-222222222222';

const router = vi.hoisted(() => ({
  replace: vi.fn(),
  push: vi.fn(),
  refresh: vi.fn(),
  back: vi.fn(),
  prefetch: vi.fn(),
}));

vi.mock('next/navigation', () => ({
  useParams: () => ({ gameId: ID }),
  useRouter: () => router,
  useSearchParams: () => new URLSearchParams(),
}));

vi.mock('@/lib/api', () => ({
  api: {
    library: { getGameDetail: vi.fn(), getPrivateGame: vi.fn() },
    sharedGames: { getById: vi.fn() },
    knowledgeBase: { getEmbeddingStatus: vi.fn() },
  },
}));

vi.mock('@/lib/api/gamebooks-list', () => ({ fetchUserGamebooks: vi.fn(async () => []) }));

// The chat has its own tests: here only what the page hands it.
vi.mock('@/components/features/game-chat', () => ({
  GameChatTab: ({ gameId, gameTitle }: { gameId: string; gameTitle?: string }) => (
    <div data-testid="game-chat">
      {gameId} · {gameTitle}
    </div>
  ),
}));

const LIBRARY_ENTRY = {
  id: '44444444-4444-4444-8444-444444444444',
  userId: '11111111-1111-4111-8111-111111111111',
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
  gameDescription: null,
  minPlayers: 1,
  maxPlayers: 5,
  playTimeMinutes: 70,
  complexityRating: null,
  averageRating: null,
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
  bggId: null,
  yearPublished: 2019,
  description: null,
  minPlayers: 1,
  maxPlayers: 5,
  playingTimeMinutes: 70,
  minAge: 10,
  complexityRating: null,
  averageRating: null,
  imageUrl: '',
  thumbnailUrl: '',
  coverUrl: null,
  tint: 'Bosco',
  categories: [],
  mechanics: [],
  designers: [],
  publishers: [],
};

const READY = {
  status: 'Completed',
  progress: 100,
  totalChunks: 40,
  processedChunks: 40,
  indexedDocumentCount: 1,
  readinessErrorCode: null,
};
const PROCESSING = {
  ...READY,
  status: 'Embedding',
  indexedDocumentCount: 0,
  readinessErrorCode: 'DOCUMENT_PROCESSING',
};
const MISSING = { ...READY, status: 'Pending', indexedDocumentCount: 0, totalChunks: 0 };

function notFound(endpoint: string): NotFoundError {
  return new NotFoundError({ message: 'HTTP 404', endpoint });
}

interface Api {
  getGameDetail: Mock;
  getPrivateGame: Mock;
  getSharedGame: Mock;
  getEmbeddingStatus: Mock;
}

async function apiMocks(): Promise<Api> {
  const { api } = await import('@/lib/api');
  return {
    getGameDetail: api.library.getGameDetail as Mock,
    getPrivateGame: api.library.getPrivateGame as Mock,
    getSharedGame: api.sharedGames.getById as Mock,
    getEmbeddingStatus: api.knowledgeBase.getEmbeddingStatus as Mock,
  };
}

async function serveOwned(entry: Partial<typeof LIBRARY_ENTRY> = {}): Promise<Api> {
  const m = await apiMocks();
  m.getGameDetail.mockResolvedValue({ ...LIBRARY_ENTRY, ...entry });
  m.getSharedGame.mockResolvedValue(SHARED_GAME);
  m.getPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${ID}`));
  return m;
}

function renderPage() {
  const queryClient = makeQueryClient();
  const defaults = queryClient.getDefaultOptions();
  queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retry: false } });
  render(
    <QueryClientProvider client={queryClient}>
      <LibraryGameChatPage />
    </QueryClientProvider>
  );
}

beforeEach(() => {
  vi.clearAllMocks();
});

describe('/library/[gameId]/agent — la chat del gioco', () => {
  it('with the rules ready: a title, the way back to the game page, and the chat of the game', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockResolvedValue(READY);
    renderPage();

    expect(await screen.findByTestId('game-chat')).toHaveTextContent(`${ID} · Wingspan`);
    expect(
      screen.getByRole('heading', { level: 1, name: 'Chiedi alle regole di Wingspan' })
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Torna a Wingspan/ })).toHaveAttribute(
      'href',
      `/library/${ID}`
    );
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('waits for the rules status before opening the chat', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockReturnValue(new Promise(() => {}));
    renderPage();

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Chiedi alle regole di Wingspan' })
    ).toBeInTheDocument();
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
  });

  it('rules being prepared: it says so, and no chat', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockResolvedValue(PROCESSING);
    renderPage();

    expect(await screen.findByText('Le regole sono in preparazione')).toBeInTheDocument();
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
  });

  it('no rules: it says so, and takes to the upload of the PDF', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockResolvedValue(MISSING);
    renderPage();

    expect(await screen.findByText('Per fare domande servono le regole')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Carica il PDF/ })).toHaveAttribute(
      'href',
      `/library/${ID}/kb`
    );
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
  });

  it('rules locked (possession not declared): it says so, and sends to the game page, where it is declared', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockRejectedValue(notFound(`/api/v1/knowledge-base/${ID}/status`));
    renderPage();

    expect(await screen.findByText('Dichiara di avere il gioco')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Vai alla pagina del gioco/ })).toHaveAttribute(
      'href',
      `/library/${ID}`
    );
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
  });

  it('rules locked for a game in the wishlist: the rules are for who has the game, no declaration offered', async () => {
    const m = await serveOwned({ currentState: 'Wishlist' });
    m.getEmbeddingStatus.mockRejectedValue(notFound(`/api/v1/knowledge-base/${ID}/status`));
    renderPage();

    expect(await screen.findByText('Le regole sono di chi ha il gioco')).toBeInTheDocument();
    expect(screen.queryByText('Dichiara di avere il gioco')).not.toBeInTheDocument();
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
  });

  it('a fault on the rules status (500): the chat, which says it if it cannot answer', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockRejectedValue(
      new ServerError({ message: 'HTTP 500', endpoint: `/api/v1/knowledge-base/${ID}/status` })
    );
    renderPage();

    // The hook asks a fault once more before giving up (useGameRulesStatus): the chat comes after the second answer.
    expect(await screen.findByTestId('game-chat', {}, { timeout: 4000 })).toBeInTheDocument();
    expect(m.getEmbeddingStatus).toHaveBeenCalledTimes(2);
  });
});

describe('/library/[gameId]/agent — un id che non è un gioco del catalogo nella libreria', () => {
  it('a catalog game not in the library goes to its catalog page', async () => {
    const m = await apiMocks();
    m.getGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${ID}`));
    m.getSharedGame.mockResolvedValue(SHARED_GAME);
    m.getPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${ID}`));
    renderPage();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/games/${ID}`));
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
  });

  it('a private game goes to its page, where its chat is', async () => {
    const m = await apiMocks();
    m.getGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${ID}`));
    m.getSharedGame.mockRejectedValue(notFound(`/api/v1/shared-games/${ID}`));
    m.getPrivateGame.mockResolvedValue({
      id: ID,
      ownerId: '11111111-1111-4111-8111-111111111111',
      source: 'Manual',
      bggId: null,
      title: 'Il gioco di Marco',
      minPlayers: 2,
      maxPlayers: 6,
      createdAt: '2026-12-01T10:00:00Z',
      tint: 'Terracotta',
    });
    renderPage();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/library/private/${ID}`));
  });

  it('the libro game goes back to its own view, as before', async () => {
    await serveOwned({ gameTitle: 'Nanolith' });
    renderPage();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/library/${ID}`));
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
  });

  it('an id that is nowhere: «not found»', async () => {
    const m = await apiMocks();
    m.getGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${ID}`));
    m.getSharedGame.mockRejectedValue(notFound(`/api/v1/shared-games/${ID}`));
    m.getPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${ID}`));
    renderPage();

    expect(await screen.findByText('Gioco non trovato')).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });
});
