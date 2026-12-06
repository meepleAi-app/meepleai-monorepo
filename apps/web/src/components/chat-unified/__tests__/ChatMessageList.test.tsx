/**
 * ChatMessageList Tests
 *
 * Windowed slice tests (pre-existing) + characterization tests (#292 prereq).
 *
 * The characterization tests pin behavior of:
 * - Feedback round-trip (helpful / not-helpful / error silent-fail)
 * - Streaming token accumulation
 * - Per-message feedback state isolation
 * - Feedback button visibility based on gameId/threadId
 *
 * Added as safety net before ChatMessageList is refactored (Issue #292).
 * See docs/development/chat-message-list-behavior-baseline.md for rationale.
 */

import React from 'react';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach, type Mock } from 'vitest';

import {
  ChatMessageList,
  type ChatMessageItem,
  type StreamStateForMessages,
} from '../ChatMessageList';

// ── Mocks ─────────────────────────────────────────────────────────────────────

vi.mock('../TtsSpeakerButton', () => ({
  TtsSpeakerButton: () => null,
}));
vi.mock('../RuleSourceCard', () => ({
  RuleSourceCard: () => null,
}));
vi.mock('../ResponseMetaBadge', () => ({
  ResponseMetaBadge: () => null,
}));
vi.mock('../TechnicalDetailsPanel', () => ({
  TechnicalDetailsPanel: () => null,
}));

// FeedbackButtons stub — exposes minimal API for tests to drive feedback flow
vi.mock('@/components/ui/meeple/feedback-buttons', () => ({
  FeedbackButtons: ({
    value,
    onFeedbackChange,
    isLoading,
  }: {
    value: 'helpful' | 'not-helpful' | null;
    onFeedbackChange: (v: 'helpful' | 'not-helpful' | null, comment?: string) => void;
    isLoading: boolean;
    showCommentOnNegative?: boolean;
    size?: string;
  }) => (
    <div
      data-testid="feedback-buttons"
      data-value={value ?? 'null'}
      data-loading={String(isLoading)}
    >
      <button type="button" onClick={() => onFeedbackChange('helpful')}>
        Helpful
      </button>
      <button type="button" onClick={() => onFeedbackChange('not-helpful', 'Bad response')}>
        Not helpful
      </button>
    </div>
  ),
}));

// api mock — shared across tests
const submitKbFeedbackMock = vi.fn();
vi.mock('@/lib/api', () => ({
  api: {
    knowledgeBase: {
      submitKbFeedback: (...args: unknown[]) => submitKbFeedbackMock(...args),
    },
  },
}));

// ── Helpers ───────────────────────────────────────────────────────────────────

const baseStream: StreamStateForMessages = {
  isStreaming: false,
  currentAnswer: '',
  statusMessage: null,
  strategyTier: null,
  executionId: null,
  debugSteps: [],
  modelDowngrade: null,
};

function makeMessages(count: number): ChatMessageItem[] {
  return Array.from({ length: count }, (_, i) => ({
    id: `msg-${i}`,
    role: (i % 2 === 0 ? 'user' : 'assistant') as 'user' | 'assistant',
    content: `Messaggio numero ${i}`,
  }));
}

const defaultProps = {
  streamState: baseStream,
  isEditor: false,
  isAdmin: false,
  isTtsSupported: false,
  ttsEnabled: false,
  isSpeaking: false,
  onSpeak: vi.fn(),
  onStopSpeaking: vi.fn(),
  messagesEndRef: { current: null } as React.RefObject<HTMLDivElement | null>,
};

// ── Tests: Windowed slice (pre-existing) ──────────────────────────────────────

describe('ChatMessageList — windowed slice', () => {
  it('renders all messages when count is ≤ 50', () => {
    const messages = makeMessages(10);
    render(<ChatMessageList {...defaultProps} messages={messages} />);
    expect(screen.getAllByTestId(/^message-/).length).toBe(10);
    expect(screen.queryByRole('button', { name: /messaggi precedenti/ })).toBeNull();
  });

  it('renders only last 50 messages when count is 80', () => {
    const messages = makeMessages(80);
    render(<ChatMessageList {...defaultProps} messages={messages} />);
    expect(screen.getAllByTestId(/^message-/).length).toBe(50);
    expect(screen.getByText('Messaggio numero 79')).toBeInTheDocument();
    expect(screen.queryByText('Messaggio numero 0')).toBeNull();
  });

  it('shows "30 messaggi precedenti" button when 80 messages and window=50', () => {
    const messages = makeMessages(80);
    render(<ChatMessageList {...defaultProps} messages={messages} />);
    expect(screen.getByRole('button', { name: /30 messaggi precedenti/ })).toBeInTheDocument();
  });

  it('renders all 80 messages after clicking the button', () => {
    const messages = makeMessages(80);
    render(<ChatMessageList {...defaultProps} messages={messages} />);
    fireEvent.click(screen.getByRole('button', { name: /30 messaggi precedenti/ }));
    expect(screen.getAllByTestId(/^message-/).length).toBe(80);
    expect(screen.queryByRole('button', { name: /messaggi precedenti/ })).toBeNull();
  });

  it('shows empty state when messages array is empty', () => {
    render(<ChatMessageList {...defaultProps} messages={[]} />);
    expect(screen.getByText(/Inizia la conversazione/)).toBeInTheDocument();
  });

  it('shows streaming bubble when isStreaming is true', () => {
    render(
      <ChatMessageList
        {...defaultProps}
        messages={[]}
        streamState={{ ...baseStream, isStreaming: true, currentAnswer: 'risposta...' }}
      />
    );
    expect(screen.getByTestId('message-streaming')).toBeInTheDocument();
  });
});

// ── Tests: Characterization — Feedback flow (#292 safety net) ─────────────────

describe('ChatMessageList — feedback flow characterization', () => {
  beforeEach(() => {
    submitKbFeedbackMock.mockReset();
  });

  // #4168: il feedback si dà solo a una risposta salvata, cioè con l'id (UUID) del backend
  const assistantMessage: ChatMessageItem = {
    id: '11111111-1111-4111-8111-111111111111',
    role: 'assistant',
    content: 'Puoi giocare 3 carte.',
  };

  it('submits helpful feedback and calls api.knowledgeBase.submitKbFeedback with correct payload', async () => {
    submitKbFeedbackMock.mockResolvedValue(undefined);

    render(
      <ChatMessageList
        {...defaultProps}
        messages={[assistantMessage]}
        gameId="game-1"
        threadId="thread-42"
      />
    );

    const helpfulButton = screen.getByRole('button', { name: 'Helpful' });
    fireEvent.click(helpfulButton);

    await waitFor(() => {
      expect(submitKbFeedbackMock).toHaveBeenCalledWith('game-1', {
        chatSessionId: 'thread-42',
        messageId: '11111111-1111-4111-8111-111111111111',
        outcome: 'helpful',
        comment: undefined,
      });
    });
  });

  it('submits not-helpful feedback with comment and transforms outcome to snake_case', async () => {
    submitKbFeedbackMock.mockResolvedValue(undefined);

    render(
      <ChatMessageList
        {...defaultProps}
        messages={[assistantMessage]}
        gameId="game-1"
        threadId="thread-42"
      />
    );

    fireEvent.click(screen.getByRole('button', { name: 'Not helpful' }));

    await waitFor(() => {
      expect(submitKbFeedbackMock).toHaveBeenCalledWith('game-1', {
        chatSessionId: 'thread-42',
        messageId: '11111111-1111-4111-8111-111111111111',
        outcome: 'not_helpful',
        comment: 'Bad response',
      });
    });
  });

  it('silently swallows API errors on feedback submission (no error bubbles to user)', async () => {
    submitKbFeedbackMock.mockRejectedValue(new Error('Network down'));

    // If error bubbled, React would log or throw — capture console.error to ensure none
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    render(
      <ChatMessageList
        {...defaultProps}
        messages={[assistantMessage]}
        gameId="game-1"
        threadId="thread-42"
      />
    );

    fireEvent.click(screen.getByRole('button', { name: 'Helpful' }));

    await waitFor(() => {
      expect(submitKbFeedbackMock).toHaveBeenCalled();
    });

    // Key assertion: error did NOT re-throw or show toast (silent catch block at line 124-125)
    expect(consoleErrorSpy).not.toHaveBeenCalledWith(
      expect.stringContaining('Network down'),
      expect.anything()
    );

    consoleErrorSpy.mockRestore();
  });

  it('isolates feedback state per message — setting feedback on msg-1 does not affect msg-2', async () => {
    submitKbFeedbackMock.mockResolvedValue(undefined);

    const messages: ChatMessageItem[] = [
      { id: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', role: 'assistant', content: 'Risposta A' },
      { id: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', role: 'assistant', content: 'Risposta B' },
    ];

    render(
      <ChatMessageList {...defaultProps} messages={messages} gameId="game-1" threadId="thread-42" />
    );

    const feedbackStubs = screen.getAllByTestId('feedback-buttons');
    expect(feedbackStubs).toHaveLength(2);
    expect(feedbackStubs[0]).toHaveAttribute('data-value', 'null');
    expect(feedbackStubs[1]).toHaveAttribute('data-value', 'null');

    // Click helpful inside the first feedback stub
    const firstHelpful = feedbackStubs[0].querySelector('button') as HTMLButtonElement;
    fireEvent.click(firstHelpful);

    await waitFor(() => {
      // After the round-trip, msg-a should be 'helpful'; msg-b unchanged
      const updatedStubs = screen.getAllByTestId('feedback-buttons');
      expect(updatedStubs[0]).toHaveAttribute('data-value', 'helpful');
      expect(updatedStubs[1]).toHaveAttribute('data-value', 'null');
    });
  });

  it('hides feedback buttons on an answer that is not saved yet (#4168)', () => {
    // la bolla in streaming ha un id provvisorio: un feedback con quello il backend non lo trova
    render(
      <ChatMessageList
        {...defaultProps}
        messages={[{ ...assistantMessage, id: 'assistant-1791785013609' }]}
        gameId="game-1"
        threadId="thread-42"
      />
    );
    expect(screen.queryByTestId('feedback-buttons')).toBeNull();
  });

  it('hides feedback buttons when gameId is missing', () => {
    render(
      <ChatMessageList {...defaultProps} messages={[assistantMessage]} threadId="thread-42" />
    );
    expect(screen.queryByTestId('feedback-buttons')).toBeNull();
  });

  it('hides feedback buttons when threadId is missing', () => {
    render(<ChatMessageList {...defaultProps} messages={[assistantMessage]} gameId="game-1" />);
    expect(screen.queryByTestId('feedback-buttons')).toBeNull();
  });

  it('does NOT render feedback buttons on user messages', () => {
    const userMessage: ChatMessageItem = {
      id: 'msg-user-1',
      role: 'user',
      content: 'Quante carte posso giocare?',
    };
    render(
      <ChatMessageList
        {...defaultProps}
        messages={[userMessage]}
        gameId="game-1"
        threadId="thread-42"
      />
    );
    expect(screen.queryByTestId('feedback-buttons')).toBeNull();
  });
});

// ── Tests: Characterization — Streaming (#292 safety net) ─────────────────────

describe('ChatMessageList — streaming characterization', () => {
  it('updates streaming bubble content when currentAnswer changes across rerenders', () => {
    const { rerender } = render(
      <ChatMessageList
        {...defaultProps}
        messages={[]}
        streamState={{ ...baseStream, isStreaming: true, currentAnswer: 'Ciao' }}
      />
    );

    expect(screen.getByTestId('message-streaming')).toHaveTextContent('Ciao');

    rerender(
      <ChatMessageList
        {...defaultProps}
        messages={[]}
        streamState={{
          ...baseStream,
          isStreaming: true,
          currentAnswer: 'Ciao, come posso aiutarti?',
        }}
      />
    );

    expect(screen.getByTestId('message-streaming')).toHaveTextContent('Ciao, come posso aiutarti?');
  });

  it('shows status message with role="status" and aria-live="polite"', () => {
    render(
      <ChatMessageList
        {...defaultProps}
        messages={[]}
        streamState={{ ...baseStream, statusMessage: 'Collegamento in corso...' }}
      />
    );

    const status = screen.getByTestId('stream-status');
    expect(status).toHaveAttribute('role', 'status');
    expect(status).toHaveAttribute('aria-live', 'polite');
    expect(status).toHaveTextContent('Collegamento in corso...');
  });
});

// ── Tests: Typing indicator on assistant placeholder bubble ───────────────────

describe('ChatMessageList — typing indicator on assistant placeholder', () => {
  it('shows typing indicator on empty assistant message while isSending', () => {
    const messages: ChatMessageItem[] = [
      { id: 'u-1', role: 'user', content: 'Q?' },
      { id: 'a-1', role: 'assistant', content: '' },
    ];
    render(<ChatMessageList {...defaultProps} messages={messages} isSending />);
    expect(screen.getByTestId('chat-typing-indicator')).toBeInTheDocument();
  });

  it('hides typing indicator once the assistant message has content', () => {
    const messages: ChatMessageItem[] = [
      { id: 'u-1', role: 'user', content: 'Q?' },
      { id: 'a-1', role: 'assistant', content: 'Risposta in arrivo' },
    ];
    render(<ChatMessageList {...defaultProps} messages={messages} isSending />);
    expect(screen.queryByTestId('chat-typing-indicator')).toBeNull();
  });

  it('does not show typing indicator when isSending is false', () => {
    const messages: ChatMessageItem[] = [
      { id: 'u-1', role: 'user', content: 'Q?' },
      { id: 'a-1', role: 'assistant', content: '' },
    ];
    render(<ChatMessageList {...defaultProps} messages={messages} isSending={false} />);
    expect(screen.queryByTestId('chat-typing-indicator')).toBeNull();
  });
});

// ── Tests: la risposta dell'assistente (#4202) ────────────────────────────────

/** Il testo che si legge in `el`: senza il CSS dei `<style>` (l'avatar dell'assistente ne ha uno). */
function visibleText(el: HTMLElement): string {
  const copy = el.cloneNode(true) as HTMLElement;
  copy.querySelectorAll('style').forEach(style => style.remove());
  return copy.textContent ?? '';
}

/** Quante volte `phrase` compare nel testo di `el`. */
function occurrences(el: HTMLElement, phrase: string): number {
  return visibleText(el).split(phrase).length - 1;
}

describe('ChatMessageList — la risposta dell assistente, una volta e in Markdown (#4202)', () => {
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

  /**
   * La risposta come la lasciava ChatThreadView fino a #4202: con le citazioni inline dell'evento SSE.
   * Gli offset tagliano le parole a metà («Pe|r», «casell|a»), come quelli del matcher del backend.
   */
  function answerWithInlineCitations(content: string): ChatMessageItem {
    return {
      id: '22222222-2222-4222-8222-222222222222',
      role: 'assistant',
      content,
      snippets: SNIPPETS,
      inlineCitations: [
        {
          startOffset: Math.max(0, content.indexOf('Per ogni') + 2),
          endOffset: Math.max(1, content.indexOf('occupata') - 2),
          snippetIndex: 0,
          pageNumber: 3,
          pdfDocumentId: 'pdf-1',
          confidence: 0.9,
        },
      ],
    } as ChatMessageItem;
  }

  function renderAnswer(content: string): HTMLElement {
    render(
      <ChatMessageList
        {...defaultProps}
        messages={[
          { id: 'u-1', role: 'user', content: 'Quante piastrelle?' },
          answerWithInlineCitations(content),
        ]}
      />
    );
    return screen.getByTestId('message-assistant');
  }

  it('una risposta con citazioni inline compare una volta sola', () => {
    const answer = renderAnswer(ANSWER);

    // Non `getAllByText` sulla frase: l'evidenziatore la spezzava in più span, e il conteggio
    // sarebbe stato 1 anche con la risposta ripetuta.
    expect(occurrences(answer, 'piastrelle per espositore')).toBe(1);
    expect(occurrences(answer, 'si pesca dal sacchetto')).toBe(1);
  });

  it('rende il Markdown della risposta anche quando ha citazioni inline', () => {
    const answer = renderAnswer(ANSWER);

    expect(answer.querySelector('strong')).toHaveTextContent('Risposta:');
    expect(visibleText(answer)).not.toContain('**');
  });

  it("un'immagine Markdown nella risposta non diventa un <img>: resta il suo testo alternativo", () => {
    const answer = renderAnswer(
      'Vedi ![schema del mercato](https://evil.example/x.png?q=segreto) qui.'
    );

    expect(answer.querySelector('img')).toBeNull();
    expect(answer).toHaveTextContent('schema del mercato');
    expect(visibleText(answer)).not.toContain('evil.example');
  });

  it('nessun evidenziatore nel testo: tutte le fonti stanno nei chip, con pagina e link al PDF', () => {
    const answer = renderAnswer(ANSWER);

    expect(answer.querySelector('[data-testid^="citation-highlight-"]')).toBeNull();
    expect(within(answer).getByTestId('citation-chip-0')).toHaveTextContent('Pagina 3');
    expect(within(answer).getByTestId('citation-chip-1')).toHaveTextContent('Pagina 5');
    expect(within(answer).getByTestId('citation-pdf-link-0')).toHaveAttribute(
      'href',
      expect.stringContaining('pdf-1')
    );
  });

  it("il messaggio dell'utente resta testo letterale", () => {
    render(
      <ChatMessageList
        {...defaultProps}
        messages={[{ id: 'u-1', role: 'user', content: 'posso **pescare** due volte?' }]}
      />
    );
    const question = screen.getByTestId('message-user');

    expect(question).toHaveTextContent('posso **pescare** due volte?');
    expect(question.querySelector('strong')).toBeNull();
  });
});
