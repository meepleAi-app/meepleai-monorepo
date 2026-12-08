/**
 * #5248 — il pannello della chat dice di un gioco scelto quanti PDF ha e in che stato è la sua KB.
 *
 * Scegliendo un gioco da «Giochi con KB», l'etichetta del contesto diceva sempre «0 PDF», e lo stato veniva da una
 * lettura grossolana: «pronta» anche per una KB senza indice. Il pallino del gioco nella lista era sempre verde.
 * Ora il conteggio viene dalla voce di libreria, e etichetta e pallino leggono lo stesso stato.
 */

import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { useChatPanelStore } from '@/lib/stores/chat-panel-store';

vi.mock('@/hooks/queries/useChatSessions', () => ({
  useRecentChatSessions: () => ({
    data: { sessions: [], totalCount: 0 },
    isLoading: false,
    error: null,
  }),
}));

const LIBRARY_ITEMS = [
  {
    gameId: 'azul',
    gameTitle: 'Azul',
    gameYearPublished: 2017,
    gameImageUrl: null,
    gameIconUrl: null,
    hasKb: true,
    // One PDF indexed, one still to process: the label counts the indexed one.
    kbCardCount: 2,
    kbIndexedCount: 1,
  },
  {
    gameId: 'nanolith',
    gameTitle: 'Nanolith',
    gameYearPublished: null,
    gameImageUrl: null,
    gameIconUrl: null,
    hasKb: true,
    kbCardCount: 2,
    kbIndexedCount: 2,
  },
  {
    gameId: 'senza-pdf',
    gameTitle: 'Gioco senza PDF',
    gameYearPublished: null,
    gameImageUrl: null,
    gameIconUrl: null,
    hasKb: false,
    kbCardCount: 0,
    kbIndexedCount: 0,
  },
];

vi.mock('@/hooks/queries/useLibrarySearch', () => ({
  useLibrarySearch: (...args: unknown[]) => ({
    items: LIBRARY_ITEMS,
    totalCount: LIBRARY_ITEMS.length,
    isLoading: false,
    resultsMatchQuery: true,
    term: String(args[0] ?? ''),
  }),
}));

vi.mock('@/hooks/useAgentChatStream', () => ({
  useAgentChatStream: () => ({
    state: {
      statusMessage: null,
      currentAnswer: '',
      followUpQuestions: [],
      isStreaming: false,
      error: null,
      tierLimit: null,
      chatThreadId: null,
      totalTokens: 0,
      debugSteps: [],
      modelDowngrade: null,
      strategyTier: null,
      executionId: null,
      connectionStatus: 'idle',
      retryCount: 0,
    },
    sendMessage: vi.fn(),
    reset: vi.fn(),
    stopStreaming: vi.fn(),
  }),
}));

vi.mock('@/lib/api', () => ({
  api: { chat: { getThreadById: vi.fn().mockResolvedValue(null) } },
}));

/** Lo stato live della KB che `useEmbeddingStatus` dà per ogni gioco, come lo leggerebbe dal server. */
type Live = {
  data: { status: string; progress: number; totalChunks: number; processedChunks: number } | null;
  error: Error | null;
  isNotFound: boolean;
};
const live = vi.hoisted(() => ({ byGame: {} as Record<string, Live> }));

vi.mock('@/hooks/useEmbeddingStatus', () => ({
  useEmbeddingStatus: (gameId: string | null) => {
    const state = (gameId && live.byGame[gameId]) || { data: null, error: null, isNotFound: false };
    return {
      ...state,
      isLoading: false,
      isPolling: false,
      isReady: state.data?.status === 'Completed',
      isFailed: state.data?.status === 'Failed',
      stageLabel: '',
      chunkProgress: '',
      refetch: vi.fn(),
    };
  },
}));

import { ChatSlideOverPanel } from '../ChatSlideOverPanel';

const COMPLETED = { status: 'Completed', progress: 100, totalChunks: 120, processedChunks: 120 };

/** L'etichetta sotto il nome del gioco nel contesto: anno, PDF e stato della KB. */
function contextLabel(): string {
  const label = screen.getByText(
    (_content, element) =>
      element?.tagName === 'DIV' &&
      element.children.length === 0 &&
      /PDF ·/.test(element.textContent ?? '')
  );
  return label.textContent ?? '';
}

/** Lo stato che il pallino di un gioco di «Giochi con KB» dice: il bottone della lista è quello col pallino. */
function dotOf(name: string): string | null {
  const dots = screen
    .getAllByRole('button', { name: new RegExp(name) })
    .map(button => button.querySelector('[data-kb-status]'))
    .filter(dot => dot !== null);
  expect(dots).toHaveLength(1);
  return dots[0]?.getAttribute('data-kb-status') ?? null;
}

async function chooseFromTheList(name: string) {
  const user = userEvent.setup();
  useChatPanelStore.getState().open();
  render(<ChatSlideOverPanel />);
  await user.click(screen.getByRole('button', { name: new RegExp(name) }));
}

describe('ChatSlideOverPanel — PDF e stato della KB del gioco scelto (#5248)', () => {
  beforeEach(() => {
    useChatPanelStore.getState().close();
    useChatPanelStore.getState().clearGameContext();
    live.byGame = {
      azul: { data: COMPLETED, error: null, isNotFound: false },
      nanolith: { data: null, error: null, isNotFound: true },
    };
  });

  it('Azul, un PDF indicizzato e la KB pronta: «1 PDF · KB pronta», non «0 PDF»', async () => {
    await chooseFromTheList('Azul');

    expect(contextLabel()).toBe('2017 · 1 PDF · KB pronta');
    expect(dotOf('Azul')).toBe('ready');
    expect(screen.getByText('KB pronta · Powered by MeepleAI')).toBeInTheDocument();
  });

  it('un gioco della libreria senza PDF, scelto dalla tendina: «0 PDF · KB senza indice», non «in indicizzazione»', async () => {
    // Il server risponde «Pending» anche per un gioco senza PDF.
    live.byGame['senza-pdf'] = {
      data: { status: 'Pending', progress: 0, totalChunks: 0, processedChunks: 0 },
      error: null,
      isNotFound: false,
    };
    const user = userEvent.setup();
    useChatPanelStore.getState().open();
    render(<ChatSlideOverPanel />);

    await user.click(screen.getByRole('button', { name: /seleziona gioco/i }));
    await user.click(screen.getByRole('option', { name: 'Gioco senza PDF' }));

    expect(contextLabel()).toBe('0 PDF · KB senza indice');
  });

  it("Nanolith, un PDF senza indice (lo stato risponde 404): l'etichetta non dice «pronta»", async () => {
    await chooseFromTheList('Nanolith');

    expect(contextLabel()).toBe('2 PDF · Stato della KB sconosciuto');
    expect(contextLabel()).not.toMatch(/pronta/);
    expect(dotOf('Nanolith')).toBe('unknown');
    expect(screen.queryByText(/KB pronta · Powered by MeepleAI/)).not.toBeInTheDocument();
  });

  it.each([
    [
      'completata con chunk',
      { data: COMPLETED, error: null, isNotFound: false },
      'KB pronta',
      'ready',
    ],
    [
      'completata senza chunk',
      {
        data: { ...COMPLETED, totalChunks: 0, processedChunks: 0 },
        error: null,
        isNotFound: false,
      },
      'KB senza indice',
      'no-index',
    ],
    [
      'fallita',
      {
        data: { status: 'Failed', progress: 40, totalChunks: 0, processedChunks: 0 },
        error: null,
        isNotFound: false,
      },
      'KB in errore',
      'failed',
    ],
    [
      'in lavorazione',
      {
        data: { status: 'Embedding', progress: 60, totalChunks: 100, processedChunks: 60 },
        error: null,
        isNotFound: false,
      },
      'KB in indicizzazione',
      'indexing',
    ],
    [
      'non trovata (404)',
      { data: null, error: null, isNotFound: true },
      'Stato della KB sconosciuto',
      'unknown',
    ],
    [
      'letta con errore',
      { data: null, error: new Error('HTTP 500'), isNotFound: false },
      'Stato della KB sconosciuto',
      'unknown',
    ],
    [
      'non ancora arrivata',
      { data: null, error: null, isNotFound: false },
      'Stato della KB in caricamento',
      'loading',
    ],
  ] as const)(
    "KB %s: l'etichetta e il pallino dicono la stessa cosa",
    async (_case, state, label, dot) => {
      live.byGame.azul = state as Live;

      await chooseFromTheList('Azul');

      expect(contextLabel()).toBe(`2017 · 1 PDF · ${label}`);
      expect(dotOf('Azul')).toBe(dot);
    }
  );

  it('il pallino di un gioco non scelto resta quello della lista', async () => {
    live.byGame.nanolith = { data: null, error: null, isNotFound: true };

    await chooseFromTheList('Azul');

    // Per gli altri giochi il criterio resta quello della lista (`hasKb`), discusso in #5267.
    expect(dotOf('Nanolith')).toBe('ready');
  });
});
