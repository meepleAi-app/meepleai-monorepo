import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach } from 'vitest';

// Mock CitationPdfTab to avoid cascading imports of react-pdf + api.knowledgeBase
// (CitationModal lazy-mounts it only when user clicks PDF tab — not exercised here)
vi.mock('../CitationPdfTab', () => ({
  CitationPdfTab: () => null,
}));

vi.mock('@/lib/api/clients/chatClient', () => ({
  qaStream: vi.fn(),
}));

vi.mock('@/lib/api', () => ({
  api: {
    chat: {
      getThreadsByGame: vi.fn().mockResolvedValue([]),
    },
  },
}));

import {
  QA_TOO_MANY_REQUESTS_MESSAGE,
  QaTooManyRequestsError,
} from '@/components/chat-unified/qaStreamErrors';
import { qaStream } from '@/lib/api/clients/chatClient';
import { api } from '@/lib/api';
import { GameChatTab } from '../GameChatTab';

async function* mockStream(events: Array<{ type: number; data: unknown }>) {
  for (const e of events) yield e;
}

const sampleCitation = {
  documentId: 'd1',
  pageNumber: 12,
  snippet: 'ogni potere…',
  relevanceScore: 0.95,
  copyrightTier: 'full' as const,
};

const happyEvents = [
  { type: 7, data: 'Sì, ' },
  { type: 7, data: 'ogni potere si attiva ogni volta.' },
  { type: 4, data: { confidence: 0.92, Citations: [sampleCitation] } },
];

const lowConfEvents = [
  { type: 7, data: 'Non sono certo, probabilmente si rimescolano gli scarti.' },
  {
    type: 4,
    data: {
      confidence: 0.42,
      Citations: [{ ...sampleCitation, pageNumber: 6, snippet: 'fine mazzo', documentId: 'd2' }],
    },
  },
];

const oocEvents = [
  { type: 7, data: 'Non ho informazioni su Tainted Grail.' },
  { type: 4, data: { confidence: 0.0, Citations: [] } },
];

describe('GameChatTab', () => {
  beforeEach(() => {
    vi.mocked(qaStream).mockReset();
    vi.mocked(api.chat.getThreadsByGame).mockReset();
    vi.mocked(api.chat.getThreadsByGame).mockResolvedValue([]);
  });

  it('renders empty state with input bar and suggested prompts', () => {
    render(<GameChatTab gameId="wingspan" />);
    expect(screen.getByPlaceholderText(/scrivi/i)).toBeInTheDocument();
  });

  // #5315: the chat is a page of its own now (`/library/[gameId]/agent`). Its side column listed «recent
  // conversations» from an empty list nobody filled, so it always said there were none, even with earlier messages.
  it('does not claim there are no recent conversations', () => {
    render(<GameChatTab gameId="wingspan" gameTitle="Wingspan" />);

    expect(screen.queryByText('Nessuna conversazione recente.')).not.toBeInTheDocument();
    expect(screen.queryByRole('complementary')).not.toBeInTheDocument();
  });

  it('happy path: ask → user bubble + agent bubble + citation chip + alta badge', async () => {
    vi.mocked(qaStream).mockReturnValueOnce(mockStream(happyEvents) as any);
    render(<GameChatTab gameId="wingspan" />);
    fireEvent.change(screen.getByRole('textbox'), { target: { value: 'q?' } });
    fireEvent.click(screen.getByRole('button', { name: /invia/i }));
    await waitFor(() => expect(screen.getByText(/Sì, ogni potere/)).toBeInTheDocument());
    expect(screen.getByText('q?')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /p\. ?12/ })).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveAttribute('data-tier', 'alta');
  });

  it('keeps the question box disabled while the answer streams, and frees it at the end', async () => {
    // #5062: the E2E spec of the streaming (agent/chat-streaming.spec.ts) is gone with the routes it used; this is
    // the one behaviour of it no other test asserted on the game chat.
    let finish!: () => void;
    const finished = new Promise<void>(resolve => {
      finish = resolve;
    });
    async function* gatedStream() {
      yield { type: 7, data: 'Sì, ' };
      await finished;
      yield { type: 4, data: { confidence: 0.92, Citations: [] } };
    }
    vi.mocked(qaStream).mockReturnValueOnce(gatedStream() as any);
    render(<GameChatTab gameId="wingspan" />);
    fireEvent.change(screen.getByRole('textbox'), { target: { value: 'q?' } });
    fireEvent.click(screen.getByRole('button', { name: /invia/i }));

    // The answer is shown once it is complete: while the stream waits, the box stays disabled.
    await waitFor(() => expect(screen.getByRole('textbox')).toBeDisabled());
    expect(screen.queryByText(/Sì,/)).not.toBeInTheDocument();

    finish();
    await waitFor(() => expect(screen.getByText(/Sì,/)).toBeInTheDocument());
    expect(screen.getByRole('textbox')).toBeEnabled();
  });

  it('low confidence path: shows disclaimer + bassa badge', async () => {
    vi.mocked(qaStream).mockReturnValueOnce(mockStream(lowConfEvents) as any);
    render(<GameChatTab gameId="wingspan" />);
    fireEvent.change(screen.getByRole('textbox'), { target: { value: 'edge?' } });
    fireEvent.click(screen.getByRole('button', { name: /invia/i }));
    await waitFor(() => expect(screen.getByText(/non sono certo/i)).toBeInTheDocument());
    expect(screen.getByRole('status')).toHaveAttribute('data-tier', 'bassa');
  });

  // #5300: i pulsanti di una risposta fuori contesto avevano `onClick: () => {}`.
  describe('out-of-context path', () => {
    async function askOutOfContext(question: string, events = oocEvents) {
      vi.mocked(qaStream).mockReturnValueOnce(mockStream(events) as any);
      fireEvent.change(screen.getByRole('textbox'), { target: { value: question } });
      fireEvent.click(screen.getByRole('button', { name: /invia/i }));
    }

    it('«Cambia gioco» porta alla libreria, dove si cambia gioco', async () => {
      render(<GameChatTab gameId="wingspan" />);
      await askOutOfContext('tg?');
      const link = await screen.findByRole('link', { name: /cambia gioco/i });
      expect(link).toHaveAttribute('href', '/library');
    });

    it('non offre «Cerca un agente»: l’agente è uno solo', async () => {
      render(<GameChatTab gameId="wingspan" />);
      await askOutOfContext('tg?');
      await screen.findByRole('link', { name: /cambia gioco/i });
      expect(screen.queryByText(/cerca un agente/i)).not.toBeInTheDocument();
    });

    it('mostra il testo della risposta, non solo i pulsanti', async () => {
      render(<GameChatTab gameId="wingspan" />);
      await askOutOfContext('tg?');
      await screen.findByRole('link', { name: /cambia gioco/i });
      expect(screen.getByText(/non ho informazioni su tainted grail/i)).toBeInTheDocument();
    });

    it('«Resta qui» chiude i pulsanti e lascia la risposta', async () => {
      render(<GameChatTab gameId="wingspan" />);
      await askOutOfContext('tg?');
      fireEvent.click(await screen.findByRole('button', { name: /resta qui/i }));
      expect(screen.queryByRole('link', { name: /cambia gioco/i })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /resta qui/i })).not.toBeInTheDocument();
      expect(screen.getByText(/non ho informazioni su tainted grail/i)).toBeInTheDocument();
    });

    it('«Resta qui» riporta il focus nel campo della domanda', async () => {
      render(<GameChatTab gameId="wingspan" />);
      await askOutOfContext('tg?');
      fireEvent.click(await screen.findByRole('button', { name: /resta qui/i }));
      expect(screen.getByRole('textbox')).toHaveFocus();
    });

    it('«Resta qui» chiude solo i pulsanti della sua risposta', async () => {
      const gloomhavenEvents = [
        { type: 7, data: 'Non ho informazioni su Gloomhaven.' },
        { type: 4, data: { confidence: 0.0, Citations: [] } },
      ];
      render(<GameChatTab gameId="wingspan" />);
      await askOutOfContext('tg?');
      await screen.findByRole('link', { name: /cambia gioco/i });
      await askOutOfContext('e Gloomhaven?', gloomhavenEvents);
      const bubbleOf = (text: RegExp) =>
        screen.getByText(text).closest<HTMLElement>('[data-testid="chat-bubble"]')!;
      await waitFor(() => expect(bubbleOf(/su gloomhaven/i)).toBeInTheDocument());

      fireEvent.click(
        within(bubbleOf(/su gloomhaven/i)).getByRole('button', { name: /resta qui/i })
      );

      const tainted = within(bubbleOf(/su tainted grail/i));
      expect(tainted.getByRole('link', { name: /cambia gioco/i })).toBeInTheDocument();
      expect(tainted.getByRole('button', { name: /resta qui/i })).toBeInTheDocument();
      const gloomhaven = within(bubbleOf(/su gloomhaven/i));
      expect(gloomhaven.queryByRole('link', { name: /cambia gioco/i })).not.toBeInTheDocument();
      expect(gloomhaven.queryByRole('button', { name: /resta qui/i })).not.toBeInTheDocument();
    });
  });

  it('citation chip click opens CitationModal', async () => {
    vi.mocked(qaStream).mockReturnValueOnce(mockStream(happyEvents) as any);
    render(<GameChatTab gameId="wingspan" />);
    fireEvent.change(screen.getByRole('textbox'), { target: { value: 'q?' } });
    fireEvent.click(screen.getByRole('button', { name: /invia/i }));
    await waitFor(() => screen.getByRole('button', { name: /p\. ?12/ }));
    fireEvent.click(screen.getByRole('button', { name: /p\. ?12/ }));
    expect(screen.getByRole('dialog')).toBeInTheDocument();
    // KB button hidden until G4 → onOpenInKb undefined
    expect(screen.queryByRole('button', { name: /apri nella kb/i })).not.toBeInTheDocument();
  });

  // ─── G2 fast resume tests ───────────────────────────────

  it('shows skeleton bubbles while hydrating', () => {
    // Make getThreadsByGame never resolve → isHydrating stays true
    vi.mocked(api.chat.getThreadsByGame).mockReturnValueOnce(new Promise(() => {}));
    render(<GameChatTab gameId="wingspan" />);
    expect(screen.getAllByTestId('chat-bubble-skeleton').length).toBeGreaterThan(0);
  });

  it('shows ChatHistoryBanner when historical messages + new messages exist', async () => {
    const thread = {
      id: 'thread-1',
      gameId: 'wingspan',
      agentId: null,
      agentType: null,
      title: 'Test',
      createdAt: '2026-05-10T00:00:00Z',
      lastMessageAt: '2026-05-10T10:00:00Z',
      messageCount: 1,
      messages: [{ content: 'old historical', role: 'user', timestamp: '2026-05-10T10:00:00Z' }],
    };
    vi.mocked(api.chat.getThreadsByGame).mockResolvedValueOnce([thread] as any);
    vi.mocked(qaStream).mockReturnValueOnce(mockStream(happyEvents) as any);

    render(<GameChatTab gameId="wingspan" />);
    await waitFor(() => expect(screen.getByText('old historical')).toBeInTheDocument());

    // No banner yet (only historical, no new)
    expect(screen.queryByRole('note')).not.toBeInTheDocument();

    // User asks new question
    fireEvent.change(screen.getByRole('textbox'), { target: { value: 'new q?' } });
    fireEvent.click(screen.getByRole('button', { name: /invia/i }));
    await waitFor(() => expect(screen.getByText(/Sì, ogni potere/)).toBeInTheDocument());

    // Banner now visible
    expect(screen.getByRole('note')).toBeInTheDocument();
  });

  it('does NOT show ChatHistoryBanner when only historical messages (no new yet)', async () => {
    const thread = {
      id: 'thread-1',
      gameId: 'wingspan',
      agentId: null,
      agentType: null,
      title: 'Test',
      createdAt: '2026-05-10T00:00:00Z',
      lastMessageAt: '2026-05-10T10:00:00Z',
      messageCount: 1,
      messages: [{ content: 'old only', role: 'user', timestamp: '2026-05-10T10:00:00Z' }],
    };
    vi.mocked(api.chat.getThreadsByGame).mockResolvedValueOnce([thread] as any);

    render(<GameChatTab gameId="wingspan" />);
    await waitFor(() => expect(screen.getByText('old only')).toBeInTheDocument());
    expect(screen.queryByRole('note')).not.toBeInTheDocument();
  });

  /**
   * #4168 (5g-b): la domanda fermata dalla quota del piano. Prima di questo test la chat in partita
   * non mostrava niente quando lo stream finiva con un errore: la domanda restava lì, senza
   * risposta e senza un perché. Per la quota mostra l'avviso, con i numeri del piano e l'ora in cui riparte.
   */
  it('plan quota: shows the notice without a way to the plans, and keeps the question', async () => {
    vi.mocked(qaStream).mockReturnValueOnce(
      mockStream([
        {
          type: 5,
          data: {
            errorMessage: 'Tier limit exceeded: AgentQuery (3/3)',
            errorCode: 'TIER_LIMIT_EXCEEDED',
            current: 3,
            max: 3,
            upgradeUrl: '/pricing',
          },
        },
      ]) as any
    );
    render(<GameChatTab gameId="wingspan" />);
    fireEvent.change(screen.getByRole('textbox'), { target: { value: 'q?' } });
    fireEvent.click(screen.getByRole('button', { name: /invia/i }));

    const notice = await screen.findByTestId('tier-limit-exceeded');
    expect(notice).toHaveTextContent('Hai usato 3 domande su 3 del tuo piano');
    expect(within(notice).queryByRole('link')).toBeNull();
    expect(notice).not.toHaveTextContent(/piani|Premium|acquista/i);
    expect(screen.getByText('q?')).toBeInTheDocument();
    expect(screen.queryByText(/Tier limit exceeded/)).not.toBeInTheDocument();
  });

  it('plan quota: the notice goes away with the next question', async () => {
    vi.mocked(qaStream).mockReturnValueOnce(
      mockStream([
        { type: 5, data: { errorCode: 'TIER_LIMIT_EXCEEDED', current: 3, max: 3 } },
      ]) as any
    );
    render(<GameChatTab gameId="wingspan" />);
    fireEvent.change(screen.getByRole('textbox'), { target: { value: 'q?' } });
    fireEvent.click(screen.getByRole('button', { name: /invia/i }));
    await screen.findByTestId('tier-limit-exceeded');

    vi.mocked(qaStream).mockReturnValueOnce(mockStream(happyEvents) as any);
    fireEvent.change(screen.getByRole('textbox'), { target: { value: 'q2?' } });
    fireEvent.click(screen.getByRole('button', { name: /invia/i }));

    await waitFor(() => expect(screen.getByText(/Sì, ogni potere/)).toBeInTheDocument());
    expect(screen.queryByTestId('tier-limit-exceeded')).not.toBeInTheDocument();
  });

  /**
   * #4388: il backend tiene aperte al massimo due risposte per utente e rifiuta la terza con 429.
   * La domanda resta e compare la frase che dice di aspettare; prima non compariva niente e la
   * richiesta rifiutata risaliva come promessa rifiutata, senza chi la gestisse.
   */
  it('too many open answers: keeps the question and says to wait', async () => {
    const refused = async function* () {
      throw new QaTooManyRequestsError();
      yield happyEvents[2];
    };
    vi.mocked(qaStream).mockReturnValueOnce(refused() as any);
    render(<GameChatTab gameId="wingspan" />);
    fireEvent.change(screen.getByRole('textbox'), { target: { value: 'q?' } });
    fireEvent.click(screen.getByRole('button', { name: /invia/i }));

    expect(await screen.findByTestId('answer-refusal')).toHaveTextContent(
      QA_TOO_MANY_REQUESTS_MESSAGE
    );
    expect(screen.getByText('q?')).toBeInTheDocument();
  });

  it('too many open answers: the notice goes away with the next question', async () => {
    const refused = async function* () {
      throw new QaTooManyRequestsError();
      yield happyEvents[2];
    };
    vi.mocked(qaStream).mockReturnValueOnce(refused() as any);
    render(<GameChatTab gameId="wingspan" />);
    fireEvent.change(screen.getByRole('textbox'), { target: { value: 'q?' } });
    fireEvent.click(screen.getByRole('button', { name: /invia/i }));
    await screen.findByTestId('answer-refusal');

    vi.mocked(qaStream).mockReturnValueOnce(mockStream(happyEvents) as any);
    fireEvent.change(screen.getByRole('textbox'), { target: { value: 'q2?' } });
    fireEvent.click(screen.getByRole('button', { name: /invia/i }));

    await waitFor(() => expect(screen.getByText(/Sì, ogni potere/)).toBeInTheDocument());
    expect(screen.queryByTestId('answer-refusal')).not.toBeInTheDocument();
  });

  /**
   * #4332: un errore vero dello stream, che non è né la quota né il 429. `ask` rifiuta — è il
   * contratto dell'hook, fissato in `useGameChat.test.tsx` — e `GameChatTab` faceva
   * `void chat.ask(q)`, senza un catch e senza leggere `isError`: la domanda restava lì, senza
   * risposta e senza un perché, e il rifiuto risaliva come promessa non gestita.
   */
  describe('stream error (#4332)', () => {
    const failing = (error: Error) =>
      async function* () {
        throw error;
        yield happyEvents[2];
      };

    function ask(question: string) {
      fireEvent.change(screen.getByRole('textbox'), { target: { value: question } });
      fireEvent.click(screen.getByRole('button', { name: /invia/i }));
    }

    it('an error event says the answer did not arrive, in Italian, and keeps the question', async () => {
      vi.mocked(qaStream).mockReturnValueOnce(
        mockStream([
          { type: 5, data: { errorCode: 'AI_PROVIDER_UNAVAILABLE', message: 'upstream 503' } },
        ]) as any
      );
      render(<GameChatTab gameId="wingspan" />);
      ask('q?');

      expect(await screen.findByTestId('answer-error')).toHaveTextContent(
        'Il servizio AI è temporaneamente non disponibile. Riprova tra qualche minuto.'
      );
      expect(screen.getByText('q?')).toBeInTheDocument();
      expect(screen.queryByText(/upstream 503/)).not.toBeInTheDocument();
    });

    it('an unknown code gets the generic sentence, never the backend text', async () => {
      vi.mocked(qaStream).mockReturnValueOnce(
        mockStream([
          {
            type: 5,
            data: {
              errorCode: 'INTERNAL_ERROR',
              message: 'An error occurred: Npgsql.PostgresException 42P01',
            },
          },
        ]) as any
      );
      render(<GameChatTab gameId="wingspan" />);
      ask('q?');

      expect(await screen.findByTestId('answer-error')).toHaveTextContent(
        'La risposta non è arrivata. Riprova tra poco.'
      );
      expect(screen.queryByText(/Npgsql|An error occurred/)).not.toBeInTheDocument();
    });

    it('a stream cut off before its result says the answer was interrupted', async () => {
      // Un proxy che taglia a metà: qualche token, poi la connessione si chiude pulita.
      vi.mocked(qaStream).mockReturnValueOnce(mockStream([{ type: 7, data: 'Cinque ' }]) as any);
      render(<GameChatTab gameId="wingspan" />);
      ask('q?');

      expect(await screen.findByTestId('answer-error')).toHaveTextContent(
        'La risposta si è interrotta prima della fine, quindi non è completa. Riprova a chiedere.'
      );
      expect(screen.getByText('q?')).toBeInTheDocument();
      expect(screen.getByRole('textbox')).toBeEnabled();
    });

    it('a transport failure gets a generic sentence, not the raw error', async () => {
      vi.mocked(qaStream).mockReturnValueOnce(
        failing(new Error('QA stream failed: HTTP 500'))() as any
      );
      render(<GameChatTab gameId="wingspan" />);
      ask('q?');

      expect(await screen.findByTestId('answer-error')).toHaveTextContent(
        'La risposta non è arrivata. Riprova tra poco.'
      );
      expect(screen.queryByText(/HTTP 500/)).not.toBeInTheDocument();
    });

    it('the user can ask again, and the notice goes away with the next question', async () => {
      vi.mocked(qaStream).mockReturnValueOnce(failing(new Error('boom'))() as any);
      render(<GameChatTab gameId="wingspan" />);
      ask('q?');
      await screen.findByTestId('answer-error');
      expect(screen.getByRole('textbox')).toBeEnabled();

      vi.mocked(qaStream).mockReturnValueOnce(mockStream(happyEvents) as any);
      ask('q2?');

      await waitFor(() => expect(screen.getByText(/Sì, ogni potere/)).toBeInTheDocument());
      expect(screen.queryByTestId('answer-error')).not.toBeInTheDocument();
    });

    it('leaves no unhandled promise rejection behind', async () => {
      const unhandled = vi.fn();
      process.on('unhandledRejection', unhandled);
      try {
        vi.mocked(qaStream).mockReturnValueOnce(failing(new Error('boom'))() as any);
        render(<GameChatTab gameId="wingspan" />);
        ask('q?');
        await screen.findByTestId('answer-error');
        // Node segnala un rifiuto non gestito a fine tick: lascia girare il ciclo degli eventi.
        await new Promise(resolve => setTimeout(resolve, 20));

        expect(unhandled).not.toHaveBeenCalled();
      } finally {
        process.off('unhandledRejection', unhandled);
      }
    });
  });

  // #4988: il Tutor risponde in Markdown, e la bolla lo mostrava come testo (asterischi letterali,
  // elenco schiacciato in un paragrafo).
  describe('Markdown nelle risposte', () => {
    function answer(text: string) {
      return mockStream([
        { type: 7, data: text },
        { type: 4, data: { confidence: 0.92, Citations: [sampleCitation] } },
      ]);
    }

    function send(question: string) {
      fireEvent.change(screen.getByRole('textbox'), { target: { value: question } });
      fireEvent.click(screen.getByRole('button', { name: /invia/i }));
    }

    function agentBubble(): HTMLElement {
      const bubble = screen
        .getAllByTestId('chat-bubble')
        .find(b => b.getAttribute('data-role') === 'agent');
      if (!bubble) throw new Error('no agent bubble');
      return bubble;
    }

    it('rende grassetto ed elenco nella risposta del Tutor', async () => {
      vi.mocked(qaStream).mockReturnValueOnce(
        answer(
          '- Prendi **tutti** i cammelli.\n- Non puoi prendere merci e cammelli insieme.'
        ) as any
      );
      render(<GameChatTab gameId="jaipur" />);
      send('quanti cammelli?');

      await waitFor(() => expect(agentBubble().querySelector('strong')).not.toBeNull());
      const bubble = agentBubble();
      expect(bubble.querySelector('strong')).toHaveTextContent('tutti');
      expect(bubble.querySelectorAll('li')).toHaveLength(2);
      expect(bubble).not.toHaveTextContent('**');
    });

    it('lascia il messaggio dell’utente come testo semplice', async () => {
      vi.mocked(qaStream).mockReturnValueOnce(answer('ok') as any);
      render(<GameChatTab gameId="jaipur" />);
      send('posso **pescare** due volte?');

      const userBubble = await screen.findByText('posso **pescare** due volte?');
      expect(userBubble.closest('[data-role="user"]')?.querySelector('strong')).toBeNull();
    });

    it('non interpreta l’HTML nella risposta del Tutor', async () => {
      vi.mocked(qaStream).mockReturnValueOnce(
        answer('Vedi <img src="x" alt="iniettata"> la pagina 3.') as any
      );
      render(<GameChatTab gameId="jaipur" />);
      send('pagina?');

      await waitFor(() => expect(agentBubble()).toHaveTextContent(/la pagina 3/));
      expect(agentBubble().querySelector('img')).toBeNull();
    });

    // The answer is model output fed by user-uploaded rulebooks: a Markdown image would make the
    // browser request any https URL the text names, with no click (img-src allows https:).
    it('non carica le immagini Markdown della risposta: ne mostra solo il testo alternativo', async () => {
      vi.mocked(qaStream).mockReturnValueOnce(
        answer('Vedi ![schema del mercato](https://evil.example/x.png?q=segreto) qui.') as any
      );
      render(<GameChatTab gameId="jaipur" />);
      send('schema?');

      await waitFor(() => expect(agentBubble()).toHaveTextContent(/schema del mercato/));
      expect(agentBubble().querySelector('img')).toBeNull();
    });

    // Come si vede il link (colore, sottolineatura) jsdom non lo calcola: lo stile sta in
    // AssistantMarkdown, condiviso con la chat (#4202), e si verifica nel browser.
    it('apre i link della risposta senza referrer né opener', async () => {
      vi.mocked(qaStream).mockReturnValueOnce(
        answer('Il [regolamento](https://example.com/jaipur.pdf) lo spiega.') as any
      );
      render(<GameChatTab gameId="jaipur" />);
      send('dove?');

      await waitFor(() => expect(agentBubble().querySelector('a')).not.toBeNull());
      const link = within(agentBubble()).getByRole('link', { name: 'regolamento' });
      expect(link).toHaveAttribute('href', 'https://example.com/jaipur.pdf');
      expect(link.getAttribute('rel')?.split(' ')).toEqual(
        expect.arrayContaining(['noopener', 'noreferrer', 'nofollow'])
      );
      expect(link).toHaveAttribute('target', '_blank');
    });
  });

  // #4999 (ADR-098 §5): il game-chat mostra l'intento del thread, in sola lettura. Prima aveva un suo
  // «agente» tutor/arbitro che viveva solo nel client: l'intestazione diceva «Tutor» qualunque fosse
  // l'intento con cui il server rispondeva, e «Arbitro» cambiava l'etichetta e nient'altro.
  describe('intento del thread (#4999)', () => {
    function threadWith(agentType: string | null) {
      return {
        id: 'thread-1',
        gameId: 'wingspan',
        agentId: null,
        agentType,
        title: 'Test',
        createdAt: '2026-05-10T00:00:00Z',
        lastMessageAt: '2026-05-10T10:00:00Z',
        messageCount: 1,
        messages: [
          { content: 'domanda di prima', role: 'user', timestamp: '2026-05-10T10:00:00Z' },
        ],
      };
    }

    async function renderHydrated(threads: unknown[]) {
      vi.mocked(api.chat.getThreadsByGame).mockResolvedValueOnce(threads as any);
      render(<GameChatTab gameId="wingspan" />);
      await waitFor(() => expect(screen.queryAllByTestId('chat-bubble-skeleton')).toHaveLength(0));
      return screen.getByTestId('game-chat-header');
    }

    it('su un thread «secca» l intestazione dice «Risposta secca», e niente permette di cambiarlo', async () => {
      const header = await renderHydrated([threadWith('secca')]);

      expect(header).toHaveTextContent('Risposta secca');
      expect(header).not.toHaveTextContent(/tutor/i);
      expect(within(header).queryAllByRole('button')).toHaveLength(0);
      expect(screen.queryByText(/arbitro/i)).not.toBeInTheDocument();
      expect(screen.queryByRole('group', { name: /agente|intento/i })).not.toBeInTheDocument();
    });

    it('senza thread l intestazione dice «Auto»', async () => {
      const header = await renderHydrated([]);

      expect(header).toHaveTextContent('Auto');
      expect(header).not.toHaveTextContent(/tutor/i);
    });

    it('un intento ritirato salvato sul thread si legge «Auto», come lo legge il server', async () => {
      const header = await renderHydrated([threadWith('arbitro')]);

      expect(header).toHaveTextContent('Auto');
      expect(screen.queryByText(/arbitro/i)).not.toBeInTheDocument();
    });

    it('il nome dell assistente non dipende dall intento: né «Tutor» né «Arbitro»', async () => {
      const header = await renderHydrated([threadWith('tutor')]);
      expect(header).toHaveTextContent('Tutor');

      expect(screen.getByRole('textbox')).not.toHaveAttribute(
        'placeholder',
        expect.stringMatching(/tutor|arbitro/i)
      );
      vi.mocked(qaStream).mockReturnValueOnce(mockStream(happyEvents) as any);
      fireEvent.change(screen.getByRole('textbox'), { target: { value: 'q?' } });
      fireEvent.click(screen.getByRole('button', { name: /invia/i }));
      await waitFor(() => expect(screen.getByText(/Sì, ogni potere/)).toBeInTheDocument());

      const answer = screen
        .getAllByTestId('chat-bubble')
        .find(b => b.getAttribute('data-role') === 'agent')!;
      expect(within(answer).getByText('Assistente')).toBeInTheDocument();
      expect(answer).not.toHaveTextContent(/tutor|arbitro/i);
    });
  });
});
