/**
 * @vitest-environment jsdom
 *
 * ChatTranscript — la conversazione della chat del gioco: le domande, le risposte salvate, il turno in corso e ciò che
 * gli sta intorno (#5367, tappa 3 di #5297, compito C16; D3, D10, D14, D15). Mockup approvato:
 * admin-mockups/design_files/page-game-chat.html (state-01 la conversazione, state-02 la conversazione nuova, state-04
 * la risposta in arrivo, state-07 la quota, state-08 rinunce e risposte interrotte, state-09 il gioco privato).
 *
 * Il turno e il thread sono quelli che darebbero lo stream (C12) e la lettura del thread (C11): qui si prova cosa se ne
 * vede. Il client della valutazione è finto (`@/lib/api`).
 */

import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import {
  CONTINUATION_INVALID,
  QA_CONTINUATION_FAILED_MESSAGE,
  QA_GENERIC_FAILURE_MESSAGE,
  qaStreamKnownErrorMessage,
} from '@/components/chat-unified/qaStreamErrors';
import { QA_EVENT_TYPES } from '@/lib/api/clients/chatClient';
import type {
  ChatThreadDto,
  ChatThreadMessageDto,
  ManualReference,
} from '@/lib/api/schemas/chat.schemas';
import { TIER_LIMIT_TITLE } from '@/lib/tier-limit';

import { ChatTranscript, type ChatTranscriptProps } from '../ChatTranscript';
import { applyStreamEvent, continuationTurn, questionTurn, type ChatTurn } from '../game-chat-turn';
import { noResultsQuestions, startingQuestions } from '../starting-questions';

const submitKbFeedback = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { knowledgeBase: { submitKbFeedback } } }));

beforeEach(() => {
  submitKbFeedback.mockReset();
  submitKbFeedback.mockResolvedValue(undefined);
});

const PDF_A = '3f2b8c1e-5a4d-4e6f-8a9b-0c1d2e3f4a5b';
const PDF_B = '9d8c7b6a-1e2f-4a3b-9c4d-5e6f7a8b9c0d';
const NAMES: ReadonlyMap<string, string> = new Map([
  [PDF_A, 'Regolamento (IT)'],
  [PDF_B, 'Appendice carte'],
]);

const Q1 = 'Quante carte merce posso tenere a fine round?';
const A1 = 'Al massimo cinque. A fine round scarti quelle in più.';
const Q2 = 'Si possono scambiare merci con la banca?';
const CUT =
  'Metti il porto al centro e mescola le carte merce. Ognuno prende una nave, due lanterne e tre carte merce.';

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

function thread(...messages: ChatThreadMessageDto[]): ChatThreadDto {
  return {
    id: 't1',
    gameId: 'g1',
    privateGameId: null,
    agentId: null,
    agentType: 'auto',
    title: null,
    createdAt: '2026-12-14T10:00:00Z',
    lastMessageAt: null,
    messageCount: messages.length,
    messages,
  };
}

/** Una conversazione riaperta: una domanda e la sua risposta, salvate. */
const SAVED = thread(
  message('m1', 'user', Q1),
  message('m2', 'assistant', A1, [{ pdfId: PDF_A, page: 9 }])
);

/** La stessa, con una seconda risposta tagliata per lunghezza. */
const WITH_CUT_ANSWER = thread(
  ...SAVED.messages,
  message('m3', 'user', 'Come si prepara una partita a quattro?'),
  message('m4', 'assistant', CUT, [{ pdfId: PDF_A, page: 4 }])
);

function turn(overrides: Partial<ChatTurn> = {}): ChatTurn {
  return { ...questionTurn(Q2), ...overrides };
}

type Stream = ChatTranscriptProps['stream'];

function stream(overrides: Partial<Stream> = {}): Stream {
  return {
    turn: null,
    followUps: [],
    continuable: null,
    busy: false,
    retry: vi.fn(),
    continueAnswer: vi.fn(),
    quotaUntil: null,
    ...overrides,
  };
}

function transcript(overrides: Partial<ChatTranscriptProps> = {}) {
  return (
    <ChatTranscript
      game={{ kind: 'catalog', id: 'g1', title: 'Porto Ventoso', coverUrl: null }}
      thread={SAVED}
      stream={stream()}
      startingQuestions={startingQuestions('Porto Ventoso')}
      noResultsQuestions={noResultsQuestions('Porto Ventoso')}
      referenceNames={NAMES}
      openReference={null}
      onOpenReference={vi.fn()}
      onAsk={vi.fn()}
      {...overrides}
    />
  );
}

const answers = () => screen.getAllByRole('article', { name: 'Risposta' });
const lastAnswer = () => answers().at(-1)!;
const lastQuestion = () => screen.getAllByRole('article', { name: 'Domanda' }).at(-1)!;

/** `later` viene dopo `earlier` nella pagina. */
function follows(earlier: Element, later: Element): boolean {
  return (earlier.compareDocumentPosition(later) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0;
}

describe('ChatTranscript', () => {
  it('riaprendo, utile e non utile ci sono e nessuno è premuto', () => {
    render(transcript());

    expect(lastQuestion()).toHaveTextContent(Q1);
    expect(lastQuestion()).toHaveAttribute('data-role', 'user');
    const answer = lastAnswer();
    expect(answer).toHaveTextContent(A1);
    expect(within(answer).getByRole('button', { name: 'Risposta utile' })).toHaveAttribute(
      'aria-pressed',
      'false'
    );
    expect(within(answer).getByRole('button', { name: 'Risposta non utile' })).toHaveAttribute(
      'aria-pressed',
      'false'
    );
    expect(screen.queryByText('Grazie!')).not.toBeInTheDocument();
    // «Da verificare» 3 e 11: la valutazione e il seguito valgono nella sessione in cui la risposta arriva.
    expect(screen.queryByText('Puoi anche chiedere')).not.toBeInTheDocument();
    expect(screen.queryByText('Prova a chiedere')).not.toBeInTheDocument();
  });

  it('tratteggiata a risposta finita: salvata dal server o a stream chiuso', () => {
    const unsourced = 'Il regolamento non lo dice.';
    const { rerender } = render(
      transcript({
        thread: thread(message('m1', 'user', Q1), message('m2', 'assistant', unsourced)),
      })
    );
    expect(lastAnswer()).toHaveAttribute('data-grounded', 'false');

    // Dopo il Complete, prima che lo stream si chiuda: salvata se il server ne dà l'id.
    const completed = turn({ phase: 'finishing', answer: unsourced });
    rerender(transcript({ thread: thread(), stream: stream({ turn: completed }) }));
    expect(lastAnswer()).not.toHaveAttribute('data-grounded', 'false');
    rerender(
      transcript({
        thread: thread(),
        stream: stream({ turn: { ...completed, answerMessageId: 'm2' } }),
      })
    );
    expect(lastAnswer()).toHaveAttribute('data-grounded', 'false');

    // A stream chiuso è finita anche se il server non l'ha salvata.
    rerender(
      transcript({ thread: thread(), stream: stream({ turn: { ...completed, phase: 'done' } }) })
    );
    expect(lastAnswer()).toHaveAttribute('data-grounded', 'false');
  });

  it('durante la risposta: niente «Nel manuale», valutazione o seguito; «Cerco nel manuale…» prima del primo token', () => {
    const { rerender } = render(transcript({ thread: thread(), stream: stream({ turn: turn() }) }));
    expect(lastQuestion()).toHaveTextContent(Q2);
    expect(within(lastAnswer()).getByText('Cerco nel manuale…')).toBeInTheDocument();
    expect(lastAnswer().closest('[aria-live="polite"]')).toHaveAttribute('aria-busy', 'true');
    expect(screen.queryByText('Prova a chiedere')).not.toBeInTheDocument();

    rerender(
      transcript({
        thread: thread(),
        stream: stream({ turn: turn({ phase: 'writing', answer: 'Sì, ma solo nel tuo turno' }) }),
      })
    );
    expect(screen.queryByText('Cerco nel manuale…')).not.toBeInTheDocument();
    expect(lastAnswer()).toHaveTextContent('Sì, ma solo nel tuo turno');
    expect(lastAnswer()).not.toHaveAttribute('data-grounded', 'false');
    expect(screen.queryByText('Nel manuale')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Risposta utile' })).not.toBeInTheDocument();

    // «Continua» su una risposta salvata, coi suoi riferimenti e col seguito della domanda: mentre scrive, solo testo.
    const extending: ChatTurn = {
      ...continuationTurn('m2', A1),
      phase: 'writing',
      answer: `${A1} Le merci nella stiva restano sulla nave.`,
    };
    rerender(
      transcript({
        stream: stream({ turn: extending, followUps: ['Chi è il primo giocatore?'] }),
      })
    );
    expect(answers()).toHaveLength(1);
    expect(lastAnswer()).toHaveTextContent('Le merci nella stiva restano sulla nave.');
    expect(screen.queryByText('Nel manuale')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Risposta utile' })).not.toBeInTheDocument();
    expect(screen.queryByText('Puoi anche chiedere')).not.toBeInTheDocument();
  });

  it('mentre scrive, «Nel manuale» non c’è nemmeno se il turno porta già dei riferimenti', () => {
    // Lo stream li dà solo col Complete (C9), ma è la trascrizione a dire alla bolla che la risposta sta scrivendo.
    render(
      transcript({
        thread: thread(),
        stream: stream({
          turn: turn({
            phase: 'writing',
            answer: 'Sì, ma solo nel tuo turno',
            references: [{ pdfId: PDF_A, page: 9 }],
          }),
        }),
      })
    );
    expect(lastAnswer()).toHaveTextContent('Sì, ma solo nel tuo turno');
    expect(screen.queryByText('Nel manuale')).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Regolamento (IT) · p. 9' })
    ).not.toBeInTheDocument();
  });

  it('dopo il Complete: i riferimenti del Complete sotto «Nel manuale» e la valutazione col suo id', async () => {
    const user = userEvent.setup();
    const onOpenReference = vi.fn();
    render(
      transcript({
        thread: thread(),
        onOpenReference,
        stream: stream({
          turn: turn({
            phase: 'finishing',
            answer: 'Sì, nel tuo turno e una volta per round.',
            answerMessageId: 'm2',
            references: [{ pdfId: PDF_A, page: 9 }],
          }),
        }),
      })
    );
    const answer = lastAnswer();
    expect(within(answer).getByText('Nel manuale')).toBeInTheDocument();

    const reference = within(answer).getByRole('button', { name: 'Regolamento (IT) · p. 9' });
    await user.click(reference);
    expect(onOpenReference).toHaveBeenCalledWith(
      { pdfId: PDF_A, page: 9, name: 'Regolamento (IT)' },
      reference
    );

    await user.click(within(answer).getByRole('button', { name: 'Risposta utile' }));
    expect(submitKbFeedback).toHaveBeenCalledWith('g1', {
      chatSessionId: 't1',
      messageId: 'm2',
      outcome: 'helpful',
    });
    expect(await within(answer).findByText('Grazie!')).toBeInTheDocument();
  });

  describe('la valutazione resta quando la bolla cambia (sessione, #5377)', () => {
    const answer = 'Sì, nel tuo turno e una volta per round.';
    const references = [{ pdfId: PDF_A, page: 9 }];
    /** Dopo il Complete, prima che lo stream si chiuda: la risposta è salvata come m2. */
    const completed = turn({ phase: 'finishing', answer, answerMessageId: 'm2', references });
    /** La rilettura (K1): il thread contiene m2, e il turno se ne va. */
    const reloaded = thread(
      message('m1', 'user', Q2),
      message('m2', 'assistant', answer, references)
    );
    const helpfulIn = (bubble: HTMLElement) =>
      within(bubble).getByRole('button', { name: 'Risposta utile' });

    it('valutata dopo il Complete, resta sulla risposta del thread riletto', async () => {
      const user = userEvent.setup();
      const { rerender } = render(
        transcript({ thread: thread(), stream: stream({ turn: completed }) })
      );
      await user.click(helpfulIn(lastAnswer()));
      await screen.findByText('Grazie!');

      rerender(transcript({ thread: reloaded, stream: stream() }));

      const saved = lastAnswer();
      expect(saved).toHaveTextContent(answer);
      expect(helpfulIn(saved)).toHaveAttribute('aria-pressed', 'true');
      expect(within(saved).getByRole('button', { name: 'Risposta non utile' })).toHaveAttribute(
        'aria-pressed',
        'false'
      );
      expect(within(saved).getByText('Grazie!')).toBeInTheDocument();

      // Il pollice è ancora premuto: un altro tocco non manda una seconda riga.
      await user.click(helpfulIn(saved));
      expect(submitKbFeedback).toHaveBeenCalledTimes(1);
    });

    it('un invio ancora in corso alla rilettura: nessun secondo invio, e la conferma arriva', async () => {
      let confirm: () => void = () => {};
      submitKbFeedback.mockReturnValue(
        new Promise<void>(resolve => {
          confirm = resolve;
        })
      );
      const user = userEvent.setup();
      const { rerender } = render(
        transcript({ thread: thread(), stream: stream({ turn: completed }) })
      );
      await user.click(helpfulIn(lastAnswer()));

      rerender(transcript({ thread: reloaded, stream: stream() }));
      await user.click(helpfulIn(lastAnswer()));
      expect(submitKbFeedback).toHaveBeenCalledTimes(1);

      // La risposta del server arriva a bolla cambiata: la conferma si vede su quella nuova.
      await act(async () => {
        confirm();
      });
      expect(helpfulIn(lastAnswer())).toHaveAttribute('aria-pressed', 'true');
      expect(within(lastAnswer()).getByText('Grazie!')).toBeInTheDocument();
    });

    it('resta mentre «Continua» prolunga la risposta valutata', async () => {
      const user = userEvent.setup();
      const { rerender } = render(transcript({ thread: WITH_CUT_ANSWER }));
      await user.click(helpfulIn(lastAnswer()));
      await within(lastAnswer()).findByText('Grazie!');

      const extended = `${CUT} Il primo giocatore è chi ha navigato per ultimo.`;
      rerender(
        transcript({
          thread: WITH_CUT_ANSWER,
          stream: stream({
            turn: {
              ...continuationTurn('m4', CUT),
              phase: 'finishing',
              answer: extended,
              answerMessageId: 'm4',
              references: [{ pdfId: PDF_A, page: 4 }],
            },
          }),
        })
      );

      const last = lastAnswer();
      expect(last).toHaveTextContent(extended);
      expect(helpfulIn(last)).toHaveAttribute('aria-pressed', 'true');
      expect(within(last).getByText('Grazie!')).toBeInTheDocument();
      await user.click(helpfulIn(last));
      expect(submitKbFeedback).toHaveBeenCalledTimes(1);
    });
  });

  it('un Complete senza answerMessageId: riferimenti sì, valutazione no', () => {
    render(
      transcript({
        thread: thread(),
        stream: stream({
          turn: turn({
            phase: 'done',
            answer: 'Sì, se scarta una carta vento.',
            references: [{ pdfId: PDF_B, page: null }],
          }),
        }),
      })
    );

    expect(
      within(lastAnswer()).getByRole('button', { name: 'Appendice carte' })
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Risposta utile' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Risposta non utile' })).not.toBeInTheDocument();
  });

  it('il seguito «Puoi anche chiedere» solo a stream chiuso, dopo l’ultima risposta', async () => {
    const user = userEvent.setup();
    const onAsk = vi.fn();
    const answered = thread(
      ...SAVED.messages,
      message('m3', 'user', Q2),
      message('m4', 'assistant', 'Sì, nel tuo turno.', [{ pdfId: PDF_A, page: 14 }])
    );
    const followUps = ['Chi è il primo giocatore?', 'Quando finisce il round?'];

    // Il Complete è arrivato e lo stream porta ancora il seguito: non è della chat finché lo stream non si chiude.
    const { rerender } = render(
      transcript({
        onAsk,
        stream: stream({
          turn: turn({
            phase: 'finishing',
            answer: 'Sì, nel tuo turno.',
            answerMessageId: 'm4',
            followUps,
          }),
        }),
      })
    );
    expect(screen.queryByText('Puoi anche chiedere')).not.toBeInTheDocument();

    rerender(transcript({ onAsk, thread: answered, stream: stream({ followUps }) }));
    const label = screen.getByText('Puoi anche chiedere');
    expect(follows(lastAnswer(), label)).toBe(true);
    const group = screen.getByRole('group', { name: 'Puoi anche chiedere' });
    expect(within(group).getAllByRole('button')).toHaveLength(2);
    await user.click(within(group).getByRole('button', { name: 'Chi è il primo giocatore?' }));
    expect(onAsk).toHaveBeenCalledWith('Chi è il primo giocatore?');

    // «Continua» sull'ultima risposta: mentre la prolunga, il seguito aspetta.
    rerender(
      transcript({
        onAsk,
        thread: answered,
        stream: stream({
          followUps,
          turn: {
            ...continuationTurn('m4', 'Sì, nel tuo turno.'),
            phase: 'writing',
            answer: 'Sì, nel tuo turno. E',
          },
        }),
      })
    );
    expect(screen.queryByText('Puoi anche chiedere')).not.toBeInTheDocument();
  });

  it('conversazione vuota: «Cosa vuoi sapere su Porto Ventoso?», «Rispondo leggendo il manuale, e ti dico in che pagina guardare.», «Prova a chiedere»; un tocco invia così com’è', async () => {
    const user = userEvent.setup();
    const onAsk = vi.fn();
    const { rerender } = render(transcript({ thread: null, onAsk }));

    expect(
      screen.getByRole('heading', { name: 'Cosa vuoi sapere su Porto Ventoso?' })
    ).toBeInTheDocument();
    expect(
      screen.getByText('Rispondo leggendo il manuale, e ti dico in che pagina guardare.')
    ).toBeInTheDocument();
    const group = screen.getByRole('group', { name: 'Prova a chiedere' });
    const questions = startingQuestions('Porto Ventoso');
    expect(within(group).getAllByRole('button')).toHaveLength(questions.length);
    for (const question of questions) {
      expect(within(group).getByRole('button', { name: question })).toBeEnabled();
    }

    await user.click(within(group).getByRole('button', { name: 'Come si vince a Porto Ventoso?' }));
    expect(onAsk).toHaveBeenCalledWith('Come si vince a Porto Ventoso?');

    // Spente mentre la chat è occupata, e con la quota esaurita.
    rerender(transcript({ thread: null, onAsk, stream: stream({ busy: true }) }));
    for (const button of within(
      screen.getByRole('group', { name: 'Prova a chiedere' })
    ).getAllByRole('button')) {
      expect(button).toBeDisabled();
    }
    rerender(
      transcript({
        thread: thread(),
        onAsk,
        stream: stream({ quotaUntil: new Date('2026-12-15T00:00:00Z') }),
      })
    );
    for (const button of within(
      screen.getByRole('group', { name: 'Prova a chiedere' })
    ).getAllByRole('button')) {
      expect(button).toBeDisabled();
    }
  });

  it('gioco privato: «Rispondo leggendo il PDF che hai caricato, e ti dico dove guardare.»', () => {
    render(
      transcript({
        game: { kind: 'private', id: 'p1', title: 'Draghi di Cartone', coverUrl: null },
        thread: null,
        startingQuestions: startingQuestions('Draghi di Cartone'),
      })
    );

    expect(
      screen.getByRole('heading', { name: 'Cosa vuoi sapere su Draghi di Cartone?' })
    ).toBeInTheDocument();
    expect(
      screen.getByText('Rispondo leggendo il PDF che hai caricato, e ti dico dove guardare.')
    ).toBeInTheDocument();
    expect(screen.queryByText(/ti dico in che pagina guardare/)).not.toBeInTheDocument();
  });

  it("NO_RESULTS: «Non l'ho trovato nel manuale di Porto Ventoso.», il suggerimento, «Prova a chiedere» con le prime due domande d’avvio", async () => {
    const user = userEvent.setup();
    const onAsk = vi.fn();
    render(
      transcript({
        onAsk,
        stream: stream({ turn: turn({ phase: 'no-results', errorCode: 'NO_RESULTS' }) }),
      })
    );

    expect(lastQuestion()).toHaveTextContent(Q2);
    const miss = lastAnswer();
    expect(within(miss).getByText("Non l'ho trovato nel manuale di Porto Ventoso.").tagName).toBe(
      'B'
    );
    expect(miss).toHaveTextContent(
      "Non l'ho trovato nel manuale di Porto Ventoso. Prova con altre parole, o con il nome che usa il gioco."
    );
    expect(miss).toHaveAttribute('data-grounded', 'false');
    expect(within(miss).queryByRole('button', { name: 'Risposta utile' })).not.toBeInTheDocument();

    const group = screen.getByRole('group', { name: 'Prova a chiedere' });
    expect(follows(miss, group)).toBe(true);
    const suggestions = within(group).getAllByRole('button');
    expect(suggestions).toHaveLength(2);
    expect(suggestions[0]).toHaveAccessibleName('Come si prepara una partita a Porto Ventoso?');
    expect(suggestions[1]).toHaveAccessibleName('Come si vince a Porto Ventoso?');
    await user.click(suggestions[0]);
    expect(onAsk).toHaveBeenCalledWith('Come si prepara una partita a Porto Ventoso?');
  });

  it('quota: la domanda resta, sotto l’avviso della quota, senza link', () => {
    render(
      transcript({
        stream: stream({
          turn: turn({
            phase: 'quota',
            errorCode: 'TIER_LIMIT_EXCEEDED',
            tierLimit: {
              current: 20,
              max: 20,
              upgradeUrl: '/pricing',
              resetsAt: '2026-12-15T00:00:00Z',
            },
          }),
          quotaUntil: new Date('2026-12-15T00:00:00Z'),
        }),
      })
    );

    expect(lastQuestion()).toHaveTextContent(Q2);
    const title = screen.getByText(TIER_LIMIT_TITLE);
    expect(follows(lastQuestion(), title)).toBe(true);
    expect(screen.getByText(/^Hai usato 20 domande su 20 del tuo piano\./)).toBeInTheDocument();
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
    // Nessuna risposta per la domanda fermata: resta solo quella salvata.
    expect(answers()).toHaveLength(1);
  });

  it('interrotta: il testo arrivato, «Risposta incompleta», «Riprova» rifà la domanda', async () => {
    const user = userEvent.setup();
    const retry = vi.fn();
    const arrived =
      'All’inizio del round il primo giocatore mette all’asta una carta porto. Ognuno, in ordine di turno, può rilanciare';
    render(
      transcript({
        stream: stream({
          retry,
          turn: turn({
            phase: 'interrupted',
            answer: arrived,
            errorMessage: qaStreamKnownErrorMessage('AI_STREAM_INTERRUPTED') ?? null,
          }),
        }),
      })
    );

    const answer = lastAnswer();
    expect(answer).toHaveTextContent(arrived);
    expect(answer).not.toHaveAttribute('data-grounded', 'false');
    expect(within(answer).getByText('Risposta incompleta')).toBeInTheDocument();
    expect(
      within(answer).getByText(
        'La risposta si è interrotta prima della fine, quindi non è completa. Riprova a chiedere.'
      )
    ).toBeInTheDocument();
    expect(
      within(answer).queryByRole('button', { name: 'Risposta utile' })
    ).not.toBeInTheDocument();

    await user.click(within(answer).getByRole('button', { name: 'Riprova' }));
    expect(retry).toHaveBeenCalledTimes(1);
  });

  it('fallita senza testo: la frase e «Riprova»', async () => {
    const user = userEvent.setup();
    const retry = vi.fn();
    render(
      transcript({
        stream: stream({
          retry,
          turn: turn({
            phase: 'failed',
            errorMessage: QA_GENERIC_FAILURE_MESSAGE,
          }),
        }),
      })
    );

    expect(lastQuestion()).toHaveTextContent(Q2);
    const phrase = screen.getByText('Non sono riuscito a rispondere. Riprova tra poco.');
    expect(follows(lastQuestion(), phrase)).toBe(true);
    // Nessuna bolla vuota per una risposta che non è arrivata.
    expect(answers()).toHaveLength(1);

    await user.click(screen.getByRole('button', { name: 'Riprova' }));
    expect(retry).toHaveBeenCalledTimes(1);
  });

  it('Continua la risposta sotto l’ultima risposta quando c’è un gettone', async () => {
    const user = userEvent.setup();
    const continueAnswer = vi.fn();
    const { rerender } = render(
      transcript({
        thread: WITH_CUT_ANSWER,
        stream: stream({ continueAnswer, continuable: { messageId: 'm4', token: 'tok' } }),
      })
    );

    const [first, last] = answers();
    expect(
      within(first).queryByRole('button', { name: 'Continua la risposta' })
    ).not.toBeInTheDocument();
    await user.click(within(last).getByRole('button', { name: 'Continua la risposta' }));
    expect(continueAnswer).toHaveBeenCalledTimes(1);

    rerender(
      transcript({
        thread: WITH_CUT_ANSWER,
        stream: stream({
          continueAnswer,
          busy: true,
          continuable: { messageId: 'm4', token: 'tok' },
        }),
      })
    );
    expect(screen.getByRole('button', { name: 'Continua la risposta' })).toBeDisabled();

    rerender(transcript({ thread: WITH_CUT_ANSWER, stream: stream({ continueAnswer }) }));
    expect(screen.queryByRole('button', { name: 'Continua la risposta' })).not.toBeInTheDocument();
  });

  it('Continua rifiutato: «La risposta resta tagliata» con la frase di qaStreamErrors', () => {
    render(
      transcript({
        thread: WITH_CUT_ANSWER,
        stream: stream({
          turn: {
            ...continuationTurn('m4', CUT),
            phase: 'failed',
            errorCode: CONTINUATION_INVALID,
            errorMessage: qaStreamKnownErrorMessage(CONTINUATION_INVALID) ?? null,
          },
        }),
      })
    );

    // La risposta salvata resta com'è: il testo, i riferimenti e la valutazione.
    expect(answers()).toHaveLength(2);
    const last = lastAnswer();
    expect(last).toHaveTextContent(CUT);
    expect(
      within(last).getByRole('button', { name: 'Regolamento (IT) · p. 4' })
    ).toBeInTheDocument();
    expect(within(last).getByRole('button', { name: 'Risposta utile' })).toBeInTheDocument();
    expect(within(last).getByText('La risposta resta tagliata')).toBeInTheDocument();
    expect(
      within(last).getByText(
        'Questa risposta non si può più continuare. Fai di nuovo la domanda per avere la risposta completa.'
      )
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Continua la risposta' })).not.toBeInTheDocument();
  });

  it('Continua non partito: «Non è stato possibile continuare la risposta. Riprova.», e il pulsante resta', () => {
    render(
      transcript({
        thread: WITH_CUT_ANSWER,
        stream: stream({
          continuable: { messageId: 'm4', token: 'tok' },
          turn: {
            ...continuationTurn('m4', CUT),
            phase: 'failed',
            errorMessage: QA_CONTINUATION_FAILED_MESSAGE,
          },
        }),
      })
    );

    const last = lastAnswer();
    expect(last).toHaveTextContent(CUT);
    expect(
      within(last).getByText('Non è stato possibile continuare la risposta. Riprova.')
    ).toBeInTheDocument();
    expect(within(last).getByRole('button', { name: 'Continua la risposta' })).toBeEnabled();
    expect(screen.queryByText('La risposta resta tagliata')).not.toBeInTheDocument();
  });

  // Revisione finale, I1: un «Continua» chiuso prima del Complete ha speso il gettone, e «Continua» non torna. La
  // risposta salvata resta com'è, coi suoi riferimenti e la sua valutazione; «Riprova» rifà la domanda che la precede.
  describe('un «Continua» che non finisce: la risposta salvata com’è, e «Riprova» rifà la domanda', () => {
    const arrived = ' Il primo giocatore è';

    function closedContinuation(overrides: Partial<ChatTurn>): ChatTurn {
      return { ...continuationTurn('m4', CUT), ...overrides };
    }

    /** La risposta salvata m4 com'è nel thread: il testo, i riferimenti, la valutazione; niente «Continua». */
    function expectSavedCutAnswer(last: HTMLElement): void {
      expect(answers()).toHaveLength(2);
      expect(last).toHaveTextContent(CUT);
      expect(
        within(last).getByRole('button', { name: 'Regolamento (IT) · p. 4' })
      ).toBeInTheDocument();
      expect(within(last).getByRole('button', { name: 'Risposta utile' })).toBeInTheDocument();
      expect(within(last).getByRole('button', { name: 'Risposta non utile' })).toBeInTheDocument();
      expect(
        screen.queryByRole('button', { name: 'Continua la risposta' })
      ).not.toBeInTheDocument();
    }

    it('interrotto: «Risposta incompleta», il testo arrivato non resta, il voto sì; «Riprova» rifà la domanda', async () => {
      const user = userEvent.setup();
      const retry = vi.fn();
      const { rerender } = render(
        transcript({ thread: WITH_CUT_ANSWER, stream: stream({ retry }) })
      );
      await user.click(within(lastAnswer()).getByRole('button', { name: 'Risposta utile' }));
      await within(lastAnswer()).findByText('Grazie!');

      rerender(
        transcript({
          thread: WITH_CUT_ANSWER,
          stream: stream({
            retry,
            turn: closedContinuation({
              phase: 'interrupted',
              answer: `${CUT}${arrived}`,
              errorCode: 'AI_STREAM_INTERRUPTED',
              errorMessage: qaStreamKnownErrorMessage('AI_STREAM_INTERRUPTED') ?? null,
            }),
          }),
        })
      );

      const last = lastAnswer();
      expectSavedCutAnswer(last);
      // Il server non ha salvato il pezzo arrivato: a schermo c'è la risposta com'è salvata, come dopo «Ferma».
      expect(last).not.toHaveTextContent(arrived.trim());
      expect(within(last).getByRole('button', { name: 'Risposta utile' })).toHaveAttribute(
        'aria-pressed',
        'true'
      );
      expect(within(last).getByText('Risposta incompleta')).toBeInTheDocument();
      expect(
        within(last).getByText(
          'La risposta si è interrotta prima della fine, quindi non è completa. Riprova a chiedere.'
        )
      ).toBeInTheDocument();

      await user.click(within(last).getByRole('button', { name: 'Riprova' }));
      expect(retry).toHaveBeenCalledTimes(1);
    });

    it('senza passi nel manuale: «La risposta resta tagliata» e «Riprova», senza «Prova a chiedere»', async () => {
      const user = userEvent.setup();
      const retry = vi.fn();
      render(
        transcript({
          thread: WITH_CUT_ANSWER,
          stream: stream({
            retry,
            turn: closedContinuation({ phase: 'no-results', errorCode: 'NO_RESULTS' }),
          }),
        })
      );

      const last = lastAnswer();
      expectSavedCutAnswer(last);
      expect(within(last).getByText('La risposta resta tagliata')).toBeInTheDocument();
      expect(
        within(last).getByText(
          'Questa risposta non si può più continuare. Fai di nuovo la domanda per avere la risposta completa.'
        )
      ).toBeInTheDocument();
      expect(screen.queryByText(/Non l'ho trovato nel manuale/)).not.toBeInTheDocument();
      expect(screen.queryByRole('group', { name: 'Prova a chiedere' })).not.toBeInTheDocument();

      await user.click(within(last).getByRole('button', { name: 'Riprova' }));
      expect(retry).toHaveBeenCalledTimes(1);
    });

    it('fermato dalla quota: l’avviso della quota, «Riprova» spento finché la quota non riparte', async () => {
      const user = userEvent.setup();
      const retry = vi.fn();
      const quota = closedContinuation({
        phase: 'quota',
        errorCode: 'TIER_LIMIT_EXCEEDED',
        tierLimit: {
          current: 20,
          max: 20,
          upgradeUrl: '/pricing',
          resetsAt: '2026-12-15T00:00:00Z',
        },
      });
      const { rerender } = render(
        transcript({
          thread: WITH_CUT_ANSWER,
          stream: stream({ retry, turn: quota, quotaUntil: new Date('2026-12-15T00:00:00Z') }),
        })
      );

      const last = lastAnswer();
      expectSavedCutAnswer(last);
      expect(within(last).getByText(TIER_LIMIT_TITLE)).toBeInTheDocument();
      expect(within(last).queryByRole('link')).not.toBeInTheDocument();
      expect(within(last).getByRole('button', { name: 'Riprova' })).toBeDisabled();

      rerender(transcript({ thread: WITH_CUT_ANSWER, stream: stream({ retry, turn: quota }) }));
      await user.click(within(lastAnswer()).getByRole('button', { name: 'Riprova' }));
      expect(retry).toHaveBeenCalledTimes(1);
    });

    // Un errore del server che non è un rifiuto del gateway spende il gettone (`keepsContinuable` dello stream), e
    // «Continua» non torna. Senza «Riprova» l'utente restava senza un pulsante. Il turno è quello che dà lo stream.
    it.each([
      ['un guasto del server', 'INTERNAL_ERROR', QA_GENERIC_FAILURE_MESSAGE],
      [
        'l’assistente non configurato',
        'AGENT_PROFILE_NOT_PUBLISHED',
        "L'assistente AI non è ancora configurato. Riprova più tardi.",
      ],
      [
        'l’interruzione prima del primo token',
        'AI_STREAM_INTERRUPTED',
        'La risposta si è interrotta prima della fine, quindi non è completa. Riprova a chiedere.',
      ],
      [
        'il gettone rifiutato',
        CONTINUATION_INVALID,
        'Questa risposta non si può più continuare. Fai di nuovo la domanda per avere la risposta completa.',
      ],
    ])(
      'fallito per %s (%s): la frase e «Riprova», che rifà la domanda',
      async (_, code, phrase) => {
        const user = userEvent.setup();
        const retry = vi.fn();
        const failed = applyStreamEvent(continuationTurn('m4', CUT), {
          type: QA_EVENT_TYPES.ERROR,
          data: { errorCode: code, errorMessage: 'An error occurred: Npgsql timeout' },
        });
        expect(failed.phase).toBe('failed');
        render(transcript({ thread: WITH_CUT_ANSWER, stream: stream({ retry, turn: failed }) }));

        const last = lastAnswer();
        expectSavedCutAnswer(last);
        expect(within(last).getByText(phrase)).toBeInTheDocument();
        expect(last).not.toHaveTextContent('Npgsql');

        await user.click(within(last).getByRole('button', { name: 'Riprova' }));
        expect(retry).toHaveBeenCalledTimes(1);
      }
    );

    it('rifiutato dal gateway prima del primo token: il gettone resta, quindi «Continua» e niente «Riprova»', () => {
      const failed = applyStreamEvent(continuationTurn('m4', CUT), {
        type: QA_EVENT_TYPES.ERROR,
        data: { errorCode: 'AI_PROVIDER_UNAVAILABLE' },
      });
      render(
        transcript({
          thread: WITH_CUT_ANSWER,
          stream: stream({ continuable: { messageId: 'm4', token: 'tok' }, turn: failed }),
        })
      );

      const last = lastAnswer();
      expect(
        within(last).getByText(
          'Il servizio AI è temporaneamente non disponibile. Riprova tra qualche minuto.'
        )
      ).toBeInTheDocument();
      expect(within(last).getByRole('button', { name: 'Continua la risposta' })).toBeEnabled();
      expect(screen.queryByRole('button', { name: 'Riprova' })).not.toBeInTheDocument();
    });
  });

  it('una domanda troppo corta: la frase, senza «Riprova», che rimanderebbe la stessa domanda', () => {
    render(
      transcript({
        stream: stream({
          turn: turn({
            question: 'ok',
            phase: 'failed',
            errorCode: 'INVALID_QUERY',
            errorMessage: qaStreamKnownErrorMessage('INVALID_QUERY') ?? null,
          }),
        }),
      })
    );

    expect(lastQuestion()).toHaveTextContent('ok');
    expect(screen.getByText('Scrivi una domanda di almeno tre caratteri.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Riprova' })).not.toBeInTheDocument();
  });

  it('un turno che il thread riletto contiene già non si vede due volte', () => {
    const answer = 'Sì, nel tuo turno.';
    const reloaded = thread(
      ...SAVED.messages,
      message('m3', 'user', Q2),
      message('m4', 'assistant', answer, [{ pdfId: PDF_A, page: 14 }])
    );
    const finished = turn({ phase: 'done', answer, answerMessageId: 'm4' });
    const { rerender } = render(
      transcript({ thread: reloaded, stream: stream({ turn: finished }) })
    );

    expect(screen.getAllByText(Q2)).toHaveLength(1);
    expect(screen.getAllByText(answer)).toHaveLength(1);
    expect(answers()).toHaveLength(2);

    // Una risposta che il thread non contiene ancora resta in coda.
    rerender(
      transcript({
        thread: reloaded,
        stream: stream({ turn: { ...finished, answerMessageId: 'm6' } }),
      })
    );
    expect(screen.getAllByText(Q2)).toHaveLength(2);
    expect(answers()).toHaveLength(3);
  });
});
