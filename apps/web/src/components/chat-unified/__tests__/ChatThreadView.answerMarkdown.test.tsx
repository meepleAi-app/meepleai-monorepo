/**
 * #4202 — da desktop la risposta con citazioni inline compariva due volte.
 *
 * `ChatThreadView` riceveva l'evento SSE delle citazioni inline e le attaccava alla risposta;
 * `ChatMessageList` mostrava la bolla con la risposta e, sotto, una seconda copia in
 * `InlineCitationText`: testo semplice col Markdown grezzo, tagliato dagli evidenziatori a metà parola,
 * e la fonte citata tolta dai chip. Per D1 della issue le citazioni vivono solo nei chip di
 * `CitationBlock`: la risposta si legge una volta, in Markdown, con tutte le fonti sotto.
 *
 * Passa dal Markdown anche il benvenuto che la vista costruisce per un thread nuovo: le sue capacità
 * devono restare un elenco.
 */

import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import React from 'react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { getAgentWelcome } from '@/config/agent-welcome';

import { ChatThreadView } from '../ChatThreadView';

vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: vi.fn() }),
}));

vi.mock('@/lib/api', () => ({
  api: {
    chat: {
      getThreadById: vi.fn(),
      addMessage: vi.fn(),
      updateThreadTitle: vi.fn(),
      deleteThread: vi.fn(),
      switchThreadAgent: vi.fn(),
    },
    games: {
      getAll: vi.fn(),
      getById: vi.fn(),
    },
    library: {
      declareOwnership: vi.fn(),
    },
    knowledgeBase: {
      submitKbFeedback: vi.fn(),
    },
  },
}));

vi.mock('@/hooks/useAgentChatStream', () => ({
  useAgentChatStream: () => ({
    state: {
      statusMessage: null,
      currentAnswer: '',
      followUpQuestions: [],
      isStreaming: false,
      error: null,
      chatThreadId: null,
      totalTokens: 0,
      debugSteps: [],
      modelDowngrade: null,
      strategyTier: null,
      executionId: null,
    },
    sendMessage: vi.fn(),
    stopStreaming: vi.fn(),
    reset: vi.fn(),
  }),
}));

vi.mock('../RagEnhancementsBadge', () => ({
  RagEnhancementsBadge: () => <div data-testid="rag-badge-mock" />,
}));

vi.mock('@/components/chat-unified/ChatInfoPanel', () => ({
  ChatInfoPanel: () => <div data-testid="chat-info-panel" />,
}));

vi.mock('@/components/agent/AgentSelector', () => ({
  AgentSelector: () => <select data-testid="agent-selector" />,
  AGENT_NAMES: { auto: 'Auto' },
}));

vi.mock('@/components/auth/AuthProvider', () => ({
  useAuth: () => ({
    user: { id: 'user-1', role: 'User', email: 'test@test.com', displayName: 'Test' },
  }),
}));

vi.mock('@/store/chat-info/store', () => ({
  useChatInfoStore: () => ({
    isCollapsed: false,
    isMobileOpen: false,
    toggleCollapsed: vi.fn(),
    setMobileOpen: vi.fn(),
    setCollapsed: vi.fn(),
    toggleMobileOpen: vi.fn(),
  }),
}));

type QaEvent = { type: number; data: unknown };
const qa = vi.hoisted(() => ({
  EVENT: {
    STATE_UPDATE: 0,
    CITATIONS: 1,
    COMPLETE: 4,
    ERROR: 5,
    TOKEN: 7,
    INLINE_CITATION: 28,
    CONTINUATION_AVAILABLE: 29,
  } as const,
  script: [] as Array<{ type: number; data: unknown }>,
}));

vi.mock('@/lib/api/clients/chatClient', () => ({
  QA_EVENT_TYPES: qa.EVENT,
  qaStream: async function* qaStreamMock() {
    for (const ev of qa.script) yield ev as QaEvent;
  },
}));

const thread = {
  id: 'thread-1',
  title: 'Azul',
  gameId: 'game-1',
  agentId: null,
  status: 'Active',
  messages: [] as unknown[],
};

const ANSWER =
  '**Risposta:** 4 piastrelle per espositore.\n\nPer ogni casella occupata si pesca dal sacchetto.';

const SNIPPETS = [
  {
    text: 'Ogni espositore riceve 4 piastrelle.',
    source: 'PDF:pdf-1',
    page: 3,
    line: 0,
    score: 0.9,
  },
  { text: 'Si pesca dal sacchetto.', source: 'PDF:pdf-1', page: 5, line: 0, score: 0.8 },
];

/** Il testo che si legge in `el`: senza il CSS dei `<style>` (l'avatar dell'assistente ne ha uno). */
function visibleText(el: HTMLElement): string {
  const copy = el.cloneNode(true) as HTMLElement;
  copy.querySelectorAll('style').forEach(style => style.remove());
  return copy.textContent ?? '';
}

function occurrences(el: HTMLElement, phrase: string): number {
  return visibleText(el).split(phrase).length - 1;
}

/** Una finestra da desktop: `ChatThreadView` è la vista da 64rem in su. */
function desktopViewport(): void {
  Object.defineProperty(window, 'matchMedia', {
    writable: true,
    value: vi.fn().mockImplementation((query: string) => ({
      matches: query === '(min-width: 1024px)',
      media: query,
      onchange: null,
      addListener: vi.fn(),
      removeListener: vi.fn(),
      addEventListener: vi.fn(),
      removeEventListener: vi.fn(),
      dispatchEvent: vi.fn(),
    })),
  });
}

describe('ChatThreadView — la risposta con citazioni inline (#4202)', () => {
  beforeEach(async () => {
    vi.clearAllMocks();
    desktopViewport();

    const { api } = await import('@/lib/api');
    (api.chat.getThreadById as Mock).mockResolvedValue(thread);
    (api.games.getById as Mock).mockResolvedValue({ id: 'game-1', title: 'Azul' });
    (api.chat.addMessage as Mock).mockResolvedValue(thread);

    qa.script = [
      { type: qa.EVENT.CITATIONS, data: { citations: SNIPPETS } },
      { type: qa.EVENT.TOKEN, data: { token: ANSWER } },
      {
        type: qa.EVENT.INLINE_CITATION,
        data: {
          citations: [
            {
              // Offset che tagliano le parole a metà, come quelli del matcher del backend.
              startOffset: ANSWER.indexOf('Per ogni') + 2,
              endOffset: ANSWER.indexOf('occupata') - 2,
              snippetIndex: 0,
              pageNumber: 3,
              pdfDocumentId: 'pdf-1',
              confidence: 0.9,
            },
          ],
        },
      },
      { type: qa.EVENT.COMPLETE, data: { answer: ANSWER, snippets: [] } },
    ];
  });

  it('la risposta compare una volta, in Markdown, con tutte le fonti nei chip', async () => {
    const user = userEvent.setup();
    render(<ChatThreadView threadId="thread-1" />);
    await waitFor(() => expect(screen.getByTestId('message-input')).toBeInTheDocument());
    await user.type(screen.getByTestId('message-input'), 'Quante piastrelle?');
    await user.click(screen.getByTestId('send-btn'));

    let answer: HTMLElement | undefined;
    await waitFor(() => {
      answer = screen
        .getAllByTestId('message-assistant')
        .find(el => el.textContent?.includes('dal sacchetto'));
      expect(answer).toBeDefined();
      expect(within(answer as HTMLElement).queryByTestId('citation-chip-1')).not.toBeNull();
    });
    const bubble = answer as HTMLElement;

    expect(occurrences(bubble, 'piastrelle per espositore')).toBe(1);
    expect(bubble.querySelector('strong')).toHaveTextContent('Risposta:');
    expect(visibleText(bubble)).not.toContain('**');
    expect(bubble.querySelector('[data-testid^="citation-highlight-"]')).toBeNull();
    expect(within(bubble).getByTestId('citation-chip-0')).toHaveTextContent('Pagina 3');
    expect(within(bubble).getByTestId('citation-chip-1')).toHaveTextContent('Pagina 5');
  });
});

describe('ChatThreadView — il benvenuto, ora che passa dal Markdown (#4202)', () => {
  beforeEach(async () => {
    vi.clearAllMocks();
    desktopViewport();
    const { api } = await import('@/lib/api');
    // Il benvenuto compare in un thread vuoto con un agente e un gioco.
    (api.chat.getThreadById as Mock).mockResolvedValue({ ...thread, agentId: 'agent-1' });
    (api.games.getById as Mock).mockResolvedValue({ id: 'game-1', title: 'Azul' });
  });

  // Il benvenuto era scritto per `whitespace-pre-wrap`: voci separate da un solo a capo e aperte da «•»,
  // che in Markdown non apre un elenco. Reso in Markdown, intestazione e capacità finivano in un unico
  // `<p>`, e senza `white-space` il browser fa di quegli a capo degli spazi: una riga sola.
  it('mostra le capacità come un elenco, una voce per capacità', async () => {
    render(<ChatThreadView threadId="thread-1" />);
    await screen.findByText(/Sono il tuo assistente per le regole di Azul/);

    const welcome = screen
      .getAllByTestId('message-assistant')
      .find(el => el.textContent?.includes('Cosa posso fare'));
    expect(welcome).toBeDefined();
    const bubble = welcome as HTMLElement;

    const items = Array.from(bubble.querySelectorAll('ul > li')).map(li => li.textContent);
    expect(items).toEqual(getAgentWelcome().capabilities);
    expect(bubble.querySelector('strong')).toHaveTextContent('Cosa posso fare:');
    expect(visibleText(bubble)).not.toContain('•');
    expect(visibleText(bubble)).not.toContain('**');
  });
});
