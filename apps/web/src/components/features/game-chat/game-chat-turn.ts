/**
 * Il turno della chat del gioco (#5367, tappa 3 di #5297, compito C9): la domanda in corso, o il «Continua» in corso,
 * con ciò che lo stream ne ha detto finora.
 *
 * Una macchina a stati di funzioni pure. Il turno parte in `searching`, passa a `writing` col primo token e a
 * `finishing` col Complete; la chiusura dello stream lo porta a `done`. Un evento Error, uno stream chiuso senza
 * Complete o un guasto del trasporto lo chiudono prima, in una delle altre fasi. Lo stream della chat passa qui ogni
 * evento, e il turno ne esce nuovo.
 *
 * Due cose non entrano mai nel turno. Il testo del manuale: l'evento Citations si ignora, e i riferimenti vengono dal
 * Complete, solo PDF e pagina, esattamente quelli salvati con la risposta. E il testo di un errore del server: ogni
 * frase è una di `qaStreamErrors`, perché il catch-all del backend manda il messaggio dell'eccezione (#4332).
 */

import { withoutReplacedLine } from '@/components/chat-unified/continuationReplace';
import {
  CONTINUATION_INVALID,
  NO_RESULTS,
  QA_CONTINUATION_FAILED_MESSAGE,
  QA_GENERIC_FAILURE_MESSAGE,
  QA_TOO_MANY_REQUESTS_MESSAGE,
  QaTooManyRequestsError,
  qaStreamKnownErrorMessage,
} from '@/components/chat-unified/qaStreamErrors';
import { QA_EVENT_TYPES, type QaStreamEvent } from '@/lib/api/clients/chatClient';
import type { ManualReference } from '@/lib/api/schemas/chat.schemas';
import {
  qaCompleteOf,
  qaContinuationTokenOf,
  qaErrorOf,
  qaFollowUpsOf,
  qaTokenOf,
} from '@/lib/chat/qa-stream-events';
import { readTierLimit, TIER_LIMIT_EXCEEDED, type TierLimit } from '@/lib/tier-limit';

/**
 * - `searching`: chiesta, nessun token ancora.
 * - `writing`: arrivano i token.
 * - `finishing`: è arrivato il Complete; lo stream porta ancora ciò che lo segue (gettone, follow-up).
 * - `done`: lo stream si è chiuso dopo il Complete.
 * - `interrupted`: finito prima del Complete, dopo del testo di questo turno.
 * - `failed`: finito prima del Complete, senza testo di questo turno.
 * - `no-results`: nessun passo del manuale risponde.
 * - `quota`: per oggi le domande sono finite.
 */
export type ChatTurnPhase =
  | 'searching'
  | 'writing'
  | 'finishing'
  | 'done'
  | 'interrupted'
  | 'failed'
  | 'no-results'
  | 'quota';

export interface ChatTurn {
  /** Una domanda nuova, o il «Continua» di una risposta salvata. */
  readonly kind: 'question' | 'continuation';
  /** La domanda; `''` per una continuazione. */
  readonly question: string;
  /** Continuazione: la risposta salvata che prosegue. `null` per una domanda. */
  readonly baseMessageId: string | null;
  /** Continuazione: il testo salvato da cui parte; `''` per una domanda. */
  readonly baseAnswer: string;
  /** Il testo della risposta: per una continuazione, quello salvato e ciò che gli si accoda. */
  readonly answer: string;
  readonly phase: ChatTurnPhase;
  /** L'id con cui il server ha salvato la risposta, dal Complete; `null` prima, o se non l'ha salvata. */
  readonly answerMessageId: string | null;
  /** Dove nel manuale, dal Complete: solo PDF e pagina. Vuoto prima del Complete. */
  readonly references: readonly ManualReference[];
  /** Le domande di approfondimento che seguono il Complete. */
  readonly followUps: readonly string[];
  /** Il gettone di «Continua», per una risposta tagliata. */
  readonly continuationToken: string | null;
  /** Il codice dell'errore che ha chiuso il turno, com'è arrivato; `null` senza un codice (stream, trasporto). */
  readonly errorCode: string | null;
  /**
   * La frase da mostrare, sempre una delle nostre. `null` senza errore, e per NO_RESULTS e la quota: quelle frasi
   * le compone chi rende il turno, col titolo del gioco o con la quota.
   */
  readonly errorMessage: string | null;
  /** La quota esaurita, nella fase `quota`. */
  readonly tierLimit: TierLimit | null;
}

/** Il codice dell'interruzione a metà: la sua frase vale per ogni risposta finita prima del Complete dopo del testo. */
const AI_STREAM_INTERRUPTED = 'AI_STREAM_INTERRUPTED';

const INTERRUPTED_MESSAGE =
  qaStreamKnownErrorMessage(AI_STREAM_INTERRUPTED) ?? QA_GENERIC_FAILURE_MESSAGE;

/** La frase di quando il gettone di «Continua» non serve più (`CONTINUATION_INVALID`, #4389): la domanda va rifatta. */
export const CONTINUATION_INVALID_MESSAGE =
  qaStreamKnownErrorMessage(CONTINUATION_INVALID) ?? QA_GENERIC_FAILURE_MESSAGE;

function startingTurn(
  kind: ChatTurn['kind'],
  question: string,
  baseMessageId: string | null,
  baseAnswer: string
): ChatTurn {
  return {
    kind,
    question,
    baseMessageId,
    baseAnswer,
    answer: baseAnswer,
    phase: 'searching',
    answerMessageId: null,
    references: [],
    followUps: [],
    continuationToken: null,
    errorCode: null,
    errorMessage: null,
    tierLimit: null,
  };
}

/** Il turno di una domanda appena fatta. */
export function questionTurn(question: string): ChatTurn {
  return startingTurn('question', question, null, '');
}

/** Il turno di «Continua» sulla risposta salvata `baseMessageId`, che parte dal suo testo. */
export function continuationTurn(baseMessageId: string, savedAnswer: string): ChatTurn {
  return startingTurn('continuation', '', baseMessageId, savedAnswer);
}

/** La risposta è in corso: si cerca nel manuale o arrivano i token. Solo allora c'è qualcosa da fermare. */
export function isAnswering(turn: ChatTurn | null): boolean {
  return turn?.phase === 'searching' || turn?.phase === 'writing';
}

/** È arrivato del testo in questo turno. Una continuazione parte dal testo salvato, che non conta. */
function hasNewText(turn: ChatTurn): boolean {
  return turn.answer.length > turn.baseAnswer.length;
}

/** Il turno finito prima del Complete: interrotto se è arrivato del testo, fallito con `failure` altrimenti. */
function endedEarly(turn: ChatTurn, errorCode: string | null, failure: string): ChatTurn {
  return hasNewText(turn)
    ? { ...turn, phase: 'interrupted', errorCode, errorMessage: INTERRUPTED_MESSAGE }
    : { ...turn, phase: 'failed', errorCode, errorMessage: failure };
}

/** Il turno chiuso da un Error prima del Complete. Del server si leggono il codice e la quota, mai il messaggio. */
function endedByError(turn: ChatTurn, data: unknown): ChatTurn {
  const { code } = qaErrorOf(data);

  // Il gettone di una continuazione rifiutato: non è un guasto della risposta, e il gettone non tornerà valido.
  if (turn.kind === 'continuation' && code === CONTINUATION_INVALID) {
    return {
      ...turn,
      phase: 'failed',
      errorCode: code,
      errorMessage: CONTINUATION_INVALID_MESSAGE,
      continuationToken: null,
    };
  }
  if (code === TIER_LIMIT_EXCEEDED) {
    return { ...turn, phase: 'quota', errorCode: code, tierLimit: readTierLimit(data) };
  }
  if (code === NO_RESULTS) {
    return { ...turn, phase: 'no-results', errorCode: code };
  }
  return endedEarly(
    turn,
    code,
    qaStreamKnownErrorMessage(code ?? undefined) ?? QA_GENERIC_FAILURE_MESSAGE
  );
}

/** Gli eventi della risposta, finché non è arrivato il Complete. */
function whileAnswering(turn: ChatTurn, event: QaStreamEvent): ChatTurn {
  switch (event.type) {
    case QA_EVENT_TYPES.TOKEN: {
      const token = qaTokenOf(event.data);
      return token === '' ? turn : { ...turn, phase: 'writing', answer: turn.answer + token };
    }
    case QA_EVENT_TYPES.CONTINUATION_REPLACE:
      // #5247: l'ultima riga, tagliata a metà, che il modello riscrive per intero nei token che seguono.
      return { ...turn, answer: withoutReplacedLine(turn.answer, event.data) };
    case QA_EVENT_TYPES.COMPLETE: {
      const { answerMessageId, references } = qaCompleteOf(event.data);
      return { ...turn, phase: 'finishing', answerMessageId, references };
    }
    case QA_EVENT_TYPES.ERROR:
      return endedByError(turn, event.data);
    default:
      return turn;
  }
}

/**
 * Gli eventi che seguono il Complete. Un Error qui non tocca la risposta: è arrivata per intero e il server l'ha
 * salvata, e il catch-all del backend può scrivere un errore dopo il Complete.
 */
function afterComplete(turn: ChatTurn, event: QaStreamEvent): ChatTurn {
  switch (event.type) {
    case QA_EVENT_TYPES.CONTINUATION_AVAILABLE:
      return { ...turn, continuationToken: qaContinuationTokenOf(event.data) };
    case QA_EVENT_TYPES.FOLLOW_UP:
      return { ...turn, followUps: qaFollowUpsOf(event.data) };
    default:
      return turn;
  }
}

/**
 * Il turno dopo un evento dello stream. Lo stato del server (0), le citazioni (1), le posizioni in linea (28) e ogni
 * tipo non elencato lo lasciano com'è; lo stesso fa ogni evento a turno finito.
 */
export function applyStreamEvent(turn: ChatTurn, event: QaStreamEvent): ChatTurn {
  if (isAnswering(turn)) return whileAnswering(turn, event);
  if (turn.phase === 'finishing') return afterComplete(turn, event);
  return turn;
}

/** Lo stream si è chiuso. Dopo il Complete il turno è finito; prima, vale la regola del testo. */
export function closeStream(turn: ChatTurn): ChatTurn {
  if (turn.phase === 'finishing') return { ...turn, phase: 'done' };
  if (isAnswering(turn)) return endedEarly(turn, null, QA_GENERIC_FAILURE_MESSAGE);
  return turn;
}

/** La frase di una richiesta caduta senza testo di questo turno: il 429, poi «Continua», poi il guasto generico. */
function transportFailureMessage(turn: ChatTurn, error: unknown): string {
  if (error instanceof QaTooManyRequestsError) return QA_TOO_MANY_REQUESTS_MESSAGE;
  if (turn.kind === 'continuation') return QA_CONTINUATION_FAILED_MESSAGE;
  return QA_GENERIC_FAILURE_MESSAGE;
}

/**
 * Il trasporto è caduto: la richiesta non è partita, o lo stream si è rotto. Dopo il Complete il turno è finito,
 * perché si perde solo ciò che lo segue. Un annullamento («Ferma») non passa di qui: lo gestisce chi annulla.
 */
export function failTransport(turn: ChatTurn, error: unknown): ChatTurn {
  if (turn.phase === 'finishing') return { ...turn, phase: 'done' };
  if (isAnswering(turn)) return endedEarly(turn, null, transportFailureMessage(turn, error));
  return turn;
}
