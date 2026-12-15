/**
 * #4998 — «Continua» chiede la seconda metà di una risposta sul thread aperto, anche su telefono.
 *
 * Il server ricava intento e cronologia dal thread (`chatId`): una continuazione senza `chatId`
 * veniva generata come `auto`, senza cronologia, anche su un thread `tutor` o `secca`.
 */

import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import React from 'react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { ANSWER_NOT_SAVED_MESSAGE, ChatMobile } from '../ChatMobile';
import { CONTINUATION_NOT_SAVED_MESSAGE } from '../persistAssistantAnswer';
import { QA_TOO_MANY_REQUESTS_MESSAGE, QaTooManyRequestsError } from '../qaStreamErrors';

vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: vi.fn(), back: vi.fn() }),
}));

vi.mock('@/lib/api', () => ({
  api: {
    chat: {
      getThreadById: vi.fn(),
      addMessage: vi.fn(),
      replaceAssistantAnswer: vi.fn(),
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
    CONTINUATION_REPLACE: 30,
  } as const,
  script: [] as Array<{ type: number; data: unknown }>,
  /** Le richieste ricevute da `qaStream`, nell'ordine. */
  requests: [] as Array<Record<string, unknown>>,
  /** Il segnale di ogni richiesta, nello stesso ordine: dice se la vista ha chiuso lo stream. */
  signals: [] as Array<AbortSignal | undefined>,
  /** Se c'è, il trasporto fallisce con questo errore prima di dare un evento (un rifiuto HTTP). */
  failure: null as unknown,
  /** Se c'è, il trasporto fallisce con questo errore dopo gli eventi dello script (uno stream annullato). */
  failureAfterScript: null as unknown,
}));

vi.mock('@/lib/api/clients/chatClient', () => ({
  QA_EVENT_TYPES: qa.EVENT,
  qaStream: async function* qaStreamMock(request: Record<string, unknown>, signal?: AbortSignal) {
    qa.requests.push(request);
    qa.signals.push(signal);
    if (qa.failure) throw qa.failure;
    for (const ev of qa.script) yield ev as QaEvent;
    if (qa.failureAfterScript) throw qa.failureAfterScript;
  },
}));

/** #5231: gli id che il backend dà alle risposte salvate, uno per salvataggio, nell'ordine. */
const saved = vi.hoisted(() => ({ count: 0 }));
function savedId(n: number): string {
  return `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
}

const thread = {
  id: 'thread-1',
  title: 'Catan',
  gameId: 'game-1',
  agentId: null,
  agentType: 'tutor',
  status: 'Active',
  messages: [] as unknown[],
};

async function setUpThread() {
  vi.clearAllMocks();
  qa.script = [];
  qa.requests = [];
  qa.signals = [];
  qa.failure = null;
  qa.failureAfterScript = null;

  const { api } = await import('@/lib/api');
  (api.chat.getThreadById as Mock).mockResolvedValue(thread);
  // Come il backend: la risposta salvata torna nel thread con il suo id, che la bolla prende (#4168, #5231).
  saved.count = 0;
  (api.chat.addMessage as Mock).mockImplementation(
    async (_threadId: string, request: { role: string }) => {
      if (request.role !== 'assistant') return thread;
      saved.count += 1;
      return {
        ...thread,
        messages: [{ role: 'assistant', backendMessageId: savedId(saved.count) }],
      };
    }
  );
  (api.chat.replaceAssistantAnswer as Mock).mockResolvedValue(undefined);
}

describe('ChatMobile — «Continua» resta sul thread (#4998)', () => {
  beforeEach(setUpThread);

  it('the continuation request carries the open thread as chatId, like the question', async () => {
    qa.script = [
      { type: qa.EVENT.TOKEN, data: { token: 'Ogni giocatore pesca' } },
      { type: qa.EVENT.CONTINUATION_AVAILABLE, data: { continuationToken: 'tok-1' } },
      { type: qa.EVENT.COMPLETE, data: { answer: 'Ogni giocatore pesca', snippets: [] } },
    ];
    const user = userEvent.setup();
    render(<ChatMobile threadId="thread-1" />);
    await waitFor(() => expect(screen.getByTestId('message-input')).toBeInTheDocument());
    await user.type(screen.getByTestId('message-input'), 'Quante carte si pescano?');
    await user.click(screen.getByTestId('send-btn'));
    const continueButton = await screen.findByTestId('continue-button');

    qa.script = [{ type: qa.EVENT.TOKEN, data: { token: ' due carte.' } }];
    await user.click(continueButton);

    await waitFor(() => expect(qa.requests).toHaveLength(2));
    expect(qa.requests[0]).toMatchObject({ chatId: 'thread-1' });
    expect(qa.requests[1]).toMatchObject({
      gameId: 'game-1',
      query: '',
      continuationToken: 'tok-1',
      chatId: 'thread-1',
    });
  });
});

/**
 * #4389 — «Continua» che non va a buon fine, su telefono.
 *
 * Prima la continuazione leggeva solo i token e inghiottiva ogni errore, 429 compreso: il pulsante
 * girava e poi non succedeva niente. Ora il motivo compare in un avviso suo, accanto a quello della
 * quota. Non va nella bolla: la bolla tiene il testo già arrivato, e un «Continua» successivo
 * appenderebbe i token dopo il messaggio d'errore.
 */
describe('ChatMobile — «Continua» rifiutato o interrotto (#4389)', () => {
  beforeEach(setUpThread);

  const PARTIAL = 'Ogni giocatore pesca';
  let view: ReturnType<typeof render>;

  /** Una domanda la cui risposta si ferma per lunghezza: a schermo il testo parziale e «Continua». */
  async function askCutAnswer(user: ReturnType<typeof userEvent.setup>) {
    qa.script = [
      { type: qa.EVENT.TOKEN, data: { token: PARTIAL } },
      { type: qa.EVENT.CONTINUATION_AVAILABLE, data: { continuationToken: 'tok-1' } },
      { type: qa.EVENT.COMPLETE, data: { answer: PARTIAL, snippets: [] } },
    ];
    view = render(<ChatMobile threadId="thread-1" />);
    await waitFor(() => expect(screen.getByTestId('message-input')).toBeInTheDocument());
    await user.type(screen.getByTestId('message-input'), 'Quante carte si pescano?');
    await user.click(screen.getByTestId('send-btn'));
    return screen.findByTestId('continue-button');
  }

  /** Il pulsante torna premibile: la continuazione è finita, comunque sia andata. */
  async function continuationSettled() {
    await waitFor(() => expect(qa.requests).toHaveLength(2));
    await waitFor(() => expect(screen.getByTestId('continue-button')).toBeEnabled());
  }

  const SECOND = 'Il ladro si muove';

  /** Le risposte a schermo, rilette ogni volta: salvata una risposta, la sua bolla può rimontare. */
  function answers(): HTMLElement[] {
    return screen.getAllByTestId('message-assistant');
  }

  /**
   * Due domande le cui risposte si fermano entrambe per lunghezza, senza premere «Continua» sulla
   * prima: a schermo due risposte, ciascuna col suo gettone e il suo «Continua».
   */
  async function askTwoCutAnswers(user: ReturnType<typeof userEvent.setup>) {
    await askCutAnswer(user);
    qa.script = [
      { type: qa.EVENT.TOKEN, data: { token: SECOND } },
      { type: qa.EVENT.CONTINUATION_AVAILABLE, data: { continuationToken: 'tok-2' } },
      { type: qa.EVENT.COMPLETE, data: { answer: SECOND, snippets: [] } },
    ];
    await user.type(screen.getByTestId('message-input'), 'Quando si muove il ladro?');
    await user.click(screen.getByTestId('send-btn'));
    await waitFor(() => expect(screen.getAllByTestId('continue-button')).toHaveLength(2));
    await waitFor(() => expect(within(answers()[1]).getByTestId('continue-button')).toBeEnabled());
  }

  /** Il testo dell'avviso d'errore, vuoto se non c'è niente da dire. */
  function alertText(): string {
    return screen.queryByRole('alert')?.textContent ?? '';
  }

  async function expectAlert(text: string | RegExp) {
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent(text));
  }

  /**
   * La bolla della risposta: il testo già arrivato, senza il motivo dell'errore accodato e senza il
   * segno d'errore.
   */
  function expectAnswerIntact(text: string, notice: string | RegExp) {
    const answer = screen.getByTestId('message-assistant');
    expect(answer).toHaveTextContent(text);
    expect(answer).not.toHaveTextContent(notice);
    // `isError` si vede solo dallo stile della bolla: nessun attributo lo porta.
    expect(answer.firstElementChild).not.toHaveClass('bg-red-500/10');
  }

  /** Il posto dell'avviso è nella pagina da prima, vuoto, come quello della quota. */
  it('the place for the continuation notice is in the page before any continuation, empty', async () => {
    render(<ChatMobile threadId="thread-1" />);
    await waitFor(() => expect(screen.getByTestId('message-input')).toBeInTheDocument());

    expect(screen.getByRole('alert')).toBeEmptyDOMElement();
  });

  it('an error of the stream is explained in the notice; the partial answer and «Continua» stay', async () => {
    const user = userEvent.setup();
    const continueButton = await askCutAnswer(user);

    qa.script = [
      {
        type: qa.EVENT.ERROR,
        data: { errorCode: 'AI_PROVIDER_UNAVAILABLE', errorMessage: 'Provider unavailable' },
      },
    ];
    await user.click(continueButton);

    await expectAlert(
      'Il servizio AI è temporaneamente non disponibile. Riprova tra qualche minuto.'
    );
    expect(screen.queryByText('Provider unavailable')).not.toBeInTheDocument();
    expectAnswerIntact(PARTIAL, 'non disponibile');
    // Il gateway ha rifiutato prima del primo token: il gettone vale ancora, «Continua» resta.
    await continuationSettled();
  });

  it('an answer interrupted while continuing keeps the text that had arrived', async () => {
    const user = userEvent.setup();
    const continueButton = await askCutAnswer(user);

    qa.script = [
      { type: qa.EVENT.TOKEN, data: { token: ' due carte' } },
      {
        type: qa.EVENT.ERROR,
        data: {
          errorCode: 'AI_STREAM_INTERRUPTED',
          errorMessage: 'The answer was interrupted before it was complete. Please ask again.',
        },
      },
    ];
    await user.click(continueButton);

    await expectAlert(/si è interrotta prima della fine/);
    expectAnswerIntact(`${PARTIAL} due carte`, 'interrotta');
  });

  it('the plan quota during a continuation shows the plan notice', async () => {
    const user = userEvent.setup();
    const continueButton = await askCutAnswer(user);

    qa.script = [
      {
        type: qa.EVENT.ERROR,
        data: { errorCode: 'TIER_LIMIT_EXCEEDED', current: 3, max: 3, upgradeUrl: '/pricing' },
      },
    ];
    await user.click(continueButton);

    expect(await screen.findByTestId('tier-limit-exceeded')).toHaveTextContent('3 domande su 3');
    expect(alertText()).toBe('');
    expectAnswerIntact(PARTIAL, '3 domande su 3');
  });

  /** #4388: con due risposte già aperte il backend rifiuta la continuazione con 429. */
  it('a continuation refused for too many open answers says to wait', async () => {
    const user = userEvent.setup();
    const continueButton = await askCutAnswer(user);

    qa.failure = new QaTooManyRequestsError();
    await user.click(continueButton);

    await expectAlert(QA_TOO_MANY_REQUESTS_MESSAGE);
    expectAnswerIntact(PARTIAL, QA_TOO_MANY_REQUESTS_MESSAGE);
    // Il 429 arriva prima del riscatto: il gettone non è stato consumato.
    await continuationSettled();
  });

  it('a request that fails for another reason says the continuation failed', async () => {
    const user = userEvent.setup();
    const continueButton = await askCutAnswer(user);

    qa.failure = new Error('QA stream failed: HTTP 500');
    await user.click(continueButton);

    await expectAlert('Non è stato possibile continuare la risposta. Riprova.');
    expectAnswerIntact(PARTIAL, 'Non è stato possibile');
  });

  it('a continuation the server no longer accepts says to ask again, and «Continua» goes', async () => {
    const user = userEvent.setup();
    const continueButton = await askCutAnswer(user);

    qa.script = [
      {
        type: qa.EVENT.ERROR,
        data: {
          errorCode: 'CONTINUATION_INVALID',
          errorMessage: 'This answer can no longer be continued. Please ask the question again.',
        },
      },
    ];
    await user.click(continueButton);

    await expectAlert(
      'Questa risposta non si può più continuare. Fai di nuovo la domanda per avere la risposta completa.'
    );
    expect(screen.queryByText(/can no longer be continued/)).not.toBeInTheDocument();
    // Il gettone non tornerà valido: offrire ancora «Continua» porterebbe allo stesso rifiuto.
    await waitFor(() => expect(screen.queryByTestId('continue-button')).not.toBeInTheDocument());
    expectAnswerIntact(PARTIAL, 'non si può più continuare');
  });

  /**
   * Dopo un Error la vista smette di leggere: un evento che il trasporto consegna ancora (nello
   * stesso blocco di byte, per esempio) non tocca la bolla né il gettone. E chiude la connessione:
   * uscire dal ciclo non basta, il `qaStream` vero alla fine rilascia il lettore ma non annulla la
   * richiesta.
   */
  it('after an error the continuation stops reading: a later token reaches neither the answer nor «Continua»', async () => {
    const user = userEvent.setup();
    const continueButton = await askCutAnswer(user);

    qa.script = [
      {
        type: qa.EVENT.ERROR,
        data: { errorCode: 'AI_PROVIDER_UNAVAILABLE', errorMessage: 'Provider unavailable' },
      },
      { type: qa.EVENT.TOKEN, data: { token: ' non deve arrivare' } },
    ];
    await user.click(continueButton);

    await expectAlert(
      'Il servizio AI è temporaneamente non disponibile. Riprova tra qualche minuto.'
    );
    // Il token tardivo avrebbe tolto il gettone, che dopo questo rifiuto vale ancora.
    await continuationSettled();
    expectAnswerIntact(PARTIAL, 'non deve arrivare');
    expect(qa.signals[1]?.aborted).toBe(true);
  });

  /**
   * «Continua» compare su ogni risposta che ha ancora un gettone, e una domanda nuova non toglie
   * quelli delle risposte di prima. Il gettone rifiutato va tolto dalla risposta che lo portava:
   * prima lo si toglieva dall'ultima, e la risposta vecchia ripeteva lo stesso rifiuto a ogni pressione.
   */
  it('a refused continuation of an older answer takes «Continua» off that answer, not off the last one', async () => {
    const user = userEvent.setup();
    await askTwoCutAnswers(user);

    qa.script = [
      {
        type: qa.EVENT.ERROR,
        data: {
          errorCode: 'CONTINUATION_INVALID',
          errorMessage: 'This answer can no longer be continued. Please ask the question again.',
        },
      },
    ];
    await user.click(within(answers()[0]).getByTestId('continue-button'));

    await expectAlert('Questa risposta non si può più continuare.');
    expect(qa.requests[2]).toMatchObject({ continuationToken: 'tok-1' });
    await waitFor(() =>
      expect(within(answers()[0]).queryByTestId('continue-button')).not.toBeInTheDocument()
    );
    // Il gettone della risposta più recente non c'entra: vale ancora.
    await waitFor(() => expect(within(answers()[1]).getByTestId('continue-button')).toBeEnabled());
    expect(answers()[0]).toHaveTextContent(PARTIAL);
    expect(answers()[1]).toHaveTextContent(SECOND);
  });

  /** Il seguito va alla risposta di cui si è premuto «Continua», non in coda all'ultima. */
  it('continuing an older answer appends to that answer and spends only its token', async () => {
    const user = userEvent.setup();
    await askTwoCutAnswers(user);

    qa.script = [{ type: qa.EVENT.TOKEN, data: { token: ' due carte.' } }];
    await user.click(within(answers()[0]).getByTestId('continue-button'));

    await waitFor(() => expect(answers()[0]).toHaveTextContent(`${PARTIAL} due carte.`));
    expect(qa.requests[2]).toMatchObject({ continuationToken: 'tok-1' });
    expect(answers()[1]).toHaveTextContent(SECOND);
    expect(answers()[1]).not.toHaveTextContent('due carte');
    expect(within(answers()[0]).queryByTestId('continue-button')).not.toBeInTheDocument();
    await waitFor(() => expect(within(answers()[1]).getByTestId('continue-button')).toBeEnabled());
  });

  it('a cancelled continuation shows nothing', async () => {
    const user = userEvent.setup();
    const continueButton = await askCutAnswer(user);

    qa.failure = new DOMException('The operation was aborted.', 'AbortError');
    await user.click(continueButton);

    await continuationSettled();
    expect(alertText()).toBe('');
    expectAnswerIntact(PARTIAL, /Errore|Non è stato possibile/);
  });

  it('a new continuation clears the notice of the previous one', async () => {
    const user = userEvent.setup();
    const continueButton = await askCutAnswer(user);
    qa.failure = new QaTooManyRequestsError();
    await user.click(continueButton);
    await expectAlert(QA_TOO_MANY_REQUESTS_MESSAGE);
    await continuationSettled();

    qa.failure = null;
    qa.script = [{ type: qa.EVENT.TOKEN, data: { token: ' due carte.' } }];
    await user.click(screen.getByTestId('continue-button'));

    await waitFor(() =>
      expect(screen.getByTestId('message-assistant')).toHaveTextContent(`${PARTIAL} due carte.`)
    );
    expect(alertText()).toBe('');
  });

  /**
   * #4389, dalla verifica sullo stack: una domanda oltre la quota mostra l'avviso del piano, e
   * «Continua» su una risposta di prima non consuma la quota (fase 3) né la ripristina. L'avviso
   * resta vero, quindi resta a schermo: toglierlo lasciava la domanda senza risposta e senza motivo.
   */
  it('a continuation keeps the plan notice of a question over the quota, which is still true', async () => {
    const user = userEvent.setup();
    await askCutAnswer(user);
    await waitFor(() => expect(screen.getByTestId('continue-button')).toBeEnabled());

    qa.script = [
      {
        type: qa.EVENT.ERROR,
        data: { errorCode: 'TIER_LIMIT_EXCEEDED', current: 3, max: 3, upgradeUrl: '/pricing' },
      },
    ];
    await user.type(screen.getByTestId('message-input'), 'Quando si muove il ladro?');
    await user.click(screen.getByTestId('send-btn'));
    await screen.findByTestId('tier-limit-exceeded');
    await waitFor(() => expect(screen.getByTestId('continue-button')).toBeEnabled());

    qa.script = [{ type: qa.EVENT.TOKEN, data: { token: ' due carte.' } }];
    await user.click(screen.getByTestId('continue-button'));

    await waitFor(() =>
      expect(screen.getByTestId('message-assistant')).toHaveTextContent(`${PARTIAL} due carte.`)
    );
    expect(screen.getByTestId('tier-limit-exceeded')).toBeInTheDocument();
  });

  it('a new question clears the notice of the continuation', async () => {
    const user = userEvent.setup();
    const continueButton = await askCutAnswer(user);
    qa.failure = new QaTooManyRequestsError();
    await user.click(continueButton);
    await expectAlert(QA_TOO_MANY_REQUESTS_MESSAGE);
    await continuationSettled();

    qa.failure = null;
    qa.script = [
      { type: qa.EVENT.TOKEN, data: { token: 'Cinque carte.' } },
      { type: qa.EVENT.COMPLETE, data: { answer: 'Cinque carte.', snippets: [] } },
    ];
    await user.type(screen.getByTestId('message-input'), 'E adesso?');
    await user.click(screen.getByTestId('send-btn'));

    expect(await screen.findByText('Cinque carte.')).toBeInTheDocument();
    expect(alertText()).toBe('');
  });

  /** La pagina non rimonta la vista cambiando thread: l'avviso non deve restare sull'altro. */
  it('the notice does not follow the user to another thread', async () => {
    const user = userEvent.setup();
    const continueButton = await askCutAnswer(user);
    qa.failure = new QaTooManyRequestsError();
    await user.click(continueButton);
    await expectAlert(QA_TOO_MANY_REQUESTS_MESSAGE);
    await continuationSettled();

    const { api } = await import('@/lib/api');
    (api.chat.getThreadById as Mock).mockResolvedValue({
      ...thread,
      id: 'thread-2',
      title: 'Azul',
    });
    view.rerender(<ChatMobile threadId="thread-2" />);

    await waitFor(() => expect(api.chat.getThreadById).toHaveBeenCalledWith('thread-2'));
    await screen.findByTestId('message-input');
    expect(alertText()).toBe('');
  });
});

/**
 * #5247 — il seguito di «Continua» si raccorda con la parte tagliata. Il server chiede al modello di
 * riscrivere l'ultima riga incompleta e, se lo fa, manda quella riga prima del primo token: la bolla la
 * toglie, e i token che seguono cominciano con la riga riscritta. La riga si toglie solo se la bolla
 * finisce davvero con essa.
 */
describe('ChatMobile — il seguito di «Continua» si raccorda (#5247)', () => {
  beforeEach(setUpThread);

  async function askAnswerCutAt(user: ReturnType<typeof userEvent.setup>, partial: string[]) {
    qa.script = [
      ...partial.map(token => ({ type: qa.EVENT.TOKEN, data: { token } })),
      { type: qa.EVENT.CONTINUATION_AVAILABLE, data: { continuationToken: 'tok-1' } },
      { type: qa.EVENT.COMPLETE, data: { answer: partial.join(''), snippets: [] } },
    ];
    render(<ChatMobile threadId="thread-1" />);
    await waitFor(() => expect(screen.getByTestId('message-input')).toBeInTheDocument());
    await user.type(screen.getByTestId('message-input'), 'Come si conta il punteggio?');
    await user.click(screen.getByTestId('send-btn'));
    return screen.findByTestId('continue-button');
  }

  it('a rewritten unfinished line replaces the old one: the bold shows once', async () => {
    const user = userEvent.setup();
    const continueButton = await askAnswerCutAt(user, ['Punteggio finale:\n', '- **10 punti']);

    qa.script = [
      { type: qa.EVENT.CONTINUATION_REPLACE, data: { replace: '- **10 punti' } },
      { type: qa.EVENT.TOKEN, data: { token: '- **10 punti** per ogni' } },
      { type: qa.EVENT.TOKEN, data: { token: ' colore completo.' } },
    ];
    await user.click(continueButton);

    await waitFor(() =>
      expect(screen.getByTestId('message-assistant')).toHaveTextContent(
        '10 punti per ogni colore completo.'
      )
    );
    const answer = screen.getByTestId('message-assistant');
    expect(answer.textContent?.match(/10 punti/g)).toHaveLength(1);
    expect(answer).not.toHaveTextContent('**');
  });

  it('on an answer that could not be saved, the continuation goes into the answer and the notice stays last', async () => {
    // Il seguito si accodava dopo l'avviso: la riga da sostituire non era più in fondo alla bolla, quindi
    // restava due volte, e il seguito si leggeva come parte dell'avviso.
    const { api } = await import('@/lib/api');
    (api.chat.addMessage as Mock)
      .mockResolvedValueOnce(thread) // la domanda
      .mockRejectedValueOnce(new Error('HTTP 503')); // la risposta
    const user = userEvent.setup();
    const continueButton = await askAnswerCutAt(user, ['Punteggio finale:\n', '- **10 punti']);
    await waitFor(() =>
      expect(screen.getByTestId('message-assistant')).toHaveTextContent(ANSWER_NOT_SAVED_MESSAGE)
    );

    qa.script = [
      { type: qa.EVENT.CONTINUATION_REPLACE, data: { replace: '- **10 punti' } },
      { type: qa.EVENT.TOKEN, data: { token: '- **10 punti** per ogni' } },
      { type: qa.EVENT.TOKEN, data: { token: ' colore completo.' } },
    ];
    await user.click(continueButton);

    await waitFor(() =>
      expect(screen.getByTestId('message-assistant')).toHaveTextContent(
        '10 punti per ogni colore completo.'
      )
    );
    const answer = screen.getByTestId('message-assistant');
    expect(answer.textContent?.match(/10 punti/g)).toHaveLength(1);
    expect(answer.textContent?.endsWith(ANSWER_NOT_SAVED_MESSAGE)).toBe(true);
  });

  it('a line to replace that the bubble does not end with is left alone, and the tokens are appended', async () => {
    const user = userEvent.setup();
    const continueButton = await askAnswerCutAt(user, ['Ogni giocatore pesca']);

    qa.script = [
      { type: qa.EVENT.CONTINUATION_REPLACE, data: { replace: "una riga che non c'è" } },
      { type: qa.EVENT.TOKEN, data: { token: ' due carte.' } },
    ];
    await user.click(continueButton);

    await waitFor(() =>
      expect(screen.getByTestId('message-assistant')).toHaveTextContent(
        'Ogni giocatore pesca due carte.'
      )
    );
  });

  it('a continuation that brings no new text takes «Continua» away: its token is spent', async () => {
    // The server holds what repeats the line already on screen; a continuation that only repeated it ends
    // without a token. The token is spent all the same: a second click would only be refused.
    const user = userEvent.setup();
    const continueButton = await askAnswerCutAt(user, ['Punteggio finale:\n', '- **10 punti']);

    qa.script = [{ type: qa.EVENT.COMPLETE, data: { answer: '', snippets: [] } }];
    await user.click(continueButton);

    await waitFor(() => expect(screen.queryByTestId('continue-button')).not.toBeInTheDocument());
    expect(screen.getByTestId('message-assistant')).toHaveTextContent('10 punti');
  });
});

/**
 * #5231 — il testo di «Continua» si salva nel thread, anche su telefono.
 *
 * Prima il seguito restava solo nella bolla: ricaricando il thread c'era solo la prima metà. E la bolla non
 * prendeva l'id della risposta salvata, quindi non si sapeva quale messaggio aggiornare.
 */
describe('ChatMobile — il seguito di «Continua» si salva nel thread (#5231)', () => {
  beforeEach(setUpThread);

  async function askAnswerCutAt(user: ReturnType<typeof userEvent.setup>, partial: string[]) {
    qa.script = [
      ...partial.map(token => ({ type: qa.EVENT.TOKEN, data: { token } })),
      { type: qa.EVENT.CONTINUATION_AVAILABLE, data: { continuationToken: 'tok-1' } },
      { type: qa.EVENT.COMPLETE, data: { answer: partial.join(''), snippets: [] } },
    ];
    render(<ChatMobile threadId="thread-1" />);
    await waitFor(() => expect(screen.getByTestId('message-input')).toBeInTheDocument());
    await user.type(screen.getByTestId('message-input'), 'Quante carte si pescano?');
    await user.click(screen.getByTestId('send-btn'));
    return screen.findByTestId('continue-button');
  }

  async function replaceOf() {
    const { api } = await import('@/lib/api');
    return api.chat.replaceAssistantAnswer as Mock;
  }

  it('a completed continuation saves the whole answer on screen, in the message the answer was saved as', async () => {
    const user = userEvent.setup();
    const continueButton = await askAnswerCutAt(user, ['Ogni giocatore pesca']);

    qa.script = [
      { type: qa.EVENT.TOKEN, data: { token: ' due' } },
      { type: qa.EVENT.TOKEN, data: { token: ' carte.' } },
      { type: qa.EVENT.COMPLETE, data: { answer: ' due carte.', snippets: [] } },
    ];
    await user.click(continueButton);

    const replace = await replaceOf();
    await waitFor(() => expect(replace).toHaveBeenCalledTimes(1));
    expect(replace).toHaveBeenCalledWith('thread-1', savedId(1), 'Ogni giocatore pesca due carte.');
    expect(screen.getByTestId('message-assistant')).not.toHaveTextContent(
      CONTINUATION_NOT_SAVED_MESSAGE
    );
  });

  it('the text saved is the one on screen after the unfinished line is replaced (#5247)', async () => {
    const user = userEvent.setup();
    const continueButton = await askAnswerCutAt(user, ['Punteggio finale:\n', '- **10 punti']);

    qa.script = [
      { type: qa.EVENT.CONTINUATION_REPLACE, data: { replace: '- **10 punti' } },
      { type: qa.EVENT.TOKEN, data: { token: '- **10 punti** per ogni' } },
      { type: qa.EVENT.TOKEN, data: { token: ' colore completo.' } },
    ];
    await user.click(continueButton);

    const replace = await replaceOf();
    await waitFor(() => expect(replace).toHaveBeenCalledTimes(1));
    expect(replace).toHaveBeenCalledWith(
      'thread-1',
      savedId(1),
      'Punteggio finale:\n- **10 punti** per ogni colore completo.'
    );
  });

  it('a save that fails keeps the text, and the bubble says the continuation is not in the thread', async () => {
    const user = userEvent.setup();
    const continueButton = await askAnswerCutAt(user, ['Ogni giocatore pesca']);
    const replace = await replaceOf();
    replace.mockRejectedValue(new Error('503'));

    qa.script = [{ type: qa.EVENT.TOKEN, data: { token: ' due carte.' } }];
    await user.click(continueButton);

    await waitFor(() =>
      expect(screen.getByTestId('message-assistant')).toHaveTextContent(
        CONTINUATION_NOT_SAVED_MESSAGE
      )
    );
    const answer = screen.getByTestId('message-assistant');
    expect(answer).toHaveTextContent('Ogni giocatore pesca due carte.');
    expect(answer.textContent?.endsWith(CONTINUATION_NOT_SAVED_MESSAGE)).toBe(true);
  });

  it('on an answer that could not be saved, the continuation saves nothing and the notice stays the one of the answer', async () => {
    const { api } = await import('@/lib/api');
    (api.chat.addMessage as Mock)
      .mockResolvedValueOnce(thread) // la domanda
      .mockRejectedValueOnce(new Error('HTTP 503')); // la risposta
    const user = userEvent.setup();
    const continueButton = await askAnswerCutAt(user, ['Ogni giocatore pesca']);
    await waitFor(() =>
      expect(screen.getByTestId('message-assistant')).toHaveTextContent(ANSWER_NOT_SAVED_MESSAGE)
    );

    qa.script = [{ type: qa.EVENT.TOKEN, data: { token: ' due carte.' } }];
    await user.click(continueButton);

    await waitFor(() => expect(screen.queryByTestId('continue-button')).not.toBeInTheDocument());
    const answer = screen.getByTestId('message-assistant');
    expect(answer).toHaveTextContent('Ogni giocatore pesca due carte.');
    expect(answer.textContent?.endsWith(ANSWER_NOT_SAVED_MESSAGE)).toBe(true);
    expect(answer).not.toHaveTextContent(CONTINUATION_NOT_SAVED_MESSAGE);
    expect(await replaceOf()).not.toHaveBeenCalled();
  });

  it('a continuation cancelled after its text arrived is not saved: it did not end', async () => {
    const user = userEvent.setup();
    const continueButton = await askAnswerCutAt(user, ['Ogni giocatore pesca']);

    qa.script = [{ type: qa.EVENT.TOKEN, data: { token: ' due' } }];
    qa.failureAfterScript = new DOMException('The operation was aborted.', 'AbortError');
    await user.click(continueButton);

    await waitFor(() =>
      expect(screen.getByTestId('message-assistant')).toHaveTextContent('Ogni giocatore pesca due')
    );
    await waitFor(() => expect(qa.requests).toHaveLength(2));
    // The token went with the first piece of text, so «Continua» does not come back: let the handler finish.
    await act(async () => {
      await new Promise(resolve => setTimeout(resolve, 20));
    });
    expect(await replaceOf()).not.toHaveBeenCalled();
  });

  it('a continuation interrupted by the server is not saved: the text that had arrived stays on screen only', async () => {
    const user = userEvent.setup();
    const continueButton = await askAnswerCutAt(user, ['Ogni giocatore pesca']);

    qa.script = [
      { type: qa.EVENT.TOKEN, data: { token: ' due' } },
      {
        type: qa.EVENT.ERROR,
        data: { errorCode: 'AI_PROVIDER_UNAVAILABLE', errorMessage: 'Provider unavailable' },
      },
    ];
    await user.click(continueButton);

    await waitFor(() => expect(screen.getByRole('alert')).not.toBeEmptyDOMElement());
    expect(screen.getByTestId('message-assistant')).toHaveTextContent('Ogni giocatore pesca due');
    expect(await replaceOf()).not.toHaveBeenCalled();
  });

  it('a line to replace with no token after it leaves the screen as it was, and saves nothing', async () => {
    // The bubble changes only with a token: without one the line is still on screen, so the text to save
    // is the one on screen, not the one with the line already taken off.
    const user = userEvent.setup();
    const continueButton = await askAnswerCutAt(user, ['Punteggio finale:\n', '- **10 punti']);

    qa.script = [
      { type: qa.EVENT.CONTINUATION_REPLACE, data: { replace: '- **10 punti' } },
      { type: qa.EVENT.COMPLETE, data: { answer: '', snippets: [] } },
    ];
    await user.click(continueButton);

    await waitFor(() => expect(screen.queryByTestId('continue-button')).not.toBeInTheDocument());
    expect(screen.getByTestId('message-assistant')).toHaveTextContent('10 punti');
    expect(await replaceOf()).not.toHaveBeenCalled();
  });

  it('a continuation that brings no new text saves nothing: the thread already has that answer', async () => {
    const user = userEvent.setup();
    const continueButton = await askAnswerCutAt(user, ['Ogni giocatore pesca']);

    qa.script = [{ type: qa.EVENT.COMPLETE, data: { answer: '', snippets: [] } }];
    await user.click(continueButton);

    await waitFor(() => expect(screen.queryByTestId('continue-button')).not.toBeInTheDocument());
    expect(await replaceOf()).not.toHaveBeenCalled();
  });
});
