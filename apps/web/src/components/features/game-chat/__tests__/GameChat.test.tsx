/**
 * @vitest-environment jsdom
 *
 * GameChat — la chat del gioco, composta (#5367, tappa 3 di #5297, compito C19). Mockup approvato:
 * admin-mockups/design_files/page-game-chat.html.
 *
 * Un'integrazione: i componenti veri, sopra un server finto. `@/lib/api` tiene i thread in una mappa, come li terrebbe
 * il server, e il test ci scrive lo scambio che il server salverebbe a risposta completa (D1). Lo stream è
 * `scripted-qa-stream` (C12), che consegna gli eventi uno alla volta; il PDF della pagina del manuale è finto.
 */

import type { ReactElement } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import {
  createScriptedQaStream,
  settle,
  type ScriptedQaStream,
} from '@/__tests__/fixtures/scripted-qa-stream';
import {
  noResultsLead,
  QA_GENERIC_FAILURE_MESSAGE,
} from '@/components/chat-unified/qaStreamErrors';
import type { GamePageModel } from '@/components/features/game-page/game-page-model';
import { chatThreadKeys } from '@/hooks/queries/chatThreadKeys';
import { gameChatThreadsKey } from '@/hooks/queries/useGameQuestions';
import {
  QA_EVENT_TYPES,
  type QaStreamEvent,
  type QaStreamRequest,
} from '@/lib/api/clients/chatClient';
import { NotFoundError, ServerError } from '@/lib/api/core/errors';
import type {
  ChatThreadDto,
  ChatThreadMessageDto,
  ManualReference,
} from '@/lib/api/schemas/chat.schemas';
import { PdfDocumentDtoSchema } from '@/lib/api/schemas/pdf.schemas';
import type { ThreadSelection } from '@/lib/chat/game-chat-href';
import { makeQueryClient } from '@/lib/queryClient';
import { localTimeOf, TIER_LIMIT_TITLE } from '@/lib/tier-limit';

import { GameChat } from '../GameChat';
import { MANUAL_PANEL_DESKTOP_QUERY } from '../ManualPagePanel';

const fake = vi.hoisted(() => ({
  stream: null as ScriptedQaStream | null,
  useMediaQuery: (_query: string): boolean => false,
}));

const api = vi.hoisted(() => ({
  chat: {
    getThreadsByGame: vi.fn(),
    getThreadById: vi.fn(),
    createThread: vi.fn(),
    switchThreadAgent: vi.fn(),
    updateThreadTitle: vi.fn(),
    deleteThread: vi.fn(),
  },
  knowledgeBase: { submitKbFeedback: vi.fn() },
  documents: { getDocumentsByGame: vi.fn() },
}));

vi.mock('@/lib/api', () => ({ api }));

vi.mock('@/lib/api/clients/chatClient', async importOriginal => ({
  ...(await importOriginal<typeof import('@/lib/api/clients/chatClient')>()),
  qaStream: (request: QaStreamRequest, signal?: AbortSignal) => {
    if (!fake.stream) throw new Error('scripted qaStream non preparato');
    return fake.stream.qaStream(request, signal);
  },
}));

vi.mock('@/hooks/useMediaQuery', () => ({
  useMediaQuery: (query: string) => fake.useMediaQuery(query),
}));

vi.mock('@/components/pdf/PdfInlineViewer', async () => {
  const React = await import('react');
  return {
    usePdfDocument: () => ({
      load: { status: 'ready', blob: new Blob(['%PDF']) },
      retry: () => undefined,
    }),
    PdfPageCanvas: (props: {
      onDocumentLoad: (numPages: number) => void;
      onPageSize?: (size: { width: number; height: number }) => void;
    }) => {
      React.useEffect(() => {
        props.onDocumentLoad(20);
        props.onPageSize?.({ width: 595, height: 842 });
        // eslint-disable-next-line react-hooks/exhaustive-deps -- si legge una volta, come fa pdfjs a documento aperto
      }, []);
      return <div data-testid="fake-canvas" />;
    },
  };
});

// ---------------------------------------------------------------------------------------------------------------------
// Il gioco, i PDF, i thread
// ---------------------------------------------------------------------------------------------------------------------

const GAME: GamePageModel = {
  kind: 'catalog',
  id: 'g1',
  title: 'Porto Ventoso',
  tint: 'Petrolio',
  coverUrl: null,
  meta: '1–5 giocatori · 70 min',
  description: null,
  specs: [],
  links: {
    chat: '/library/g1/agent',
    upload: '/library/g1/kb',
    documents: '/library/g1/kb',
    catalog: null,
    toolkitSetup: null,
  },
  cover: null,
  ownership: 'declarable',
};

const PDF_A = '3f2b8c1e-5a4d-4e6f-8a9b-0c1d2e3f4a5b';

const DOCUMENTS = [
  PdfDocumentDtoSchema.parse({
    id: PDF_A,
    gameId: 'g1',
    fileName: 'Regolamento (IT)',
    filePath: 'pdfs/regolamento.pdf',
    fileSizeBytes: 1024,
    uploadedAt: '2026-12-01T10:00:00Z',
    processedAt: '2026-12-01T10:05:00Z',
    pageCount: 20,
  }),
];

const Q1 = 'Quante carte merce posso tenere a fine round?';
const A1 = 'Al massimo cinque. A fine round scarti quelle in più.';
const FIRST_STARTING_QUESTION = 'Come si prepara una partita a Porto Ventoso?';

function message(
  backendMessageId: string,
  role: 'user' | 'assistant',
  content: string,
  references: ManualReference[] = []
): ChatThreadMessageDto {
  return {
    backendMessageId,
    role,
    content,
    timestamp: '2026-12-14T10:00:00Z',
    isDeleted: false,
    references,
  };
}

function thread(
  id: string,
  messages: ChatThreadMessageDto[],
  overrides: Partial<ChatThreadDto> = {}
): ChatThreadDto {
  return {
    id,
    gameId: 'g1',
    privateGameId: null,
    agentId: null,
    agentType: 'auto',
    title: null,
    createdAt: '2026-12-14T09:00:00Z',
    lastMessageAt: messages.length > 0 ? '2026-12-14T10:00:00Z' : null,
    messageCount: messages.length,
    messages,
    ...overrides,
  };
}

/** Una conversazione con una domanda e la sua risposta, che rimanda a pagina 9 del regolamento. */
function savedConversation(id = 't1', overrides: Partial<ChatThreadDto> = {}): ChatThreadDto {
  return thread(
    id,
    [
      message(`${id}-q1`, 'user', Q1),
      message(`${id}-a1`, 'assistant', A1, [{ pdfId: PDF_A, page: 9 }]),
    ],
    overrides
  );
}

/** I thread come li tiene il server, per id. */
let server: Map<string, ChatThreadDto>;
let created: number;

function notFound(threadId: string): NotFoundError {
  return new NotFoundError({ message: 'HTTP 404', endpoint: `/api/v1/chat-threads/${threadId}` });
}

function serverFault(): ServerError {
  return new ServerError({ message: 'Internal server error', endpoint: '/api/v1/chat-threads' });
}

function storeThread(value: ChatThreadDto): ChatThreadDto {
  server.set(value.id, value);
  return value;
}

function updateThread(threadId: string, changes: Partial<ChatThreadDto>): ChatThreadDto {
  const current = server.get(threadId);
  if (!current) throw notFound(threadId);
  return storeThread({ ...current, ...changes });
}

/** Ciò che il server scrive nel thread a risposta completa (D1): la domanda, la risposta, i riferimenti. */
function serverSaves(
  threadId: string,
  question: string,
  answerId: string,
  answer: string,
  references: ManualReference[] = []
): void {
  const current = server.get(threadId);
  if (!current) throw notFound(threadId);
  const messages = [
    ...current.messages,
    message(`${answerId}-question`, 'user', question),
    message(answerId, 'assistant', answer, references),
  ];
  updateThread(threadId, {
    messages,
    messageCount: messages.length,
    lastMessageAt: '2026-12-14T11:00:00Z',
  });
}

// ---------------------------------------------------------------------------------------------------------------------
// Gli eventi dello stream
// ---------------------------------------------------------------------------------------------------------------------

function token(text: string): QaStreamEvent {
  return { type: QA_EVENT_TYPES.TOKEN, data: { token: text } };
}

function complete(fields: {
  answerMessageId?: string;
  references?: ManualReference[];
}): QaStreamEvent {
  return {
    type: QA_EVENT_TYPES.COMPLETE,
    data: { totalTokens: 12, confidence: 0.9, references: [], ...fields },
  };
}

function followUp(questions: readonly string[]): QaStreamEvent {
  return { type: QA_EVENT_TYPES.FOLLOW_UP, data: { questions } };
}

function streamError(errorCode: string, extra: Record<string, unknown> = {}): QaStreamEvent {
  return {
    type: QA_EVENT_TYPES.ERROR,
    data: { errorMessage: `testo del server per ${errorCode}`, errorCode, ...extra },
  };
}

function scripted(): ScriptedQaStream {
  if (!fake.stream) throw new Error('scripted qaStream non preparato');
  return fake.stream;
}

// ---------------------------------------------------------------------------------------------------------------------
// La pagina
// ---------------------------------------------------------------------------------------------------------------------

function viewportIs(desktop: boolean): void {
  fake.useMediaQuery = (query: string) => query === MANUAL_PANEL_DESKTOP_QUERY && desktop;
}

function chat(
  selection: ThreadSelection,
  callbacks: { onAddressConsumed: () => void; onAccessChanged: () => void }
): ReactElement {
  return (
    <GameChat
      game={GAME}
      initialSelection={selection}
      onAddressConsumed={callbacks.onAddressConsumed}
      onAccessChanged={callbacks.onAccessChanged}
    />
  );
}

function renderChat(
  selection: ThreadSelection = { kind: 'latest' },
  client: QueryClient = makeQueryClient()
) {
  const callbacks = { onAddressConsumed: vi.fn(), onAccessChanged: vi.fn() };
  const view = render(
    <QueryClientProvider client={client}>{chat(selection, callbacks)}</QueryClientProvider>
  );
  return { ...view, ...callbacks, client, user: userEvent.setup() };
}

type User = ReturnType<typeof userEvent.setup>;

const questionField = () => screen.getByRole('textbox', { name: 'La tua domanda' });
const answers = () => screen.queryAllByRole('article', { name: 'Risposta' });
const questions = () => screen.queryAllByRole('article', { name: 'Domanda' });
/** Il titolo della conversazione nella testata, sotto il nome del gioco. */
const headerSubtitle = () =>
  screen.getByRole('heading', { level: 1, name: 'Porto Ventoso' }).nextElementSibling;

/** La conversazione aperta è quella con la domanda `question`. */
async function opened(question: string): Promise<void> {
  expect(await screen.findByRole('article', { name: 'Domanda' })).toHaveTextContent(question);
}

/** Scrive e invia una domanda, e aspetta che lo stream sia aperto. */
async function ask(user: User, question: string): Promise<void> {
  const before = scripted().calls.length;
  await user.type(questionField(), question);
  await user.click(screen.getByRole('button', { name: 'Invia la domanda' }));
  await waitFor(() => expect(scripted().calls).toHaveLength(before + 1));
}

async function openMenu(user: User): Promise<HTMLElement> {
  await user.click(screen.getByRole('button', { name: 'Menu della conversazione' }));
  return screen.findByRole('menu');
}

async function chooseInMenu(user: User, item: string): Promise<void> {
  const menu = await openMenu(user);
  await user.click(within(menu).getByRole('menuitem', { name: item }));
}

/** Le letture del thread `threadId` per id fatte finora. */
function readsOf(threadId: string): number {
  return api.chat.getThreadById.mock.calls.filter(([id]) => id === threadId).length;
}

beforeEach(() => {
  // Solo i doppi di questo file: anche i polyfill del setup (`matchMedia`) sono dei `vi.fn`.
  for (const group of Object.values(api)) for (const fn of Object.values(group)) fn.mockReset();
  server = new Map();
  created = 0;
  fake.stream = createScriptedQaStream();
  viewportIs(false);

  api.chat.getThreadsByGame.mockImplementation(async (gameId: string) =>
    [...server.values()].filter(value => value.gameId === gameId)
  );
  api.chat.getThreadById.mockImplementation(async (threadId: string) => {
    const found = server.get(threadId);
    if (!found) throw notFound(threadId);
    return found;
  });
  api.chat.createThread.mockImplementation(
    async ({ gameId, agentType }: { gameId: string; agentType?: string | null }) => {
      created += 1;
      return storeThread(thread(`new-${created}`, [], { gameId, agentType: agentType ?? null }));
    }
  );
  api.chat.switchThreadAgent.mockImplementation(async (threadId: string, agentType: string) =>
    updateThread(threadId, { agentType })
  );
  api.chat.updateThreadTitle.mockImplementation(async (threadId: string, title: string) =>
    updateThread(threadId, { title })
  );
  api.chat.deleteThread.mockImplementation(async (threadId: string) => {
    server.delete(threadId);
  });
  api.knowledgeBase.submitKbFeedback.mockResolvedValue(undefined);
  api.documents.getDocumentsByGame.mockResolvedValue(DOCUMENTS);
});

afterEach(() => {
  vi.useRealTimers();
});

describe('GameChat', () => {
  it('è la chat del gioco nella sua tinta', async () => {
    renderChat();
    const root = await screen.findByTestId('game-chat');
    expect(root).toHaveAttribute('data-tint', 'Petrolio');
  });

  it('si apre sull’ultima conversazione con messaggi, senza creare thread', async () => {
    storeThread(
      thread(
        't-old',
        [message('o1', 'user', 'Una domanda di ieri'), message('o2', 'assistant', 'Sì.')],
        {
          lastMessageAt: '2026-12-13T10:00:00Z',
        }
      )
    );
    storeThread(savedConversation('t-latest', { lastMessageAt: '2026-12-14T10:00:00Z' }));
    // Il più recente, ma vuoto: un primo invio finito in errore lo lascia nel database (D4).
    storeThread(thread('t-empty', [], { createdAt: '2026-12-14T12:00:00Z' }));

    renderChat();

    await opened(Q1);
    expect(screen.getByText(A1)).toBeInTheDocument();
    expect(screen.queryByText('Una domanda di ieri')).not.toBeInTheDocument();
    expect(api.chat.createThread).not.toHaveBeenCalled();
  });

  it('riaprendo una conversazione non c’è «Puoi anche chiedere»: i follow-up non si salvano', async () => {
    storeThread(savedConversation('t1'));
    const client = makeQueryClient();
    const first = renderChat({ kind: 'latest' }, client);
    await opened(Q1);

    await ask(first.user, 'Chi comincia?');
    await act(() => scripted().push(token('Il primo giocatore.')));
    serverSaves('t1', 'Chi comincia?', 'm-2', 'Il primo giocatore.');
    await act(() => scripted().push(complete({ answerMessageId: 'm-2' })));
    await act(() => scripted().push(followUp(['Chi è il primo giocatore?'])));
    await act(() => scripted().end());
    expect(await screen.findByText('Puoi anche chiedere')).toBeInTheDocument();
    first.unmount();

    // Riaperta, la conversazione ha le due risposte salvate, e i follow-up non ci sono più.
    renderChat({ kind: 'latest' }, client);
    expect(await screen.findByText('Il primo giocatore.')).toBeInTheDocument();
    expect(answers()).toHaveLength(2);
    expect(screen.queryByText('Puoi anche chiedere')).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Chi è il primo giocatore?' })
    ).not.toBeInTheDocument();
  });

  it('?thread= apre quella conversazione', async () => {
    storeThread(savedConversation('t-latest', { lastMessageAt: '2026-12-14T12:00:00Z' }));
    storeThread(
      thread(
        't2',
        [message('b1', 'user', 'Come si vince?'), message('b2', 'assistant', 'Coi punti.')],
        {
          lastMessageAt: '2026-12-10T10:00:00Z',
        }
      )
    );

    renderChat({ kind: 'thread', id: 't2' });

    await opened('Come si vince?');
    expect(screen.queryByText(Q1)).not.toBeInTheDocument();
    expect(api.chat.getThreadById).toHaveBeenCalledWith('t2');
    expect(api.chat.getThreadsByGame).not.toHaveBeenCalled();
  });

  it('?thread= di un altro gioco apre l’ultima e consuma l’indirizzo', async () => {
    storeThread(savedConversation('t1'));
    storeThread(
      thread('t-other', [message('x1', 'user', 'Una domanda su un altro gioco')], { gameId: 'g9' })
    );

    const { onAddressConsumed } = renderChat({ kind: 'thread', id: 't-other' });

    await opened(Q1);
    expect(screen.queryByText('Una domanda su un altro gioco')).not.toBeInTheDocument();
    await act(() => settle());
    expect(onAddressConsumed).toHaveBeenCalledTimes(1);
  });

  it('dal primo invio alla risposta: thread creato una volta, riferimenti dopo il Complete', async () => {
    const { user } = renderChat();

    await user.click(await screen.findByRole('button', { name: FIRST_STARTING_QUESTION }));
    await waitFor(() => expect(scripted().calls).toHaveLength(1));
    expect(api.chat.createThread).toHaveBeenCalledTimes(1);
    expect(api.chat.createThread).toHaveBeenCalledWith({ gameId: 'g1', agentType: 'auto' });
    expect(scripted().calls[0].request).toEqual({
      gameId: 'g1',
      query: FIRST_STARTING_QUESTION,
      chatId: 'new-1',
      referencesAttached: true,
    });

    await act(() => scripted().push(token('Metti il porto al centro.')));
    expect(screen.getByText('Metti il porto al centro.')).toBeInTheDocument();
    // Durante la risposta non ci sono riferimenti (D3).
    expect(screen.queryByText('Nel manuale')).not.toBeInTheDocument();

    serverSaves('new-1', FIRST_STARTING_QUESTION, 'm-1', 'Metti il porto al centro.', [
      { pdfId: PDF_A, page: 9 },
    ]);
    await act(() =>
      scripted().push(complete({ answerMessageId: 'm-1', references: [{ pdfId: PDF_A, page: 9 }] }))
    );
    expect(screen.getByRole('button', { name: 'Regolamento (IT) · p. 9' })).toBeInTheDocument();

    await act(() => scripted().end());

    // Il thread riletto ha la risposta salvata: il turno se ne va, e la risposta è a schermo una volta sola.
    await waitFor(() => expect(answers()[0]?.closest('[aria-live]')).toBeNull());
    expect(answers()).toHaveLength(1);
    expect(questions()).toHaveLength(1);
    expect(screen.getByRole('button', { name: 'Regolamento (IT) · p. 9' })).toBeInTheDocument();
    expect(api.chat.createThread).toHaveBeenCalledTimes(1);
  });

  it('riaperta l’ultima conversazione, la risposta resta a schermo quando il turno se ne va', async () => {
    storeThread(savedConversation('t1'));
    const { user } = renderChat();
    await opened(Q1);

    // Dopo la risposta l'elenco del gioco si rilegge: qui quella rilettura non arriva mai.
    api.chat.getThreadsByGame.mockReturnValue(new Promise(() => undefined));
    await ask(user, 'Chi comincia?');
    expect(scripted().calls[0].request).toMatchObject({ chatId: 't1' });
    await act(() => scripted().push(token('Il primo giocatore.')));
    serverSaves('t1', 'Chi comincia?', 'm-2', 'Il primo giocatore.');
    await act(() => scripted().push(complete({ answerMessageId: 'm-2' })));
    await act(() => scripted().end());

    await waitFor(() =>
      expect(screen.getByText('Il primo giocatore.').closest('[aria-live]')).toBeNull()
    );
    expect(answers()).toHaveLength(2);
    expect(api.chat.createThread).not.toHaveBeenCalled();
  });

  // La cache calda è l'arrivo di tutti i giorni: la pagina del gioco ha già letto l'elenco dei thread, con la stessa
  // chiave, e la chat lo rilegge (C11: una domanda fatta altrove deve esserci).
  it('a cache calda apre l’ultima conversazione come la rilegge il server, non quella in cache', async () => {
    const client = makeQueryClient();
    client.setQueryData(gameChatThreadsKey('g1'), [storeThread(savedConversation('tA'))]);
    // Dopo la lettura della pagina del gioco, altrove, una domanda in tB.
    storeThread(
      thread(
        'tB',
        [message('b1', 'user', 'Domanda su B'), message('b2', 'assistant', 'Risposta su B')],
        { lastMessageAt: '2026-12-14T12:00:00Z' }
      )
    );

    renderChat({ kind: 'latest' }, client);

    await waitFor(() =>
      expect(screen.getByRole('article', { name: 'Domanda' })).toHaveTextContent('Domanda su B')
    );
    await act(() => settle());
    expect(screen.getByRole('article', { name: 'Domanda' })).toHaveTextContent('Domanda su B');
    expect(screen.queryByText(Q1)).not.toBeInTheDocument();
    expect(api.chat.getThreadsByGame).toHaveBeenCalledTimes(1);
  });

  it('a cache calda, con l’elenco più vecchio del dettaglio, la risposta salvata non sparisce', async () => {
    // Dalla visita di prima: il dettaglio riletto ha la seconda risposta; l'elenco in cache, invalidato e non riletto, no.
    const client = makeQueryClient();
    client.setQueryData(gameChatThreadsKey('g1'), [storeThread(savedConversation('t1'))]);
    serverSaves('t1', 'Chi comincia?', 'm-2', 'Il primo giocatore.');
    client.setQueryData(chatThreadKeys.detail('t1'), server.get('t1'));
    // Il dettaglio non si rilegge mai: a schermo resta ciò che la chat ha tenuto.
    api.chat.getThreadById.mockReturnValue(new Promise(() => undefined));

    renderChat({ kind: 'latest' }, client);

    expect(await screen.findByText('Il primo giocatore.')).toBeInTheDocument();
    await act(() => settle());
    expect(screen.getByText('Il primo giocatore.')).toBeInTheDocument();
    expect(answers()).toHaveLength(2);
  });

  it('una domanda fatta prima che arrivi l’elenco riletto resta nella sua conversazione', async () => {
    const client = makeQueryClient();
    client.setQueryData(gameChatThreadsKey('g1'), [storeThread(savedConversation('tA'))]);
    storeThread(
      thread(
        'tB',
        [message('b1', 'user', 'Domanda su B'), message('b2', 'assistant', 'Risposta su B')],
        { lastMessageAt: '2026-12-14T12:00:00Z' }
      )
    );
    // L'elenco riletto arriva quando lo dice il test: dopo la domanda, che si fa sulla copia in cache.
    let answerListRead: () => void = () => undefined;
    api.chat.getThreadsByGame.mockImplementationOnce(
      (gameId: string) =>
        new Promise(resolve => {
          answerListRead = () =>
            resolve([...server.values()].filter(value => value.gameId === gameId));
        })
    );
    const { user } = renderChat({ kind: 'latest' }, client);
    await opened(Q1);

    await ask(user, 'Chi comincia?');
    expect(scripted().calls[0].request).toMatchObject({ chatId: 'tA' });
    await act(async () => {
      answerListRead();
      await settle();
    });
    await act(() => scripted().push(token('Il primo giocatore.')));
    serverSaves('tA', 'Chi comincia?', 'm-2', 'Il primo giocatore.');
    await act(() => scripted().push(complete({ answerMessageId: 'm-2' })));
    await act(() => scripted().end());

    await waitFor(() =>
      expect(screen.getByText('Il primo giocatore.').closest('[aria-live]')).toBeNull()
    );
    expect(questions()).toHaveLength(2);
    expect(screen.queryByText('Domanda su B')).not.toBeInTheDocument();
  });

  it('nessun testo del manuale arriva a schermo', async () => {
    const { user } = renderChat();
    await screen.findByRole('button', { name: FIRST_STARTING_QUESTION });

    await ask(user, Q1);
    await act(() =>
      scripted().push({
        type: QA_EVENT_TYPES.CITATIONS,
        data: { citations: [{ text: 'TESTO LETTERALE', source: `PDF:${PDF_A}`, page: 9 }] },
      })
    );
    expect(screen.queryByText(/TESTO LETTERALE/)).not.toBeInTheDocument();

    await act(() => scripted().push(token(A1)));
    serverSaves('new-1', Q1, 'm-1', A1, [{ pdfId: PDF_A, page: 9 }]);
    await act(() =>
      scripted().push(complete({ answerMessageId: 'm-1', references: [{ pdfId: PDF_A, page: 9 }] }))
    );
    await act(() => scripted().end());

    expect(screen.getByText(A1)).toBeInTheDocument();
    expect(document.body).not.toHaveTextContent('TESTO LETTERALE');
  });

  it('Ferma: la risposta e la domanda spariscono, la domanda torna nel campo (D6)', async () => {
    const { user } = renderChat();
    await screen.findByRole('button', { name: FIRST_STARTING_QUESTION });

    await ask(user, 'Q');
    expect(questionField()).toHaveValue('');
    await act(() => scripted().push(token('Mezza risposta')));
    expect(screen.getByText('Mezza risposta')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Ferma la risposta' }));

    expect(scripted().calls[0].signal?.aborted).toBe(true);
    expect(screen.queryByText('Mezza risposta')).not.toBeInTheDocument();
    expect(questions()).toHaveLength(0);
    expect(screen.getByRole('textbox', { name: 'La tua domanda' })).toHaveValue('Q');
    expect(questionField()).toBeEnabled();
  });

  it('la quota: avviso senza link e campo spento fino all’ora di ripartenza', async () => {
    // L'orologio fermo a 300 ms dalla mezzanotte UTC: la quota riparte fra 300 ms di tempo vero.
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-12-14T23:59:59.700Z'));
    const resetsAt = '2026-12-15T00:00:00Z';
    const { user, container } = renderChat();
    await screen.findByRole('button', { name: FIRST_STARTING_QUESTION });

    await ask(user, Q1);
    await act(() =>
      scripted().push(
        streamError('TIER_LIMIT_EXCEEDED', {
          errorMessage: 'Daily limit reached. Upgrade to Premium at /pricing',
          limitType: 'queries',
          current: 20,
          max: 20,
          upgradeUrl: '/pricing',
          resetsAt,
        })
      )
    );
    await act(() => scripted().end());

    const notice = screen.getByTestId('tier-limit-exceeded');
    expect(notice).toHaveTextContent(TIER_LIMIT_TITLE);
    expect(notice).toHaveTextContent('Hai usato 20 domande su 20 del tuo piano.');
    expect(within(notice).queryByRole('link')).not.toBeInTheDocument();
    expect(container.querySelector('a[href*="pricing"]')).toBeNull();
    // Il testo del server non c'è (#5286).
    expect(document.body).not.toHaveTextContent('Premium');
    // La domanda resta, sopra l'avviso.
    expect(questions().at(-1)).toHaveTextContent(Q1);

    expect(questionField()).toBeDisabled();
    expect(questionField()).toHaveAttribute(
      'placeholder',
      `Puoi chiedere di nuovo dalle ${localTimeOf(new Date(resetsAt))}`
    );
    expect(screen.getByRole('button', { name: 'Invia la domanda' })).toBeDisabled();

    await waitFor(() => expect(questionField()).toBeEnabled());
    expect(questionField()).toHaveAttribute('placeholder', 'Chiedi una regola…');
  });

  it('NO_RESULTS col nome del gioco; un errore sconosciuto non mostra mai il testo del server', async () => {
    const { user } = renderChat();
    await screen.findByRole('button', { name: FIRST_STARTING_QUESTION });

    await ask(user, 'Si può volare?');
    await act(() => scripted().push(streamError('NO_RESULTS')));
    await act(() => scripted().end());
    expect(screen.getByText(noResultsLead('Porto Ventoso'))).toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Prova a chiedere' })).toBeInTheDocument();

    await ask(user, 'E nuotare?');
    await act(() =>
      scripted().push(
        streamError('UN_CODICE_NUOVO', {
          errorMessage: 'An error occurred: NullReferenceException',
        })
      )
    );
    await act(() => scripted().end());
    expect(screen.getByText(QA_GENERIC_FAILURE_MESSAGE)).toBeInTheDocument();
    expect(document.body).not.toHaveTextContent('NullReferenceException');
    expect(document.body).not.toHaveTextContent('testo del server');
  });

  it('una domanda troppo corta torna nel campo, come dopo «Ferma», e non c’è «Riprova»', async () => {
    const { user } = renderChat();
    await screen.findByRole('button', { name: FIRST_STARTING_QUESTION });

    await ask(user, 'ok');
    expect(questionField()).toHaveValue('');
    await act(() => scripted().push(streamError('INVALID_QUERY')));
    await act(() => scripted().end());

    expect(screen.getByText('Scrivi una domanda di almeno tre caratteri.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Riprova' })).not.toBeInTheDocument();
    await waitFor(() => expect(questionField()).toBeEnabled());
    expect(questionField()).toHaveValue('ok');
  });

  it('un riferimento apre la pagina; chiusa, il fuoco torna al riferimento', async () => {
    storeThread(savedConversation('t1'));
    const { user } = renderChat();
    const reference = await screen.findByRole('button', { name: 'Regolamento (IT) · p. 9' });

    // Su telefono, a tutto schermo.
    await user.click(reference);
    const dialog = await screen.findByRole('dialog', { name: 'Regolamento (IT)' });
    expect(dialog).toHaveTextContent('Porto Ventoso · pagina 9 di 20');
    await user.click(within(dialog).getByRole('button', { name: 'Chiudi la pagina' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() =>
      expect(screen.getByRole('button', { name: 'Regolamento (IT) · p. 9' })).toHaveFocus()
    );

    // Su desktop, accanto alla risposta.
    viewportIs(true);
    await user.click(screen.getByRole('button', { name: 'Regolamento (IT) · p. 9' }));
    const aside = screen.getByRole('complementary', { name: 'Regolamento (IT)' });
    await user.click(within(aside).getByRole('button', { name: 'Chiudi la pagina' }));
    expect(screen.queryByRole('complementary')).not.toBeInTheDocument();
    await waitFor(() =>
      expect(screen.getByRole('button', { name: 'Regolamento (IT) · p. 9' })).toHaveFocus()
    );
  });

  it('su desktop, con la pagina aperta, il riferimento aperto è premuto', async () => {
    viewportIs(true);
    storeThread(
      thread('t1', [
        message('q1', 'user', Q1),
        message('a1', 'assistant', A1, [
          { pdfId: PDF_A, page: 9 },
          { pdfId: PDF_A, page: 14 },
        ]),
      ])
    );
    const { user } = renderChat();
    const page9 = await screen.findByRole('button', { name: 'Regolamento (IT) · p. 9' });
    const page14 = screen.getByRole('button', { name: 'Regolamento (IT) · p. 14' });
    expect(page14).toHaveAttribute('aria-pressed', 'false');

    await user.click(page14);

    expect(screen.getByRole('complementary', { name: 'Regolamento (IT)' })).toHaveTextContent(
      'pagina 14 di 20'
    );
    expect(page14).toHaveAttribute('aria-pressed', 'true');
    expect(page9).toHaveAttribute('aria-pressed', 'false');

    await user.click(screen.getByRole('button', { name: 'Chiudi la pagina' }));
    expect(page14).toHaveAttribute('aria-pressed', 'false');
  });

  // Dubbio 8 di C14: a pannello aperto, lo stesso riferimento toccato di nuovo vale come un'apertura nuova.
  it('su desktop, lo stesso riferimento toccato di nuovo riporta alla sua pagina', async () => {
    viewportIs(true);
    storeThread(savedConversation('t1'));
    const { user } = renderChat();
    const page9 = await screen.findByRole('button', { name: 'Regolamento (IT) · p. 9' });

    await user.click(page9);
    const aside = screen.getByRole('complementary', { name: 'Regolamento (IT)' });
    expect(aside).toHaveTextContent('pagina 9 di 20');
    await user.click(within(aside).getByRole('button', { name: 'Pagina successiva' }));
    expect(aside).toHaveTextContent('pagina 10 di 20');

    await user.click(page9);

    expect(screen.getByRole('complementary', { name: 'Regolamento (IT)' })).toHaveTextContent(
      'pagina 9 di 20'
    );
    expect(page9).toHaveAttribute('aria-pressed', 'true');
  });

  // Revisione finale, chatui M2: la conversazione creata da questa chat sparisce (cancellata in un'altra scheda). La
  // chat torna all'ultima, e la domanda dopo non deve finire nel thread che non c'è più.
  it('la conversazione creata qui sparisce altrove: la domanda dopo non va nel thread cancellato', async () => {
    const { user, client } = renderChat();
    await screen.findByRole('button', { name: FIRST_STARTING_QUESTION });

    await ask(user, 'Chi comincia?');
    expect(scripted().calls[0].request).toMatchObject({ chatId: 'new-1' });
    await act(() => scripted().push(token('Il primo giocatore.')));
    serverSaves('new-1', 'Chi comincia?', 'm-2', 'Il primo giocatore.');
    await act(() => scripted().push(complete({ answerMessageId: 'm-2' })));
    await act(() => scripted().end());
    await waitFor(() => expect(questionField()).toBeEnabled());

    // Tornando sulla scheda il dettaglio si rilegge: 404, e la chat torna all'ultima, che non c'è.
    server.delete('new-1');
    await act(() => client.refetchQueries({ queryKey: chatThreadKeys.detail('new-1') }));
    expect(await screen.findByText('Cosa vuoi sapere su Porto Ventoso?')).toBeInTheDocument();

    await ask(user, 'E dopo?');
    expect(api.chat.createThread).toHaveBeenCalledTimes(2);
    expect(scripted().calls[1].request).toMatchObject({ chatId: 'new-2' });
  });

  it('Nuova conversazione: nessuna richiesta al server, stile Auto, indirizzo consumato', async () => {
    storeThread(savedConversation('t1', { agentType: 'tutor' }));
    const { user, onAddressConsumed } = renderChat({ kind: 'thread', id: 't1' });
    await opened(Q1);
    expect(screen.getByRole('button', { name: 'Stile: Tutor' })).toBeInTheDocument();
    const requests = () =>
      [
        api.chat.getThreadsByGame,
        api.chat.getThreadById,
        api.chat.createThread,
        api.chat.switchThreadAgent,
        api.chat.deleteThread,
      ].map(fn => fn.mock.calls.length);
    const before = requests();

    await chooseInMenu(user, 'Nuova conversazione');

    expect(await screen.findByText('Cosa vuoi sapere su Porto Ventoso?')).toBeInTheDocument();
    expect(questions()).toHaveLength(0);
    expect(headerSubtitle()).toHaveTextContent('Nuova conversazione');
    expect(screen.getByRole('button', { name: 'Stile: Auto' })).toBeInTheDocument();
    await act(() => settle());
    expect(requests()).toEqual(before);
    expect(onAddressConsumed).toHaveBeenCalledTimes(1);
  });

  it('lo stile di una conversazione nuova va nella creazione; in un thread esistente va col PATCH, e su errore torna indietro', async () => {
    const fresh = renderChat({ kind: 'new' });
    await fresh.user.click(await screen.findByRole('button', { name: 'Stile: Auto' }));
    await fresh.user.click(await screen.findByRole('menuitemradio', { name: /^Tutor/ }));
    expect(screen.getByRole('button', { name: 'Stile: Tutor' })).toBeInTheDocument();
    expect(api.chat.switchThreadAgent).not.toHaveBeenCalled();

    await fresh.user.click(screen.getByRole('button', { name: FIRST_STARTING_QUESTION }));
    await waitFor(() => expect(scripted().calls).toHaveLength(1));
    expect(api.chat.createThread).toHaveBeenCalledWith({ gameId: 'g1', agentType: 'tutor' });
    expect(api.chat.switchThreadAgent).not.toHaveBeenCalled();
    fresh.unmount();

    storeThread(savedConversation('t1', { agentType: 'auto' }));
    let refuse!: (error: Error) => void;
    api.chat.switchThreadAgent.mockImplementation(
      () => new Promise((_resolve, reject) => (refuse = reject))
    );
    const existing = renderChat({ kind: 'thread', id: 't1' });
    await opened(Q1);
    await existing.user.click(screen.getByRole('button', { name: 'Stile: Auto' }));
    await existing.user.click(
      await screen.findByRole('menuitemradio', { name: /^Risposta secca/ })
    );

    expect(api.chat.switchThreadAgent).toHaveBeenCalledWith('t1', 'secca');
    // Mentre la richiesta va, lo stile scelto, e il selettore fermo.
    expect(screen.getByRole('button', { name: 'Stile: Risposta secca' })).toBeDisabled();

    await act(async () => refuse(serverFault()));

    expect(await screen.findByRole('button', { name: 'Stile: Auto' })).toBeEnabled();
  });

  it('Rinomina apre la finestra di C2 con la tinta; salvato, la testata dice il titolo nuovo', async () => {
    storeThread(savedConversation('t1'));
    const { user } = renderChat();
    await opened(Q1);
    expect(headerSubtitle()).toHaveTextContent(Q1);

    await chooseInMenu(user, 'Rinomina');

    const dialog = await screen.findByRole('dialog', { name: 'Rinomina la conversazione' });
    const field = within(dialog).getByRole('textbox', { name: 'Titolo della conversazione' });
    expect(field).toHaveValue(Q1);
    const save = within(dialog).getByRole('button', { name: 'Salva' });
    expect(save.closest('[data-tint]')).toHaveAttribute('data-tint', 'Petrolio');

    await user.clear(field);
    await user.type(field, 'Il faro');
    await user.click(save);

    expect(api.chat.updateThreadTitle).toHaveBeenCalledWith('t1', 'Il faro');
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(headerSubtitle()).toHaveTextContent('Il faro');
  });

  it('rinominata una conversazione Tutor, il selettore resta «Stile: Tutor»', async () => {
    storeThread(savedConversation('t1', { agentType: 'tutor' }));
    // La risposta della PATCH del titolo come la dava il server prima di #5367, senza lo stile: la rinomina cambia il
    // titolo, non lo stile della conversazione.
    api.chat.updateThreadTitle.mockImplementation(async (threadId: string, title: string) => ({
      ...updateThread(threadId, { title }),
      agentType: null,
    }));
    const { user } = renderChat({ kind: 'thread', id: 't1' });
    await opened(Q1);
    expect(screen.getByRole('button', { name: 'Stile: Tutor' })).toBeInTheDocument();

    await chooseInMenu(user, 'Rinomina');
    const dialog = await screen.findByRole('dialog', { name: 'Rinomina la conversazione' });
    const field = within(dialog).getByRole('textbox', { name: 'Titolo della conversazione' });
    await user.clear(field);
    await user.type(field, 'Il faro');
    await user.click(within(dialog).getByRole('button', { name: 'Salva' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(headerSubtitle()).toHaveTextContent('Il faro');
    expect(screen.getByRole('button', { name: 'Stile: Tutor' })).toBeInTheDocument();
  });

  it('Cancella apre la conferma di C2; confermato, la chat diventa una conversazione nuova', async () => {
    storeThread(savedConversation('t1'));
    const { user } = renderChat();
    await opened(Q1);
    // La conversazione aperta si legge per id: la sua lettura è attiva quando la si cancella.
    await waitFor(() => expect(readsOf('t1')).toBeGreaterThan(0));
    await act(() => settle());
    const readsBefore = readsOf('t1');

    await chooseInMenu(user, 'Cancella');

    const dialog = await screen.findByRole('dialog', { name: `Cancellare «${Q1}»?` });
    expect(dialog).toHaveTextContent(
      'La conversazione su Porto Ventoso sparisce, con tutte le risposte. Non si può annullare.'
    );
    await user.click(within(dialog).getByRole('button', { name: 'Cancella' }));

    expect(api.chat.deleteThread).toHaveBeenCalledWith('t1');
    expect(await screen.findByText('Cosa vuoi sapere su Porto Ventoso?')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(questions()).toHaveLength(0);
    expect(headerSubtitle()).toHaveTextContent('Nuova conversazione');
    // Nessuna lettura del thread cancellato: sarebbe un 404.
    await act(() => settle());
    expect(readsOf('t1')).toBe(readsBefore);
  });

  it('chiusa una finestra, il fuoco torna al menu della conversazione', async () => {
    storeThread(savedConversation('t1'));
    const { user } = renderChat();
    await opened(Q1);
    const menuButton = screen.getByRole('button', { name: 'Menu della conversazione' });

    await chooseInMenu(user, 'Rinomina');
    const rename = await screen.findByRole('dialog', { name: 'Rinomina la conversazione' });
    await user.click(within(rename).getByRole('button', { name: 'Annulla' }));
    await waitFor(() => expect(menuButton).toHaveFocus());

    // Anche dopo una cancellazione: la conversazione non c'è più, il menu sì.
    await chooseInMenu(user, 'Cancella');
    const remove = await screen.findByRole('dialog', { name: `Cancellare «${Q1}»?` });
    await user.click(within(remove).getByRole('button', { name: 'Cancella' }));
    expect(await screen.findByText('Cosa vuoi sapere su Porto Ventoso?')).toBeInTheDocument();
    await waitFor(() => expect(menuButton).toHaveFocus());
  });

  it('valutazione col thread e l’id del messaggio salvato', async () => {
    storeThread(savedConversation('t1'));
    const { user } = renderChat();
    await opened(Q1);

    await user.click(screen.getByRole('button', { name: 'Risposta utile' }));

    expect(api.knowledgeBase.submitKbFeedback).toHaveBeenCalledWith('g1', {
      chatSessionId: 't1',
      messageId: 't1-a1',
      outcome: 'helpful',
    });
    expect(await screen.findByText('Grazie!')).toBeInTheDocument();
  });

  it('la conversazione non si carica: «Non riesco a caricare la conversazione.», «Riprova», campo spento', async () => {
    storeThread(savedConversation('t1'));
    api.chat.getThreadsByGame.mockRejectedValue(serverFault());
    const { user } = renderChat();

    // Il guasto si ritenta una volta, dopo un secondo, poi la chat lo dice.
    expect(
      await screen.findByText('Non riesco a caricare la conversazione.', {}, { timeout: 3000 })
    ).toBeInTheDocument();
    expect(questionField()).toBeDisabled();
    expect(screen.queryByText('Cosa vuoi sapere su Porto Ventoso?')).not.toBeInTheDocument();

    api.chat.getThreadsByGame.mockImplementation(async () => [...server.values()]);
    await user.click(screen.getByRole('button', { name: 'Riprova' }));

    await opened(Q1);
    expect(screen.queryByText('Non riesco a caricare la conversazione.')).not.toBeInTheDocument();
    expect(questionField()).toBeEnabled();
  });

  it('la testata dice il titolo, poi la prima domanda, poi «Nuova conversazione»', async () => {
    storeThread(savedConversation('t-titled', { title: 'Il faro e la stiva' }));
    storeThread(savedConversation('t-untitled'));

    const titled = renderChat({ kind: 'thread', id: 't-titled' });
    await opened(Q1);
    expect(headerSubtitle()).toHaveTextContent('Il faro e la stiva');
    titled.unmount();

    const { user } = renderChat({ kind: 'thread', id: 't-untitled' });
    await opened(Q1);
    expect(headerSubtitle()).toHaveTextContent(Q1);

    await chooseInMenu(user, 'Nuova conversazione');
    expect(headerSubtitle()).toHaveTextContent('Nuova conversazione');
  });
});
