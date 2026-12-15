/**
 * @vitest-environment jsdom
 *
 * GameChatPage — la pagina della chat del gioco (#5367, tappa 3 di #5297, compito C19). Mockup approvato:
 * admin-mockups/design_files/page-game-chat.html (state-06-rules-not-ready).
 *
 * La pagina legge lo stato delle regole (`useGameRulesStatus`, vero) e sceglie fra lo scheletro, il cancello delle
 * regole e la chat. Sotto, il client finto (`@/lib/api`) e lo stream finto (`scripted-qa-stream`, C12).
 */

import { QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import {
  createScriptedQaStream,
  type ScriptedQaStream,
} from '@/__tests__/fixtures/scripted-qa-stream';
import type {
  GamePageModel,
  GamePageOwnership,
} from '@/components/features/game-page/game-page-model';
import { GAME_RULES_POLL_MS } from '@/hooks/queries/useGameRulesStatus';
import { libraryKeys } from '@/hooks/queries/useLibrary';
import {
  QA_EVENT_TYPES,
  type QaStreamEvent,
  type QaStreamRequest,
} from '@/lib/api/clients/chatClient';
import { NotFoundError, ServerError } from '@/lib/api/core/errors';
import type { ChatThreadDto } from '@/lib/api/schemas/chat.schemas';
import type { KnowledgeBaseStatus } from '@/lib/api/schemas/knowledge-base.schemas';
import { OwnershipResultSchema } from '@/lib/api/schemas/ownership.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import { GameChatPage } from '../GameChatPage';

const fake = vi.hoisted(() => ({ stream: null as ScriptedQaStream | null }));

const api = vi.hoisted(() => ({
  chat: {
    getThreadsByGame: vi.fn(),
    getThreadById: vi.fn(),
    createThread: vi.fn(),
    switchThreadAgent: vi.fn(),
    updateThreadTitle: vi.fn(),
    deleteThread: vi.fn(),
  },
  knowledgeBase: { getEmbeddingStatus: vi.fn(), submitKbFeedback: vi.fn() },
  documents: { getDocumentsByGame: vi.fn() },
  library: { declareOwnership: vi.fn() },
}));

vi.mock('@/lib/api', () => ({ api }));

vi.mock('@/lib/api/clients/chatClient', async importOriginal => ({
  ...(await importOriginal<typeof import('@/lib/api/clients/chatClient')>()),
  qaStream: (request: QaStreamRequest, signal?: AbortSignal) => {
    if (!fake.stream) throw new Error('scripted qaStream non preparato');
    return fake.stream.qaStream(request, signal);
  },
}));

vi.mock('@/components/layout/Toast', () => ({
  toast: { success: vi.fn(), error: vi.fn() },
}));

vi.mock('@/components/pdf/PdfInlineViewer', () => ({
  usePdfDocument: () => ({ load: { status: 'loading' }, retry: () => undefined }),
  PdfPageCanvas: () => null,
}));

function model(ownership: GamePageOwnership = 'declarable'): GamePageModel {
  return {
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
    ownership,
  };
}

function kbStatus(overrides: Partial<KnowledgeBaseStatus> = {}): KnowledgeBaseStatus {
  return {
    status: 'Completed',
    progress: 100,
    totalChunks: 40,
    processedChunks: 40,
    indexedDocumentCount: 1,
    readinessErrorCode: null,
    ...overrides,
  };
}

const READY = kbStatus();
const PROCESSING = kbStatus({
  status: 'Embedding',
  progress: 40,
  indexedDocumentCount: 0,
  readinessErrorCode: 'DOCUMENT_PROCESSING',
});
const MISSING = kbStatus({ totalChunks: 0, processedChunks: 0, indexedDocumentCount: 0 });

function noAccess(): NotFoundError {
  return new NotFoundError({ message: 'HTTP 404', endpoint: '/api/v1/knowledge-base/g1/status' });
}

function serverFault(): ServerError {
  return new ServerError({
    message: 'Internal server error',
    endpoint: '/api/v1/knowledge-base/g1/status',
  });
}

function scripted(): ScriptedQaStream {
  if (!fake.stream) throw new Error('scripted qaStream non preparato');
  return fake.stream;
}

function renderPage(ownership: GamePageOwnership = 'declarable') {
  const client = makeQueryClient();
  const onAddressConsumed = vi.fn();
  render(
    <QueryClientProvider client={client}>
      <GameChatPage
        model={model(ownership)}
        selection={{ kind: 'latest' }}
        onAddressConsumed={onAddressConsumed}
      />
    </QueryClientProvider>
  );
  return { client, onAddressConsumed, user: userEvent.setup() };
}

const rulesReads = () => api.knowledgeBase.getEmbeddingStatus.mock.calls.length;

/** I thread creati dalla chat, come li tiene il server. */
let threads: Map<string, ChatThreadDto>;

beforeEach(() => {
  // Solo i doppi di questo file: anche i polyfill del setup (`matchMedia`) sono dei `vi.fn`.
  for (const group of Object.values(api)) for (const fn of Object.values(group)) fn.mockReset();
  fake.stream = createScriptedQaStream();
  threads = new Map();
  api.chat.getThreadsByGame.mockImplementation(async () => [...threads.values()]);
  api.chat.createThread.mockImplementation(async ({ gameId }: { gameId: string }) => {
    const created: ChatThreadDto = {
      id: `new-${threads.size + 1}`,
      gameId,
      privateGameId: null,
      agentId: null,
      agentType: 'auto',
      title: null,
      createdAt: '2026-12-14T09:00:00Z',
      lastMessageAt: null,
      messageCount: 0,
      messages: [],
    };
    threads.set(created.id, created);
    return created;
  });
  api.chat.getThreadById.mockImplementation(async (threadId: string) => threads.get(threadId));
  api.documents.getDocumentsByGame.mockResolvedValue([]);
});

afterEach(() => {
  vi.useRealTimers();
});

describe('GameChatPage', () => {
  it('mentre legge lo stato delle regole: lo scheletro', () => {
    api.knowledgeBase.getEmbeddingStatus.mockReturnValue(new Promise(() => undefined));
    renderPage();

    expect(screen.getByRole('status')).toHaveTextContent('Caricamento della chat…');
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
    expect(screen.queryByTestId('game-chat-rules-gate')).not.toBeInTheDocument();
  });

  it.each([
    ['processing', 'declarable', 'Regole in preparazione'],
    ['missing', 'declarable', 'Regole da caricare'],
    ['locked', 'declarable', 'Dichiara di avere il gioco'],
    ['owners-only', 'wishlist', 'Solo per chi ha il gioco'],
  ] as const)(
    '%s: testata col sottotitolo, menu con sola «Tutte le conversazioni», RulesGate',
    async (state, ownership, subtitle) => {
      const read = api.knowledgeBase.getEmbeddingStatus;
      if (state === 'processing') read.mockResolvedValue(PROCESSING);
      if (state === 'missing') read.mockResolvedValue(MISSING);
      if (state === 'locked' || state === 'owners-only') read.mockRejectedValue(noAccess());
      const { user } = renderPage(ownership);

      const gate = await screen.findByTestId('game-chat-rules-gate');
      const heading = screen.getByRole('heading', { level: 1, name: 'Porto Ventoso' });
      expect(heading.nextElementSibling).toHaveTextContent(subtitle);
      expect(gate.closest('[data-tint]')).toHaveAttribute('data-tint', 'Petrolio');
      expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
      expect(screen.queryByRole('textbox', { name: 'La tua domanda' })).not.toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: 'Menu della conversazione' }));
      const menu = await screen.findByRole('menu');
      expect(
        within(menu)
          .getAllByRole('menuitem')
          .map(item => item.textContent?.trim())
      ).toEqual(['☰Tutte le conversazioni']);
    }
  );

  it('un guasto sullo stato apre la chat', async () => {
    api.knowledgeBase.getEmbeddingStatus.mockRejectedValue(serverFault());
    renderPage();

    // Il guasto si ritenta una volta, dopo un secondo: poi la chat, che se non può rispondere lo dice.
    expect(await screen.findByTestId('game-chat', {}, { timeout: 3000 })).toBeInTheDocument();
    expect(screen.queryByTestId('game-chat-rules-gate')).not.toBeInTheDocument();
  });

  it('regole che diventano pronte mentre la pagina è aperta: compare la chat', async () => {
    vi.useFakeTimers();
    api.knowledgeBase.getEmbeddingStatus.mockResolvedValueOnce(PROCESSING).mockResolvedValue(READY);
    renderPage();

    await act(() => vi.advanceTimersByTimeAsync(0));
    expect(screen.getByTestId('game-chat-rules-gate')).toBeInTheDocument();
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();

    await act(() => vi.advanceTimersByTimeAsync(GAME_RULES_POLL_MS));
    // La risposta arriva dopo che l'intervallo è scattato, e TanStack avvisa con un timer suo.
    await act(() => vi.advanceTimersByTimeAsync(1));

    expect(screen.getByTestId('game-chat')).toBeInTheDocument();
    expect(screen.queryByTestId('game-chat-rules-gate')).not.toBeInTheDocument();
    expect(rulesReads()).toBe(2);
  });

  it('un rifiuto che cambia l’accesso rilegge lo stato delle regole', async () => {
    api.knowledgeBase.getEmbeddingStatus.mockResolvedValueOnce(READY).mockResolvedValue(PROCESSING);
    const { user } = renderPage();
    await screen.findByTestId('game-chat');
    expect(rulesReads()).toBe(1);

    await user.type(await screen.findByRole('textbox', { name: 'La tua domanda' }), 'Q');
    await user.click(screen.getByRole('button', { name: 'Invia la domanda' }));
    await waitFor(() => expect(scripted().calls).toHaveLength(1));
    const refusal: QaStreamEvent = {
      type: QA_EVENT_TYPES.ERROR,
      data: { errorMessage: 'Documents are still processing', errorCode: 'DOCUMENT_PROCESSING' },
    };
    await act(() => scripted().push(refusal));

    await waitFor(() => expect(rulesReads()).toBe(2));
    // Le regole, rilette, sono in preparazione: al posto della chat, il cancello.
    expect(await screen.findByTestId('game-chat-rules-gate')).toBeInTheDocument();
    expect(screen.queryByTestId('game-chat')).not.toBeInTheDocument();
  });

  it('dichiarato il possesso: rilegge le regole e il dettaglio della libreria', async () => {
    api.knowledgeBase.getEmbeddingStatus.mockRejectedValueOnce(noAccess()).mockResolvedValue(READY);
    api.library.declareOwnership.mockResolvedValue(
      OwnershipResultSchema.parse({
        gameState: 'Owned',
        ownershipDeclaredAt: '2026-12-15T10:00:00Z',
        hasRagAccess: true,
        kbCardCount: 1,
        isRagPublic: false,
      })
    );
    const { client, user } = renderPage();
    const invalidate = vi.spyOn(client, 'invalidateQueries');

    const gate = await screen.findByTestId('game-chat-rules-gate');
    await user.click(within(gate).getByRole('button', { name: 'Ho il gioco' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Possiedi Porto Ventoso?' });
    await user.click(within(dialog).getByRole('checkbox'));
    await user.click(within(dialog).getByRole('button', { name: 'Conferma Possesso' }));

    await waitFor(() => expect(api.library.declareOwnership).toHaveBeenCalledWith('g1'));
    await waitFor(() => expect(rulesReads()).toBe(2));
    expect(invalidate).toHaveBeenCalledWith({ queryKey: libraryKeys.gameDetail('g1') });
    expect(await screen.findByTestId('game-chat')).toBeInTheDocument();
  });

  // Il titolo della scheda è della rotta (il layout di `/library/[gameId]`, la pagina del gioco privato), in un formato
  // solo: la chat non ne mette un secondo, che vincerebbe sul primo.
  it('non rivendica il titolo della scheda: lo dà la rotta', async () => {
    document.title = 'Il titolo della rotta';
    api.knowledgeBase.getEmbeddingStatus.mockResolvedValue(READY);
    renderPage();

    await screen.findByTestId('game-chat');
    expect(document.title).toBe('Il titolo della rotta');
  });
});
