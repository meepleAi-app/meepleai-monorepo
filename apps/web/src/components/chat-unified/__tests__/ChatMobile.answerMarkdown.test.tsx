/**
 * #4202 — sul telefono la risposta dell'assistente si legge come sul desktop: in Markdown, una volta,
 * con le fonti nei chip.
 *
 * `ChatMobile` è la vista sotto 64rem della stessa route `/chat/[threadId]`. Rendeva la risposta come
 * testo (asterischi letterali), e con le citazioni inline la passava a `InlineCitationText`, che la
 * tagliava con gli offset del backend: gli evidenziatori spezzavano le parole, e la fonte citata
 * spariva dai chip. Il testo dell'utente resta testo letterale.
 */

import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import React from 'react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { ChatMobile } from '../ChatMobile';

vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: vi.fn(), back: vi.fn() }),
}));

vi.mock('@/lib/api', () => ({
  api: {
    chat: {
      getThreadById: vi.fn(),
      addMessage: vi.fn(),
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

/** Lo stream di una risposta con citazioni inline, come lo manda il backend. */
function answerStream(answer: string): QaEvent[] {
  return [
    { type: qa.EVENT.CITATIONS, data: { citations: SNIPPETS } },
    { type: qa.EVENT.TOKEN, data: { token: answer } },
    {
      type: qa.EVENT.INLINE_CITATION,
      data: {
        citations: [
          {
            // Offset che tagliano le parole a metà, come quelli del matcher del backend.
            startOffset: Math.max(0, answer.indexOf('Per ogni') + 2),
            endOffset: Math.max(1, answer.indexOf('occupata') - 2),
            snippetIndex: 0,
            pageNumber: 3,
            pdfDocumentId: 'pdf-1',
            confidence: 0.9,
          },
        ],
      },
    },
    { type: qa.EVENT.COMPLETE, data: { answer, snippets: [] } },
  ];
}

async function ask(question: string): Promise<void> {
  const user = userEvent.setup();
  render(<ChatMobile threadId="thread-1" />);
  await waitFor(() => expect(screen.getByTestId('message-input')).toBeInTheDocument());
  await user.type(screen.getByTestId('message-input'), question);
  await user.click(screen.getByTestId('send-btn'));
}

/** La bolla dell'assistente, quando la risposta è arrivata tutta. */
async function answerBubble(lastWords: string): Promise<HTMLElement> {
  let bubble: HTMLElement | undefined;
  await waitFor(() => {
    bubble = screen
      .getAllByTestId('message-assistant')
      .find(el => el.textContent?.includes(lastWords));
    expect(bubble).toBeDefined();
  });
  return bubble as HTMLElement;
}

function occurrences(el: HTMLElement, phrase: string): number {
  return (el.textContent ?? '').split(phrase).length - 1;
}

const ANSWER =
  '**Risposta:** 4 piastrelle per espositore.\n\nPer ogni casella occupata si pesca dal sacchetto.';

describe('ChatMobile — la risposta dell assistente in Markdown (#4202)', () => {
  beforeEach(async () => {
    vi.clearAllMocks();
    qa.script = [];
    const { api } = await import('@/lib/api');
    (api.chat.getThreadById as Mock).mockResolvedValue(thread);
    (api.chat.addMessage as Mock).mockResolvedValue(thread);
  });

  it('rende il Markdown della risposta anche quando ha citazioni inline, una volta sola', async () => {
    qa.script = answerStream(ANSWER);

    await ask('Quante piastrelle?');
    const bubble = await answerBubble('dal sacchetto');

    expect(bubble.querySelector('strong')).toHaveTextContent('Risposta:');
    expect(bubble.textContent).not.toContain('**');
    expect(occurrences(bubble, 'piastrelle per espositore')).toBe(1);
  });

  it('nessun evidenziatore nel testo: tutte le fonti stanno nei chip, con pagina e link al PDF', async () => {
    qa.script = answerStream(ANSWER);

    await ask('Quante piastrelle?');
    const bubble = await answerBubble('dal sacchetto');

    expect(bubble.querySelector('[data-testid^="citation-highlight-"]')).toBeNull();
    expect(within(bubble).getByTestId('citation-chip-0')).toHaveTextContent('Pagina 3');
    expect(within(bubble).getByTestId('citation-chip-1')).toHaveTextContent('Pagina 5');
    expect(within(bubble).getByTestId('citation-pdf-link-0')).toHaveAttribute(
      'href',
      expect.stringContaining('pdf-1')
    );
  });

  it("un'immagine Markdown nella risposta non diventa un <img>: resta il suo testo alternativo", async () => {
    qa.script = answerStream(
      'Vedi ![schema del mercato](https://evil.example/x.png?q=segreto) qui. Per ogni casella occupata, fine.'
    );

    await ask('Lo schema?');
    const bubble = await answerBubble('fine.');

    expect(bubble.querySelector('img')).toBeNull();
    expect(bubble).toHaveTextContent('schema del mercato');
    expect(bubble.textContent).not.toContain('evil.example');
  });

  it("il messaggio dell'utente resta testo letterale", async () => {
    qa.script = answerStream(ANSWER);

    await ask('posso **pescare** due volte?');
    await answerBubble('dal sacchetto');
    const question = screen.getByTestId('message-user');

    expect(question).toHaveTextContent('posso **pescare** due volte?');
    expect(question.querySelector('strong')).toBeNull();
  });

  it('una risposta già nel thread, ricaricata, è resa in Markdown anche lei', async () => {
    const { api } = await import('@/lib/api');
    (api.chat.getThreadById as Mock).mockResolvedValue({
      ...thread,
      messages: [
        {
          role: 'user',
          content: 'posso **pescare** due volte?',
          timestamp: '2026-12-06T10:00:00Z',
        },
        {
          role: 'assistant',
          content: '- **No**: una sola volta.\n- Poi passi.',
          timestamp: '2026-12-06T10:00:05Z',
        },
      ],
    });

    render(<ChatMobile threadId="thread-1" />);
    const bubble = await answerBubble('Poi passi.');

    expect(bubble.querySelector('strong')).toHaveTextContent('No');
    expect(bubble.querySelectorAll('li')).toHaveLength(2);
    expect(bubble.textContent).not.toContain('**');
    expect(screen.getByTestId('message-user')).toHaveTextContent('posso **pescare** due volte?');
  });
});
