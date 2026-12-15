/**
 * @vitest-environment jsdom
 *
 * `/library/[gameId]/agent` — la chat del gioco (#5367, tappa 3 di #5297, compito C20; D8, D13). Una chat per gioco,
 * uguale su telefono e desktop: la rotta legge dove porta l'id (`libraryGameRoute`), compone il modello del gioco e
 * monta `GameChatPage`, che legge lo stato delle regole e sceglie fra lo scheletro, il cancello e la chat.
 *
 * - Un gioco del catalogo nella libreria, anche il librogame, monta la chat. Il librogame non torna alla sua vista.
 * - Un gioco privato va alla sua chat (`/library/private/[id]/agent`), con la conversazione che chiede l'indirizzo.
 * - Un gioco del catalogo fuori dalla libreria va al catalogo; un id che non c'è, o una lettura guasta, come la pagina
 *   del gioco.
 * - `?thread=` riapre quel thread, `?new=1` apre una conversazione nuova; senza, l'ultima. Quando la chat non mostra
 *   più ciò che l'indirizzo chiedeva, la rotta lo ripulisce.
 *
 * La chat è quella vera, come `useGameRulesStatus` (che C21 prova sulla stessa pagina): solo il client (`@/lib/api`) è
 * finto, e il visore del PDF, che la chat non apre qui.
 */

import { QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { renderWithIntl } from '@/__tests__/fixtures/common-fixtures';
import { gameRulesStatusKeys } from '@/hooks/queries/useGameRulesStatus';
import { NotFoundError, ServerError } from '@/lib/api/core/errors';
import type { ChatThreadDto } from '@/lib/api/schemas/chat.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import LibraryGameDetailLayout from '../../layout';
import LibraryGameChatPage from '../page';

const ID = '22222222-2222-4222-8222-222222222222';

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
  // Per il layout della rotta, che dà il titolo della scheda: la pagina sotto `/library/[gameId]` è la chat.
  useSelectedLayoutSegments: () => ['agent'],
}));

vi.mock('@/lib/api', () => ({
  api: {
    library: { getGameDetail: vi.fn(), getPrivateGame: vi.fn(), declareOwnership: vi.fn() },
    sharedGames: { getById: vi.fn() },
    knowledgeBase: { getEmbeddingStatus: vi.fn(), submitKbFeedback: vi.fn() },
    chat: {
      getThreadsByGame: vi.fn(),
      getThreadById: vi.fn(),
      createThread: vi.fn(),
      switchThreadAgent: vi.fn(),
      updateThreadTitle: vi.fn(),
      deleteThread: vi.fn(),
    },
    documents: { getDocumentsByGame: vi.fn() },
  },
}));

vi.mock('@/lib/api/gamebooks-list', () => ({ fetchUserGamebooks: vi.fn(async () => []) }));

vi.mock('@/components/layout/Toast', () => ({
  toast: { success: vi.fn(), error: vi.fn() },
}));

// La pagina del manuale si apre da un riferimento: qui nessuno la apre, e react-pdf non entra nel test.
vi.mock('@/components/pdf/PdfInlineViewer', () => ({
  usePdfDocument: () => ({ load: { status: 'loading' }, retry: () => undefined }),
  PdfPageCanvas: () => null,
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

const PRIVATE_GAME = {
  id: ID,
  ownerId: '11111111-1111-4111-8111-111111111111',
  source: 'Manual',
  bggId: null,
  title: 'Il gioco di Marco',
  minPlayers: 2,
  maxPlayers: 6,
  createdAt: '2026-12-01T10:00:00Z',
  tint: 'Terracotta',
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

const QUESTION = 'Quante uova posso tenere in mano?';
const ANSWER = 'Al massimo cinque.';

/** Una conversazione salvata dal server: una domanda e la sua risposta. */
function conversation(id: string, question: string, answer: string): ChatThreadDto {
  const message = (backendMessageId: string, role: 'user' | 'assistant', content: string) => ({
    backendMessageId,
    role,
    content,
    timestamp: '2026-12-14T10:00:00Z',
    isDeleted: false,
    references: [],
  });
  return {
    id,
    gameId: ID,
    privateGameId: null,
    agentId: null,
    agentType: 'auto',
    title: null,
    createdAt: '2026-12-14T09:00:00Z',
    lastMessageAt: '2026-12-14T10:00:00Z',
    messageCount: 2,
    messages: [message(`${id}-q`, 'user', question), message(`${id}-a`, 'assistant', answer)],
  };
}

function notFound(endpoint: string): NotFoundError {
  return new NotFoundError({ message: 'HTTP 404', endpoint });
}

interface Api {
  getGameDetail: Mock;
  getPrivateGame: Mock;
  getSharedGame: Mock;
  getEmbeddingStatus: Mock;
  getThreadsByGame: Mock;
  getThreadById: Mock;
}

async function apiMocks(): Promise<Api> {
  const { api } = await import('@/lib/api');
  return {
    getGameDetail: api.library.getGameDetail as Mock,
    getPrivateGame: api.library.getPrivateGame as Mock,
    getSharedGame: api.sharedGames.getById as Mock,
    getEmbeddingStatus: api.knowledgeBase.getEmbeddingStatus as Mock,
    getThreadsByGame: api.chat.getThreadsByGame as Mock,
    getThreadById: api.chat.getThreadById as Mock,
  };
}

/** Il gioco del catalogo è nella libreria. */
async function serveOwned(entry: Partial<typeof LIBRARY_ENTRY> = {}): Promise<Api> {
  const m = await apiMocks();
  m.getGameDetail.mockResolvedValue({ ...LIBRARY_ENTRY, ...entry });
  m.getSharedGame.mockResolvedValue(SHARED_GAME);
  m.getPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${ID}`));
  return m;
}

/** L'id è un gioco privato dell'utente: la libreria e il catalogo non lo conoscono. */
async function servePrivate(): Promise<Api> {
  const m = await apiMocks();
  m.getGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${ID}`));
  m.getSharedGame.mockRejectedValue(notFound(`/api/v1/shared-games/${ID}`));
  m.getPrivateGame.mockResolvedValue(PRIVATE_GAME);
  return m;
}

/** Il client dei test: i default di produzione, senza ritentativi. */
function makeTestQueryClient() {
  const queryClient = makeQueryClient();
  const defaults = queryClient.getDefaultOptions();
  queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retry: false } });
  return queryClient;
}

function renderPage(queryClient = makeTestQueryClient()) {
  const { unmount } = render(
    <QueryClientProvider client={queryClient}>
      <LibraryGameChatPage />
    </QueryClientProvider>
  );
  return { user: userEvent.setup(), unmount };
}

beforeEach(async () => {
  vi.clearAllMocks();
  search.params = new URLSearchParams();
  const m = await apiMocks();
  const { api } = await import('@/lib/api');
  m.getThreadsByGame.mockResolvedValue([]);
  m.getThreadById.mockImplementation(async (threadId: string) => {
    throw notFound(`/api/v1/chat-threads/${threadId}`);
  });
  (api.documents.getDocumentsByGame as Mock).mockResolvedValue([]);
});

describe('/library/[gameId]/agent — la chat del gioco', () => {
  it('un gioco della libreria monta la chat del gioco', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockResolvedValue(READY);
    renderPage();

    const chat = await screen.findByTestId('game-chat');
    expect(chat).toHaveAttribute('data-tint', 'Bosco');
    expect(screen.getByRole('heading', { level: 1, name: 'Wingspan' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Torna a Wingspan' })).toHaveAttribute(
      'href',
      `/library/${ID}`
    );
    expect(screen.queryByTestId('game-chat-rules-gate')).not.toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('mentre legge lo stato delle regole: lo scheletro, senza chat né cancello', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockReturnValue(new Promise(() => {}));
    renderPage();

    // Lo scheletro della rotta (lettura del gioco) ha lo stesso testo di quello di GameChatPage:
    // la precondizione è che le regole siano state chieste, cioè che GameChatPage sia montata
    // e ancora in attesa. Senza questa attesa le due assenze varrebbero anche a pagina non montata.
    await waitFor(() => expect(m.getEmbeddingStatus).toHaveBeenCalledWith(ID));
    expect(screen.getByText('Caricamento della chat…')).toBeInTheDocument();
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
    expect(screen.queryByTestId('game-chat-rules-gate')).not.toBeInTheDocument();
  });

  it('regole non pronte: monta il cancello delle regole', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockResolvedValue(PROCESSING);
    renderPage();

    expect(await screen.findByTestId('game-chat-rules-gate')).toBeInTheDocument();
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
  });

  it('un gioco nella lista dei desideri: il cancello dice che le regole sono di chi ha il gioco', async () => {
    const m = await serveOwned({ currentState: 'Wishlist' });
    m.getEmbeddingStatus.mockRejectedValue(notFound(`/api/v1/knowledge-base/${ID}/status`));
    renderPage();

    expect(await screen.findByTestId('game-chat-rules-gate')).toBeInTheDocument();
    expect(
      screen.getByRole('heading', { level: 1, name: 'Wingspan' }).nextElementSibling
    ).toHaveTextContent('Solo per chi ha il gioco');
  });

  it('il librogame monta la chat e non torna alla sua vista', async () => {
    const m = await serveOwned({ gameTitle: 'Nanolith' });
    m.getEmbeddingStatus.mockResolvedValue(READY);
    renderPage();

    expect(await screen.findByTestId('game-chat')).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1, name: 'Nanolith' })).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });
});

describe('/library/[gameId]/agent — il titolo della scheda', () => {
  // Un formato solo, quello delle pagine del gioco: «{pagina} · {gioco} · MeepleAI», come i documenti e il segnapunti.
  // Lo dà il layout della rotta; la chat, montata sotto, non ne mette un secondo.
  it('con la chat aperta, il titolo del layout: «{pagina} · {gioco} · MeepleAI»', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockResolvedValue(READY);
    renderWithIntl(
      <QueryClientProvider client={makeTestQueryClient()}>
        <LibraryGameDetailLayout>
          <LibraryGameChatPage />
        </LibraryGameDetailLayout>
      </QueryClientProvider>
    );

    await screen.findByTestId('game-chat');
    expect(document.title).toBe('Ask the rules · Wingspan · MeepleAI');
  });
});

describe('/library/[gameId]/agent — lo stato delle regole', () => {
  it('rilegge lo stato delle regole a ogni apertura, anche con una risposta in cache (#5308)', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockResolvedValue(READY);
    // Una lettura di un'altra pagina è già in cache: la chat si apre su di lei, e non per questo la tiene per buona.
    const queryClient = makeTestQueryClient();
    queryClient.setQueryData(gameRulesStatusKeys.byGame(ID), READY);

    const first = renderPage(queryClient);
    expect(await screen.findByTestId('game-chat')).toBeInTheDocument();
    await waitFor(() => expect(m.getEmbeddingStatus).toHaveBeenCalledTimes(1));
    expect(m.getEmbeddingStatus).toHaveBeenCalledWith(ID);

    first.unmount();
    renderPage(queryClient);
    expect(await screen.findByTestId('game-chat')).toBeInTheDocument();
    await waitFor(() => expect(m.getEmbeddingStatus).toHaveBeenCalledTimes(2));
  });
});

describe('/library/[gameId]/agent — quale conversazione si apre', () => {
  it('senza parametri riapre l’ultima conversazione', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockResolvedValue(READY);
    m.getThreadsByGame.mockResolvedValue([conversation('t1', QUESTION, ANSWER)]);
    renderPage();

    expect(await screen.findByRole('article', { name: 'Domanda' })).toHaveTextContent(QUESTION);
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('?thread= apre quel thread', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockResolvedValue(READY);
    m.getThreadsByGame.mockResolvedValue([conversation('t1', QUESTION, ANSWER)]);
    m.getThreadById.mockResolvedValue(conversation('t2', 'Come si vince?', 'Coi punti.'));
    search.params = new URLSearchParams('thread=t2');
    renderPage();

    expect(await screen.findByRole('article', { name: 'Domanda' })).toHaveTextContent(
      'Come si vince?'
    );
    expect(screen.queryByText(QUESTION)).not.toBeInTheDocument();
    expect(m.getThreadById).toHaveBeenCalledWith('t2');
  });

  it('?new=1 apre una conversazione nuova', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockResolvedValue(READY);
    m.getThreadsByGame.mockResolvedValue([conversation('t1', QUESTION, ANSWER)]);
    search.params = new URLSearchParams('new=1');
    renderPage();

    expect(await screen.findByText('Cosa vuoi sapere su Wingspan?')).toBeInTheDocument();
    expect(screen.queryByRole('article', { name: 'Domanda' })).not.toBeInTheDocument();
    expect(screen.queryByText(QUESTION)).not.toBeInTheDocument();
  });

  it('quando la chat non mostra più ciò che l’indirizzo chiedeva, la rotta lo ripulisce', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockResolvedValue(READY);
    m.getThreadById.mockResolvedValue(conversation('t1', QUESTION, ANSWER));
    search.params = new URLSearchParams('thread=t1');
    const { user } = renderPage();
    await screen.findByRole('article', { name: 'Domanda' });
    expect(router.replace).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: 'Menu della conversazione' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Nuova conversazione' }));

    await waitFor(() => expect(router.replace).toHaveBeenCalledTimes(1));
    expect(router.replace).toHaveBeenCalledWith(`/library/${ID}/agent`, { scroll: false });
  });
});

describe('/library/[gameId]/agent — un id che non è un gioco del catalogo nella libreria', () => {
  it('un gioco del catalogo fuori dalla libreria va al catalogo', async () => {
    const m = await apiMocks();
    m.getGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${ID}`));
    m.getSharedGame.mockResolvedValue(SHARED_GAME);
    m.getPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${ID}`));
    renderPage();

    await waitFor(() => expect(router.replace).toHaveBeenCalledWith(`/games/${ID}`));
    expect(router.replace).toHaveBeenCalledTimes(1);
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
  });

  it('un id privato va alla sua chat, col thread', async () => {
    await servePrivate();
    search.params = new URLSearchParams('thread=t1');
    renderPage();

    await waitFor(() =>
      expect(router.replace).toHaveBeenCalledWith(`/library/private/${ID}/agent?thread=t1`)
    );
    expect(router.replace).toHaveBeenCalledTimes(1);
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
  });

  it('un id privato con ?new=1 va alla sua chat nuova', async () => {
    await servePrivate();
    search.params = new URLSearchParams('new=1');
    renderPage();

    await waitFor(() =>
      expect(router.replace).toHaveBeenCalledWith(`/library/private/${ID}/agent?new=1`)
    );
  });

  it('un id privato senza parametri va alla sua chat, senza parametri', async () => {
    await servePrivate();
    renderPage();

    await waitFor(() =>
      expect(router.replace).toHaveBeenCalledWith(`/library/private/${ID}/agent`)
    );
  });

  it('non trovato: lo dice come la pagina del gioco, senza rimandare altrove', async () => {
    const m = await apiMocks();
    m.getGameDetail.mockRejectedValue(notFound(`/api/v1/library/games/${ID}`));
    m.getSharedGame.mockRejectedValue(notFound(`/api/v1/shared-games/${ID}`));
    m.getPrivateGame.mockRejectedValue(notFound(`/api/v1/private-games/${ID}`));
    renderPage();

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Gioco non trovato' })
    ).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('guasto: lo dice come la pagina del gioco, e «Riprova» rilegge e apre la chat', async () => {
    const m = await serveOwned();
    m.getEmbeddingStatus.mockResolvedValue(READY);
    // La libreria risponde 500 e il catalogo sì: nessuno dice che il gioco non è nella libreria.
    m.getGameDetail.mockRejectedValueOnce(
      new ServerError({ message: 'HTTP 500', endpoint: `/api/v1/library/games/${ID}` })
    );
    const { user } = renderPage();

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Il gioco non si è caricato' })
    ).toBeInTheDocument();
    expect(screen.queryByText('Gioco non trovato')).not.toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: 'Riprova' }));
    expect(await screen.findByTestId('game-chat')).toBeInTheDocument();
  });
});
