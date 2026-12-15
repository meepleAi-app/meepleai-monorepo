/**
 * #5367 (C9): il turno della chat del gioco come macchina a stati.
 *
 * Il turno è la domanda in corso, o il «Continua» in corso, con ciò che lo stream ne ha detto finora. I test lo guidano
 * con gli eventi come arrivano dal filo (`{ type, data }`, coi numeri di `StreamingEventType`), e con la chiusura dello
 * stream o il guasto del trasporto, che chi legge lo stream gli passa.
 */

import { describe, expect, it } from 'vitest';

import {
  CONTINUATION_INVALID,
  QA_GENERIC_FAILURE_MESSAGE,
  QA_TOO_MANY_REQUESTS_MESSAGE,
  QaTooManyRequestsError,
  qaStreamKnownErrorMessage,
} from '@/components/chat-unified/qaStreamErrors';
import type { QaStreamEvent } from '@/lib/api/clients/chatClient';

import {
  applyStreamEvent,
  closeStream,
  continuationTurn,
  failTransport,
  isAnswering,
  questionTurn,
  type ChatTurn,
} from '../game-chat-turn';

const PDF_A = '3f2b8c1e-5a4d-4e6f-8a9b-0c1d2e3f4a5b';
const PDF_B = '9d8c7b6a-1e2f-4a3b-9c4d-5e6f7a8b9c0d';

/** La frase di una risposta interrotta dopo del testo, qualunque sia il codice che l'ha fermata. */
const INTERRUPTED = qaStreamKnownErrorMessage('AI_STREAM_INTERRUPTED');

// Gli eventi col numero che hanno sul filo, non con le costanti del client: se una costante cambiasse, il turno e i
// test cambierebbero insieme e nessuno se ne accorgerebbe.
const stateUpdate = (data: unknown): QaStreamEvent => ({ type: 0, data });
const citations = (data: unknown): QaStreamEvent => ({ type: 1, data });
const complete = (data: unknown): QaStreamEvent => ({ type: 4, data });
const error = (data: unknown): QaStreamEvent => ({ type: 5, data });
const token = (text: string): QaStreamEvent => ({ type: 7, data: { token: text } });
const followUp = (questions: readonly string[]): QaStreamEvent => ({
  type: 8,
  data: { questions },
});
const inlineCitations = (data: unknown): QaStreamEvent => ({ type: 28, data });
const continuationAvailable = (continuationToken: string): QaStreamEvent => ({
  type: 29,
  data: { continuationToken, reason: 'max_tokens_reached' },
});
const continuationReplace = (replace: string): QaStreamEvent => ({ type: 30, data: { replace } });

function play(turn: ChatTurn, ...events: readonly QaStreamEvent[]): ChatTurn {
  return events.reduce<ChatTurn>((current, event) => applyStreamEvent(current, event), turn);
}

/** Una risposta arrivata per intero e salvata, in attesa di ciò che segue il Complete. */
function finishedAnswer(): ChatTurn {
  return play(
    questionTurn('Quante carte si pescano?'),
    token('Se ne pescano due.'),
    complete({ answerMessageId: 'm2', references: [{ pdfId: PDF_A, page: 9 }] })
  );
}

describe('il turno della chat del gioco', () => {
  it('un token porta da searching a writing e accoda il testo', () => {
    const start = questionTurn('Quante carte si pescano?');
    expect(start).toEqual({
      kind: 'question',
      question: 'Quante carte si pescano?',
      baseMessageId: null,
      baseAnswer: '',
      answer: '',
      phase: 'searching',
      answerMessageId: null,
      references: [],
      followUps: [],
      continuationToken: null,
      errorCode: null,
      errorMessage: null,
      tierLimit: null,
    });
    expect(isAnswering(start)).toBe(true);

    const first = applyStreamEvent(start, token('Se ne pescano '));
    expect(first.phase).toBe('writing');
    expect(first.answer).toBe('Se ne pescano ');
    expect(isAnswering(first)).toBe(true);

    const second = applyStreamEvent(first, token('due.'));
    expect(second.phase).toBe('writing');
    expect(second.answer).toBe('Se ne pescano due.');

    // Un token senza testo (un evento guasto) non dice che la risposta è cominciata.
    expect(applyStreamEvent(start, { type: 7, data: {} })).toEqual(start);
    expect(isAnswering(null)).toBe(false);
  });

  it('lo stato del server non cambia né fase né testo', () => {
    const searching = questionTurn('Quante carte si pescano?');
    expect(
      applyStreamEvent(searching, stateUpdate({ message: 'Cerco nel manuale', chatThreadId: 't1' }))
    ).toEqual(searching);

    const writing = play(searching, token('Se ne pescano'));
    expect(applyStreamEvent(writing, stateUpdate({ message: 'Scrivo la risposta' }))).toEqual(
      writing
    );
  });

  it('le citazioni non entrano nel turno', () => {
    const writing = play(questionTurn('Quante carte si pescano?'), token('Se ne pescano'));
    const afterCitations = applyStreamEvent(
      writing,
      citations({ citations: [{ text: 'TESTO LETTERALE', source: `PDF:${PDF_A}`, page: 9 }] })
    );
    expect(afterCitations).toEqual(writing);
    expect(JSON.stringify(afterCitations)).not.toContain('TESTO LETTERALE');

    // Dopo il Complete, le posizioni in linea non cambiano i riferimenti che il Complete ha portato.
    const finishing = finishedAnswer();
    expect(
      applyStreamEvent(
        finishing,
        inlineCitations({
          citations: [
            {
              startOffset: 0,
              endOffset: 9,
              snippetIndex: 0,
              pageNumber: 3,
              pdfDocumentId: PDF_B,
              confidence: 0.9,
            },
          ],
        })
      )
    ).toEqual(finishing);
  });

  it('Complete porta a finishing, con l’id della risposta salvata e i riferimenti', () => {
    const turn = play(
      questionTurn('Quante carte si pescano?'),
      token('Se ne pescano due.'),
      complete({ totalTokens: 5, answerMessageId: 'm2', references: [{ pdfId: PDF_A, page: 9 }] })
    );

    expect(turn.phase).toBe('finishing');
    expect(turn.answerMessageId).toBe('m2');
    expect(turn.references).toEqual([{ pdfId: PDF_A, page: 9 }]);
    expect(turn.answer).toBe('Se ne pescano due.');
    expect(isAnswering(turn)).toBe(false);
  });

  it('un Complete senza id: answerMessageId null, riferimenti come arrivano', () => {
    const turn = play(
      questionTurn('Quante carte si pescano?'),
      token('Se ne pescano due.'),
      complete({
        references: [
          { pdfId: PDF_B, page: null },
          { pdfId: PDF_A, page: 2 },
        ],
      })
    );

    expect(turn.phase).toBe('finishing');
    expect(turn.answerMessageId).toBeNull();
    expect(turn.references).toEqual([
      { pdfId: PDF_B, page: null },
      { pdfId: PDF_A, page: 2 },
    ]);
  });

  it('la chiusura dello stream dopo Complete porta a done', () => {
    const finishing = finishedAnswer();

    const done = closeStream(finishing);

    expect(done).toEqual({ ...finishing, phase: 'done' });
    expect(isAnswering(done)).toBe(false);
  });

  it('i follow-up si leggono, al più tre', () => {
    const turn = play(
      finishedAnswer(),
      followUp(['E con due giocatori?', 'E nel turno finale?', 'E i jolly?', 'E poi?'])
    );

    expect(turn.followUps).toEqual(['E con due giocatori?', 'E nel turno finale?', 'E i jolly?']);
    expect(closeStream(turn).followUps).toEqual(turn.followUps);
  });

  it('ContinuationAvailable tiene il gettone', () => {
    const turn = play(finishedAnswer(), continuationAvailable('tok'));

    expect(turn.continuationToken).toBe('tok');
    expect(turn.phase).toBe('finishing');
    expect(closeStream(turn).continuationToken).toBe('tok');
  });

  it('ContinuationReplace toglie la riga incompleta', () => {
    const start = continuationTurn('m1', 'a\nb');

    const replaced = applyStreamEvent(start, continuationReplace('b'));
    expect(replaced.answer).toBe('a\n');
    expect(replaced.baseAnswer).toBe('a\nb');

    // I token che seguono cominciano con la riga riscritta per intero.
    expect(applyStreamEvent(replaced, token('b completa.')).answer).toBe('a\nb completa.');
  });

  it('TIER_LIMIT_EXCEEDED: fase quota, con usate, massimo e resetsAt', () => {
    const turn = applyStreamEvent(
      questionTurn('Quante carte si pescano?'),
      error({
        errorCode: 'TIER_LIMIT_EXCEEDED',
        errorMessage: 'Daily question limit reached. Upgrade your plan for more.',
        limitType: 'questions',
        current: 20,
        max: 20,
        upgradeUrl: '/pricing',
        resetsAt: '2026-12-16T00:00:00Z',
      })
    );

    expect(turn.phase).toBe('quota');
    expect(turn.tierLimit).toEqual({
      current: 20,
      max: 20,
      upgradeUrl: '/pricing',
      resetsAt: '2026-12-16T00:00:00Z',
    });
    expect(turn.errorCode).toBe('TIER_LIMIT_EXCEEDED');
    // La frase della quota la compone l'avviso, dalla quota: quella del server rimanda ai piani (#5286).
    expect(turn.errorMessage).toBeNull();
    expect(turn.question).toBe('Quante carte si pescano?');
  });

  it('NO_RESULTS: fase no-results, senza frase', () => {
    const turn = applyStreamEvent(
      questionTurn('Si può volare?'),
      error({ errorCode: 'NO_RESULTS', errorMessage: 'No relevant passages found' })
    );

    expect(turn.phase).toBe('no-results');
    expect(turn.errorCode).toBe('NO_RESULTS');
    expect(turn.errorMessage).toBeNull();
  });

  it('un errore dopo del testo: interrupted, con la frase di AI_STREAM_INTERRUPTED', () => {
    expect(INTERRUPTED).toEqual(expect.any(String));

    const turn = play(
      questionTurn('Quante carte si pescano?'),
      token('Ogni giocatore'),
      error({ errorCode: 'AI_PROVIDER_UNAVAILABLE', errorMessage: 'Provider down' })
    );

    expect(turn.phase).toBe('interrupted');
    expect(turn.answer).toBe('Ogni giocatore');
    expect(turn.errorCode).toBe('AI_PROVIDER_UNAVAILABLE');
    expect(turn.errorMessage).toBe(INTERRUPTED);
  });

  it('un errore senza testo: failed, con la frase del codice o quella generica, mai il testo del server', () => {
    const known = applyStreamEvent(
      questionTurn('Q?'),
      error({ errorCode: 'AI_PROVIDER_UNAVAILABLE', errorMessage: 'Provider down' })
    );
    expect(known.phase).toBe('failed');
    expect(known.errorCode).toBe('AI_PROVIDER_UNAVAILABLE');
    expect(known.errorMessage).toBe(qaStreamKnownErrorMessage('AI_PROVIDER_UNAVAILABLE'));
    expect(known.errorMessage).toEqual(expect.any(String));

    const internal = applyStreamEvent(
      questionTurn('Q?'),
      error({ errorCode: 'INTERNAL_ERROR', errorMessage: 'An error occurred: Npgsql timeout' })
    );
    expect(internal.phase).toBe('failed');
    expect(internal.errorMessage).toBe(QA_GENERIC_FAILURE_MESSAGE);
    expect(JSON.stringify(internal)).not.toContain('Npgsql');

    const withoutCode = applyStreamEvent(questionTurn('Q?'), error({ message: 'boom' }));
    expect(withoutCode.phase).toBe('failed');
    expect(withoutCode.errorCode).toBeNull();
    expect(withoutCode.errorMessage).toBe(QA_GENERIC_FAILURE_MESSAGE);
  });

  it('un errore dopo Complete non tocca la risposta', () => {
    const finishing = finishedAnswer();
    const internalError = error({
      errorCode: 'INTERNAL_ERROR',
      errorMessage: 'An error occurred: boom',
    });

    const afterError = applyStreamEvent(finishing, internalError);
    expect(afterError).toEqual(finishing);
    expect(closeStream(afterError).phase).toBe('done');

    const done = closeStream(finishing);
    expect(applyStreamEvent(done, internalError)).toEqual(done);
  });

  it('lo stream chiuso senza Complete: interrupted con del testo, failed senza', () => {
    const cut = closeStream(play(questionTurn('Q?'), token('Ogni giocatore')));
    expect(cut.phase).toBe('interrupted');
    expect(cut.answer).toBe('Ogni giocatore');
    expect(cut.errorCode).toBeNull();
    expect(cut.errorMessage).toBe(INTERRUPTED);

    const empty = closeStream(questionTurn('Q?'));
    expect(empty.phase).toBe('failed');
    expect(empty.errorCode).toBeNull();
    expect(empty.errorMessage).toBe(QA_GENERIC_FAILURE_MESSAGE);
  });

  // Dopo un Error chi legge lo stream lo vede chiudersi, e chiama closeStream col turno già chiuso: è il percorso più
  // comune. Un turno chiuso resta com'è, codice e quota compresi.
  it('la chiusura dello stream e un guasto del trasporto non cambiano un turno già chiuso', () => {
    const closed: ReadonlyArray<readonly [string, ChatTurn]> = [
      [
        'quota',
        applyStreamEvent(
          questionTurn('Q?'),
          error({ errorCode: 'TIER_LIMIT_EXCEEDED', current: 20, max: 20 })
        ),
      ],
      ['no-results', applyStreamEvent(questionTurn('Q?'), error({ errorCode: 'NO_RESULTS' }))],
      [
        'interrupted',
        play(
          questionTurn('Q?'),
          token('Ogni giocatore'),
          error({ errorCode: 'AI_STREAM_INTERRUPTED' })
        ),
      ],
      ['failed', applyStreamEvent(questionTurn('Q?'), error({ errorCode: 'INTERNAL_ERROR' }))],
      ['done', closeStream(finishedAnswer())],
    ];

    for (const [phase, turn] of closed) {
      expect(turn.phase).toBe(phase);
      expect(closeStream(turn)).toEqual(turn);
      expect(failTransport(turn, new TypeError('network error'))).toEqual(turn);
    }
  });

  it('la quota e NO_RESULTS vengono prima della regola del testo: anche dopo un token, non interrupted', () => {
    const quota = play(
      questionTurn('Q?'),
      token('Ogni giocatore'),
      error({ errorCode: 'TIER_LIMIT_EXCEEDED', current: 20, max: 20 })
    );
    expect(quota.phase).toBe('quota');
    expect(quota.errorCode).toBe('TIER_LIMIT_EXCEEDED');
    expect(quota.tierLimit).toMatchObject({ current: 20, max: 20 });

    const missed = play(
      questionTurn('Q?'),
      token('Ogni giocatore'),
      error({ errorCode: 'NO_RESULTS' })
    );
    expect(missed.phase).toBe('no-results');
    expect(missed.errorCode).toBe('NO_RESULTS');
    expect(missed.errorMessage).toBeNull();
  });

  it('un guasto di trasporto: il 429 ha la sua frase; dopo Complete il turno è done', () => {
    const tooMany = failTransport(questionTurn('Q?'), new QaTooManyRequestsError());
    expect(tooMany.phase).toBe('failed');
    expect(tooMany.errorCode).toBeNull();
    expect(tooMany.errorMessage).toBe(QA_TOO_MANY_REQUESTS_MESSAGE);

    const offline = failTransport(questionTurn('Q?'), new TypeError('Failed to fetch'));
    expect(offline.phase).toBe('failed');
    expect(offline.errorMessage).toBe(QA_GENERIC_FAILURE_MESSAGE);

    const cut = failTransport(
      play(questionTurn('Q?'), token('Ogni giocatore')),
      new TypeError('network error')
    );
    expect(cut.phase).toBe('interrupted');
    expect(cut.errorMessage).toBe(INTERRUPTED);

    // La risposta è arrivata per intero e il server l'ha salvata: si perde solo ciò che segue il Complete.
    const finishing = finishedAnswer();
    expect(failTransport(finishing, new TypeError('network error'))).toEqual({
      ...finishing,
      phase: 'done',
    });
  });

  it('una continuazione parte dal testo salvato e gli accoda i token', () => {
    const start = continuationTurn('m1', 'Ogni giocatore pesca');
    expect(start).toEqual({
      kind: 'continuation',
      question: '',
      baseMessageId: 'm1',
      baseAnswer: 'Ogni giocatore pesca',
      answer: 'Ogni giocatore pesca',
      phase: 'searching',
      answerMessageId: null,
      references: [],
      followUps: [],
      continuationToken: null,
      errorCode: null,
      errorMessage: null,
      tierLimit: null,
    });

    const next = applyStreamEvent(start, token(' due carte.'));
    expect(next.phase).toBe('writing');
    expect(next.answer).toBe('Ogni giocatore pesca due carte.');
    expect(next.baseAnswer).toBe('Ogni giocatore pesca');
  });

  it('CONTINUATION_INVALID su una continuazione: failed, con la sua frase e senza gettone', () => {
    const saved = 'Ogni giocatore pesca';
    const rejected = error({
      errorCode: 'CONTINUATION_INVALID',
      errorMessage: 'Continuation token is invalid or expired',
    });

    const turn = applyStreamEvent(continuationTurn('m1', saved), rejected);
    expect(turn.phase).toBe('failed');
    expect(turn.errorCode).toBe(CONTINUATION_INVALID);
    expect(turn.errorMessage).toBe(qaStreamKnownErrorMessage(CONTINUATION_INVALID));
    expect(turn.errorMessage).toEqual(expect.any(String));
    expect(turn.continuationToken).toBeNull();
    expect(turn.answer).toBe(saved);

    // Il gettone rifiutato viene prima della regola del testo: anche dopo token nuovi, failed e non
    // interrupted. Senza token nuovi quella regola darebbe failed comunque, quindi è questo il caso
    // che distingue il passo.
    const afterNewText = play(continuationTurn('m1', saved), token(' due'), rejected);
    expect(afterNewText.phase).toBe('failed');
    expect(afterNewText.errorCode).toBe(CONTINUATION_INVALID);
    expect(afterNewText.errorMessage).toBe(qaStreamKnownErrorMessage(CONTINUATION_INVALID));
    expect(afterNewText.continuationToken).toBeNull();
  });

  it('una continuazione interrotta dopo token nuovi: interrupted', () => {
    const saved = 'Ogni giocatore pesca';
    const stopped = error({
      errorCode: 'AI_STREAM_INTERRUPTED',
      errorMessage: 'Stream interrupted',
    });

    const turn = play(continuationTurn('m1', saved), token(' due carte'), stopped);
    expect(turn.phase).toBe('interrupted');
    expect(turn.answer).toBe('Ogni giocatore pesca due carte');
    expect(turn.errorMessage).toBe(INTERRUPTED);
    expect(closeStream(play(continuationTurn('m1', saved), token(' due carte'))).phase).toBe(
      'interrupted'
    );

    // Senza token nuovi non c'è testo di questo turno: il testo salvato da cui parte non conta.
    expect(applyStreamEvent(continuationTurn('m1', saved), stopped).phase).toBe('failed');
    expect(closeStream(continuationTurn('m1', saved)).phase).toBe('failed');
  });

  it('una continuazione che non parte: failed con «Non è stato possibile continuare la risposta. Riprova.»; il 429 con la sua frase', () => {
    const offline = failTransport(
      continuationTurn('m1', 'Ogni giocatore pesca'),
      new TypeError('Failed to fetch')
    );
    expect(offline.phase).toBe('failed');
    expect(offline.errorMessage).toBe('Non è stato possibile continuare la risposta. Riprova.');
    expect(offline.answer).toBe('Ogni giocatore pesca');

    const tooMany = failTransport(
      continuationTurn('m1', 'Ogni giocatore pesca'),
      new QaTooManyRequestsError()
    );
    expect(tooMany.phase).toBe('failed');
    expect(tooMany.errorMessage).toBe(QA_TOO_MANY_REQUESTS_MESSAGE);
  });
});
