/**
 * @vitest-environment jsdom
 *
 * `/library/private/[id]/agent` — la chat di un gioco privato (#5367, tappa 3 di #5297, compito C20; D8). La stessa chat
 * del gioco del catalogo, con la testata nella tinta del gioco privato (Terracotta senza copertina) e il suo titolo.
 *
 * La rotta vera sopra React Query vero (`makeQueryClient`, i default dell'app) e il client finto (`@/lib/api`), che
 * risponde come il server: un 404 è un `NotFoundError`, il gioco privato di un altro utente un `ForbiddenError`. La
 * lettura e la verifica della cache sono quelle di `/library/private/[id]`: un id che non è un gioco privato dell'utente
 * dice «non trovato», un guasto «Riprova», e un «non trovato» rimasto in cache da una visita di prima si rilegge.
 */

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { act, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { renderWithIntl } from '@/__tests__/fixtures/common-fixtures';
import { libraryKeys } from '@/hooks/queries/useLibrary';
import { ForbiddenError, NotFoundError, ServerError } from '@/lib/api/core/errors';
import type { ChatThreadDto } from '@/lib/api/schemas/chat.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import PrivateGameChatPage from '../page';

const ID = '55555555-5555-4555-8555-555555555555';
const ENDPOINT = `/api/v1/private-games/${ID}`;

const router = vi.hoisted(() => ({
  replace: vi.fn(),
  push: vi.fn(),
  refresh: vi.fn(),
  back: vi.fn(),
  prefetch: vi.fn(),
}));
const search = vi.hoisted(() => ({ params: new URLSearchParams() }));

vi.mock('next/navigation', () => ({
  useParams: () => ({ id: ID }),
  useRouter: () => router,
  useSearchParams: () => search.params,
}));

vi.mock('@/lib/api', () => ({
  api: {
    library: { getPrivateGame: vi.fn(), declareOwnership: vi.fn() },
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

vi.mock('@/components/layout/Toast', () => ({
  toast: { success: vi.fn(), error: vi.fn() },
}));

// La pagina del manuale si apre da un riferimento: qui nessuno la apre, e react-pdf non entra nel test.
vi.mock('@/components/pdf/PdfInlineViewer', () => ({
  usePdfDocument: () => ({ load: { status: 'loading' }, retry: () => undefined }),
  PdfPageCanvas: () => null,
}));

const PRIVATE_GAME = {
  id: ID,
  ownerId: '11111111-1111-4111-8111-111111111111',
  source: 'Manual',
  bggId: null,
  title: 'Il gioco di Marco',
  minPlayers: 2,
  maxPlayers: 6,
  playingTimeMinutes: 45,
  description: null,
  imageUrl: null,
  thumbnailUrl: null,
  createdAt: '2026-12-01T10:00:00Z',
  // Il colore che il server dà a un gioco privato, che non ha copertina.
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
/** Nessun PDF caricato: le regole da caricare. */
const NO_RULES = {
  status: 'Pending',
  progress: 0,
  totalChunks: 0,
  processedChunks: 0,
  indexedDocumentCount: 0,
  readinessErrorCode: null,
};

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
    privateGameId: ID,
    agentId: null,
    agentType: 'auto',
    title: null,
    createdAt: '2026-12-14T09:00:00Z',
    lastMessageAt: '2026-12-14T10:00:00Z',
    messageCount: 2,
    messages: [message(`${id}-q`, 'user', question), message(`${id}-a`, 'assistant', answer)],
  };
}

interface Api {
  getPrivateGame: Mock;
  getEmbeddingStatus: Mock;
  getThreadsByGame: Mock;
  getThreadById: Mock;
}

async function apiMocks(): Promise<Api> {
  const { api } = await import('@/lib/api');
  return {
    getPrivateGame: api.library.getPrivateGame as Mock,
    getEmbeddingStatus: api.knowledgeBase.getEmbeddingStatus as Mock,
    getThreadsByGame: api.chat.getThreadsByGame as Mock,
    getThreadById: api.chat.getThreadById as Mock,
  };
}

function newQueryClient(): QueryClient {
  const queryClient = makeQueryClient();
  const defaults = queryClient.getDefaultOptions();
  queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retry: false } });
  return queryClient;
}

function renderPage(queryClient: QueryClient = newQueryClient()) {
  renderWithIntl(
    <QueryClientProvider client={queryClient}>
      <PrivateGameChatPage />
    </QueryClientProvider>
  );
  return { user: userEvent.setup() };
}

function notFound(): NotFoundError {
  return new NotFoundError({ message: 'HTTP 404', endpoint: ENDPOINT });
}

function serverFault(): ServerError {
  return new ServerError({ message: 'HTTP 500', endpoint: ENDPOINT });
}

beforeEach(async () => {
  vi.clearAllMocks();
  search.params = new URLSearchParams();
  const { api } = await import('@/lib/api');
  const m = await apiMocks();
  m.getPrivateGame.mockResolvedValue(PRIVATE_GAME);
  m.getEmbeddingStatus.mockResolvedValue(READY);
  m.getThreadsByGame.mockResolvedValue([]);
  m.getThreadById.mockImplementation(async (threadId: string) => {
    throw new NotFoundError({ message: 'HTTP 404', endpoint: `/api/v1/chat-threads/${threadId}` });
  });
  (api.documents.getDocumentsByGame as Mock).mockResolvedValue([]);
});

describe('/library/private/[id]/agent — la chat del gioco privato', () => {
  it('un gioco privato dell’utente monta la chat, con la tinta e il titolo', async () => {
    const m = await apiMocks();
    renderPage();

    const chat = await screen.findByTestId('game-chat');
    expect(chat).toHaveAttribute('data-tint', 'Terracotta');
    expect(
      screen.getByRole('heading', { level: 1, name: 'Il gioco di Marco' })
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Torna a Il gioco di Marco' })).toHaveAttribute(
      'href',
      `/library/private/${ID}`
    );
    // Per un gioco privato l'id del gioco è quello privato, nelle regole come nei thread.
    expect(m.getEmbeddingStatus).toHaveBeenCalledWith(ID);
    expect(m.getThreadsByGame).toHaveBeenCalledWith(ID);
    expect(router.replace).not.toHaveBeenCalled();
  });

  it('mentre legge lo stato delle regole: lo scheletro, senza chat né cancello', async () => {
    const m = await apiMocks();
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

  it('regole da caricare: monta il cancello delle regole, nella tinta del gioco privato', async () => {
    const m = await apiMocks();
    m.getEmbeddingStatus.mockResolvedValue(NO_RULES);
    renderPage();

    const gate = await screen.findByTestId('game-chat-rules-gate');
    expect(gate.closest('[data-tint]')).toHaveAttribute('data-tint', 'Terracotta');
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
  });

  it('un librogame privato monta la chat: nessun rimando alla sua vista', async () => {
    (await apiMocks()).getPrivateGame.mockResolvedValue({ ...PRIVATE_GAME, title: 'Nanolith' });
    renderPage();

    expect(await screen.findByTestId('game-chat')).toBeInTheDocument();
    expect(router.replace).not.toHaveBeenCalled();
  });
});

describe('/library/private/[id]/agent — il titolo della scheda', () => {
  // Lo stesso formato della chat di un gioco del catalogo (il layout di `/library/[gameId]`) e delle altre pagine del
  // gioco: «{pagina} · {gioco} · MeepleAI». Senza il gioco, quello che la pagina dice.
  it('la chat del gioco privato: «{pagina} · {gioco} · MeepleAI»', async () => {
    renderPage();

    await screen.findByTestId('game-chat');
    expect(document.title).toBe('Ask the rules · Il gioco di Marco · MeepleAI');
  });

  it('non trovato: il titolo lo dice', async () => {
    (await apiMocks()).getPrivateGame.mockRejectedValue(notFound());
    renderPage();

    await screen.findByRole('heading', { level: 1, name: 'Gioco non trovato' });
    expect(document.title).toBe('Game not found — MeepleAI');
  });
});

describe('/library/private/[id]/agent — quale conversazione si apre', () => {
  it('senza parametri riapre l’ultima conversazione', async () => {
    (await apiMocks()).getThreadsByGame.mockResolvedValue([
      conversation('t1', 'Come si pesca?', 'Dal mazzo.'),
    ]);
    renderPage();

    expect(await screen.findByRole('article', { name: 'Domanda' })).toHaveTextContent(
      'Come si pesca?'
    );
  });

  it('?thread= apre quel thread', async () => {
    const m = await apiMocks();
    m.getThreadsByGame.mockResolvedValue([conversation('t1', 'Come si pesca?', 'Dal mazzo.')]);
    m.getThreadById.mockResolvedValue(conversation('t2', 'Come si vince?', 'Coi punti.'));
    search.params = new URLSearchParams('thread=t2');
    renderPage();

    expect(await screen.findByRole('article', { name: 'Domanda' })).toHaveTextContent(
      'Come si vince?'
    );
    expect(m.getThreadById).toHaveBeenCalledWith('t2');
  });

  it('?new=1 apre una conversazione nuova', async () => {
    (await apiMocks()).getThreadsByGame.mockResolvedValue([
      conversation('t1', 'Come si pesca?', 'Dal mazzo.'),
    ]);
    search.params = new URLSearchParams('new=1');
    renderPage();

    expect(await screen.findByText('Cosa vuoi sapere su Il gioco di Marco?')).toBeInTheDocument();
    expect(screen.queryByRole('article', { name: 'Domanda' })).not.toBeInTheDocument();
  });

  it('quando la chat non mostra più ciò che l’indirizzo chiedeva, la rotta lo ripulisce', async () => {
    (await apiMocks()).getThreadById.mockResolvedValue(
      conversation('t1', 'Come si pesca?', 'Dal mazzo.')
    );
    search.params = new URLSearchParams('thread=t1');
    const { user } = renderPage();
    await screen.findByRole('article', { name: 'Domanda' });
    expect(router.replace).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: 'Menu della conversazione' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Nuova conversazione' }));

    await waitFor(() => expect(router.replace).toHaveBeenCalledTimes(1));
    expect(router.replace).toHaveBeenCalledWith(`/library/private/${ID}/agent`, {
      scroll: false,
    });
  });
});

describe('/library/private/[id]/agent — un gioco che non si mostra', () => {
  // L'hub di /library non elenca i giochi privati: la strada per tornare indietro è il loro elenco.
  it('non trovato: lo dice, e torna ai giochi privati', async () => {
    (await apiMocks()).getPrivateGame.mockRejectedValue(notFound());
    renderPage();

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Gioco non trovato' })
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Torna ai giochi privati/ })).toHaveAttribute(
      'href',
      '/library/private'
    );
    expect(screen.queryByRole('link', { name: /Torna alla libreria/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Riprova' })).not.toBeInTheDocument();
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
  });

  it('il gioco privato di un altro utente (403) dice «non trovato», non che qualcosa si è rotto', async () => {
    (await apiMocks()).getPrivateGame.mockRejectedValue(
      new ForbiddenError({ message: 'HTTP 403', endpoint: ENDPOINT })
    );
    renderPage();

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Gioco non trovato' })
    ).toBeInTheDocument();
  });

  it('un guasto non è «non trovato»: il gioco non si è caricato, e «Riprova» rilegge', async () => {
    (await apiMocks()).getPrivateGame.mockRejectedValueOnce(serverFault());
    const { user } = renderPage();

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Il gioco non si è caricato' })
    ).toBeInTheDocument();
    expect(screen.queryByText('Gioco non trovato')).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Torna ai giochi privati/ })).toHaveAttribute(
      'href',
      '/library/private'
    );

    await user.click(screen.getByRole('button', { name: 'Riprova' }));
    expect(await screen.findByTestId('game-chat')).toBeInTheDocument();
  });

  it('un «non trovato» rimasto in cache da una visita di prima si rilegge prima di dirlo', async () => {
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.privateGame(ID), null);
    const { getPrivateGame } = await apiMocks();
    renderPage(queryClient);

    expect(await screen.findByTestId('game-chat')).toBeInTheDocument();
    expect(getPrivateGame).toHaveBeenCalledTimes(1);
    expect(screen.queryByText('Gioco non trovato')).not.toBeInTheDocument();
  });

  it('mentre quel «non trovato» si rilegge la pagina carica: non dice ancora niente', async () => {
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.privateGame(ID), null);
    let answer!: (game: typeof PRIVATE_GAME) => void;
    const { getPrivateGame } = await apiMocks();
    getPrivateGame.mockReturnValue(
      new Promise(resolve => {
        answer = resolve;
      })
    );
    renderPage(queryClient);

    await waitFor(() => expect(getPrivateGame).toHaveBeenCalledTimes(1));
    expect(screen.getByText('Caricamento della chat…')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { level: 1 })).not.toBeInTheDocument();

    await act(async () => {
      answer(PRIVATE_GAME);
    });
    expect(await screen.findByTestId('game-chat')).toBeInTheDocument();
  });

  it('una rilettura che fallisce su un «non trovato» in cache dice che non si è caricato', async () => {
    const queryClient = newQueryClient();
    queryClient.setQueryData(libraryKeys.privateGame(ID), null);
    (await apiMocks()).getPrivateGame.mockRejectedValueOnce(serverFault());
    const { user } = renderPage(queryClient);

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Il gioco non si è caricato' })
    ).toBeInTheDocument();
    expect(screen.queryByText('Gioco non trovato')).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Riprova' }));
    expect(await screen.findByTestId('game-chat')).toBeInTheDocument();
  });
});
