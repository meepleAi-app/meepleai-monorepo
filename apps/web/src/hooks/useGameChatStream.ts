/**
 * useGameChatStream — lo stream della chat del gioco (#5367, tappa 3 di #5297, compito C12; D4, D6, D14, D15).
 *
 * Un invio fa una domanda sul gioco. Su una conversazione nuova, il primo invio crea il thread col gioco e lo stile
 * (D4), poi chiede con quel `chatId`. Domanda, risposta e riferimenti li salva il server (D1): il client non scrive
 * niente nel thread. A stream chiuso il thread si rilegge, e il turno se ne va quando il thread riletto contiene la
 * risposta salvata, cioè l'`answerMessageId` del Complete (K1). Se non la contiene, o la rilettura fallisce, il turno
 * resta, finito.
 *
 * «Ferma» (D6) annulla la richiesta finché la risposta è in corso. Il turno sparisce e la domanda torna a chi la deve
 * rimettere nel campo. Il server, annullato, non salva, quindi non si rilegge niente. Dopo il Complete non c'è più
 * niente da fermare: resta da leggere ciò che lo segue (il gettone e i follow-up).
 *
 * «Continua» c'è solo per una risposta salvata con un gettone (C-11), e prolunga quella risposta nel thread.
 *
 * La quota esaurita spegne gli invii fino all'ora in cui riparte (D15). Un rifiuto che cambia l'accesso alle regole lo
 * dice a chi ospita la chat, che le rilegge.
 *
 * Il thread della chat è `thread`, se c'è. Altrimenti è quello creato dal primo invio, finché `reset` non apre una
 * conversazione nuova. Il turno è della conversazione aperta: chi ospita la chat chiama `reset` quando ne cambia.
 */

import { useEffect, useRef, useState } from 'react';

import {
  CONTINUATION_INVALID,
  isAccessChangedCode,
  isQaRequestCancelled,
} from '@/components/chat-unified/qaStreamErrors';
import {
  applyStreamEvent,
  closeStream,
  continuationTurn,
  failTransport,
  isAnswering,
  questionTurn,
  type ChatTurn,
} from '@/components/features/game-chat/game-chat-turn';
import { visibleMessages } from '@/components/features/game-chat/thread-view';
import { api } from '@/lib/api';
import { qaStream, type QaStreamRequest } from '@/lib/api/clients/chatClient';
import type { ChatThreadDto } from '@/lib/api/schemas/chat.schemas';
import type { AnswerIntent } from '@/lib/chat/answer-intent';
import { quotaResetsAt } from '@/lib/tier-limit';

export interface UseGameChatStreamOptions {
  /** Il gioco, del catalogo o privato: per un privato è il suo id. */
  readonly gameId: string;
  /** Il thread aperto; `null` per una conversazione nuova, che nasce al primo invio. */
  readonly thread: ChatThreadDto | null;
  /** Lo stile di una conversazione nuova: va nella creazione del thread, mai nella domanda. */
  readonly intent: AnswerIntent;
  readonly onThreadCreated: (thread: ChatThreadDto) => void;
  /** Rilegge il thread dal server; `null`, o un rifiuto, se non ci riesce. */
  readonly reloadThread: (threadId: string) => Promise<ChatThreadDto | null>;
  /** Un rifiuto dice che l'accesso alle regole è cambiato: vanno rilette. */
  readonly onAccessChanged: () => void;
}

/** La risposta salvata che «Continua» prolunga, col gettone che il server ha dato per farlo. */
export interface ContinuableAnswer {
  readonly messageId: string;
  readonly token: string;
}

export interface UseGameChatStreamResult {
  /** La domanda, o il «Continua», in corso o appena finita; `null` quando non c'è, o il thread la contiene già. */
  readonly turn: ChatTurn | null;
  /** Le domande di approfondimento dell'ultima risposta. Non si salvano: un `reset` le toglie. */
  readonly followUps: readonly string[];
  readonly continuable: ContinuableAnswer | null;
  /** Fino a quando la quota spegne gli invii; `null` se non li spegne. */
  readonly quotaUntil: Date | null;
  /** Dall'invio alla fine della rilettura del thread. */
  readonly busy: boolean;
  readonly send: (question: string) => void;
  /** «Ferma»: la domanda fermata, da rimettere nel campo; `null` se non c'era niente da fermare, o per «Continua». */
  readonly stop: () => string | null;
  readonly continueAnswer: () => void;
  /** Rifà la domanda del turno. */
  readonly retry: () => void;
  /** Una conversazione nuova: annulla la richiesta in corso, toglie turno, seguito e «Continua». La quota resta. */
  readonly reset: () => void;
}

/** «Continua» per la risposta del turno: solo se il server l'ha salvata e ha dato un gettone (C-11). */
function continuableOf(turn: ChatTurn): ContinuableAnswer | null {
  return turn.answerMessageId !== null && turn.continuationToken !== null
    ? { messageId: turn.answerMessageId, token: turn.continuationToken }
    : null;
}

/**
 * Una continuazione finita senza testo nuovo, e non per il gettone rifiutato, non ha speso il gettone: «Continua»
 * resta. Così vale per un guasto del trasporto prima del primo token, e per il gateway che rifiuta prima del primo
 * token, che rende il gettone (#4389). Ogni altro rifiuto del server lo lascia speso: il prossimo «Continua» riceve
 * CONTINUATION_INVALID, che lo toglie.
 */
function keepsContinuable(turn: ChatTurn): boolean {
  return (
    turn.kind === 'continuation' &&
    turn.phase === 'failed' &&
    turn.errorCode !== CONTINUATION_INVALID
  );
}

/** La risposta `messageId` com'è a schermo: il turno, se c'è ancora, altrimenti il messaggio salvato nel thread. */
function shownAnswer(
  messageId: string,
  turn: ChatTurn | null,
  thread: ChatThreadDto | null
): string {
  if (turn?.answerMessageId === messageId) return turn.answer;
  return (
    visibleMessages(thread).find(message => message.backendMessageId === messageId)?.content ?? ''
  );
}

export function useGameChatStream(options: UseGameChatStreamOptions): UseGameChatStreamResult {
  const [turn, setTurn] = useState<ChatTurn | null>(null);
  const [followUps, setFollowUps] = useState<readonly string[]>([]);
  const [continuable, setContinuable] = useState<ContinuableAnswer | null>(null);
  const [quotaUntil, setQuotaUntil] = useState<Date | null>(null);
  const [busy, setBusy] = useState(false);

  // Le azioni leggono da qui, non dal render: due tocchi ravvicinati vedono già il primo.
  const optionsRef = useRef(options);
  optionsRef.current = options;
  const turnRef = useRef<ChatTurn | null>(null);
  const continuableRef = useRef<ContinuableAnswer | null>(null);
  const quotaUntilRef = useRef<Date | null>(null);
  /** La richiesta in corso, dall'invio alla fine della rilettura del thread. Ogni richiesta ha il suo controller. */
  const activeRef = useRef<AbortController | null>(null);
  /** Il thread creato dal primo invio, finché `reset` non apre una conversazione nuova. */
  const createdThreadIdRef = useRef<string | null>(null);

  // Le azioni nascono una volta e restano le stesse finché il componente vive: leggono solo ref e setter. Un `useMemo`
  // potrebbe ricalcolarle, e allora lo smontaggio qui sotto annullerebbe una richiesta ancora in corso.
  const [actions] = useState(() => {
    const showTurn = (next: ChatTurn | null): void => {
      turnRef.current = next;
      setTurn(next);
    };

    const offerContinuation = (next: ContinuableAnswer | null): void => {
      continuableRef.current = next;
      setContinuable(next);
    };

    const threadId = (): string | null =>
      optionsRef.current.thread?.id ?? createdThreadIdRef.current;

    const begin = (start: ChatTurn): AbortController => {
      const controller = new AbortController();
      activeRef.current = controller;
      setBusy(true);
      showTurn(start);
      return controller;
    };

    /** La richiesta `controller` è finita: la chat non è più occupata, se nessuno l'ha già annullata. */
    const finish = (controller: AbortController): void => {
      if (activeRef.current !== controller) return;
      activeRef.current = null;
      setBusy(false);
    };

    /** Annulla la richiesta in corso, se c'è. Lo stato lo sistema chi annulla: la richiesta annullata non lo tocca. */
    const cancel = (): void => {
      activeRef.current?.abort();
      activeRef.current = null;
      setBusy(false);
    };

    /** Ciò che un evento cambia fuori dal turno: la quota spegne gli invii, un rifiuto d'accesso fa rileggere le regole. */
    const notice = (before: ChatTurn, after: ChatTurn): void => {
      if (after.phase === 'quota' && before.phase !== 'quota' && after.tierLimit !== null) {
        const until = quotaResetsAt(after.tierLimit);
        quotaUntilRef.current = until;
        setQuotaUntil(until);
      }
      if (after.errorCode !== before.errorCode && isAccessChangedCode(after.errorCode)) {
        optionsRef.current.onAccessChanged();
      }
    };

    /**
     * Legge lo stream fino in fondo e dà il turno finito. `null` se la richiesta è stata annullata: lo stato l'ha già
     * sistemato chi l'ha annullata, e l'eccezione dello stream annullato non lo tocca.
     */
    const readStream = async (
      controller: AbortController,
      start: ChatTurn,
      request: QaStreamRequest
    ): Promise<ChatTurn | null> => {
      let current = start;
      try {
        for await (const event of qaStream(request, controller.signal)) {
          const next = applyStreamEvent(current, event);
          if (next === current) continue;
          notice(current, next);
          current = next;
          showTurn(current);
        }
        current = closeStream(current);
      } catch (error) {
        if (isQaRequestCancelled(error, controller.signal)) return null;
        current = failTransport(current, error);
      }
      if (controller.signal.aborted) return null;
      showTurn(current);
      return current;
    };

    /** A stream chiuso: rilegge il thread, e toglie il turno se il thread contiene la risposta salvata (K1). */
    const reloadAfter = async (
      controller: AbortController,
      chatId: string,
      finished: ChatTurn
    ): Promise<void> => {
      let reloaded: ChatThreadDto | null = null;
      try {
        reloaded = await optionsRef.current.reloadThread(chatId);
      } catch {
        // Una rilettura fallita non toglie niente: il turno resta, finito.
      }
      if (controller.signal.aborted) return;
      const savedId = finished.answerMessageId;
      if (
        savedId !== null &&
        visibleMessages(reloaded).some(message => message.backendMessageId === savedId)
      ) {
        showTurn(null);
      }
      finish(controller);
    };

    const ask = async (controller: AbortController, start: ChatTurn): Promise<void> => {
      const { gameId, intent } = optionsRef.current;
      let chatId = threadId();
      if (chatId === null) {
        let created: ChatThreadDto;
        try {
          // Lo stile va nella creazione; `title` no, se no l'elenco tratterebbe il thread come rinominato.
          created = await api.chat.createThread({ gameId, agentType: intent });
        } catch (error) {
          if (controller.signal.aborted) return;
          showTurn(failTransport(start, error));
          finish(controller);
          return;
        }
        if (controller.signal.aborted) return;
        createdThreadIdRef.current = created.id;
        optionsRef.current.onThreadCreated(created);
        chatId = created.id;
      }

      // `responseStyle` non si manda: il server legge lo stile dal thread (C-2).
      const finished = await readStream(controller, start, {
        gameId,
        query: start.question,
        chatId,
      });
      if (finished === null) return;
      setFollowUps(finished.followUps);
      offerContinuation(continuableOf(finished));
      await reloadAfter(controller, chatId, finished);
    };

    const extend = async (
      controller: AbortController,
      start: ChatTurn,
      target: ContinuableAnswer,
      chatId: string
    ): Promise<void> => {
      // Il messaggio da prolungare lo nomina il gettone, lato server; il thread porta lo stile e la cronologia.
      const finished = await readStream(controller, start, {
        gameId: optionsRef.current.gameId,
        query: '',
        chatId,
        continuationToken: target.token,
      });
      if (finished === null) return;
      // Una continuazione non porta follow-up: restano quelli della domanda.
      if (!keepsContinuable(finished)) offerContinuation(continuableOf(finished));
      await reloadAfter(controller, chatId, finished);
    };

    const send = (question: string): void => {
      if (activeRef.current !== null || quotaUntilRef.current !== null) return;
      const start = questionTurn(question);
      const controller = begin(start);
      // Seguito e «Continua» sono dell'ultima risposta, e questa domanda ne porta una nuova.
      setFollowUps([]);
      offerContinuation(null);
      void ask(controller, start);
    };

    const continueAnswer = (): void => {
      const target = continuableRef.current;
      const chatId = threadId();
      if (activeRef.current !== null || target === null || chatId === null) return;
      const start = continuationTurn(
        target.messageId,
        shownAnswer(target.messageId, turnRef.current, optionsRef.current.thread)
      );
      void extend(begin(start), start, target, chatId);
    };

    const stop = (): string | null => {
      const current = turnRef.current;
      if (current === null || !isAnswering(current)) return null;
      cancel();
      showTurn(null);
      if (current.kind === 'continuation') {
        // A schermo torna la risposta salvata. Il server ha già speso il gettone: «Continua» non c'è più.
        offerContinuation(null);
        return null;
      }
      return current.question;
    };

    const retry = (): void => {
      const current = turnRef.current;
      if (current?.kind === 'question') send(current.question);
    };

    const reset = (): void => {
      cancel();
      createdThreadIdRef.current = null;
      showTurn(null);
      setFollowUps([]);
      offerContinuation(null);
    };

    /** Lo smontaggio: la richiesta in corso si annulla, e lo stato di un componente smontato non conta più. */
    const abandon = (): void => {
      activeRef.current?.abort();
    };

    return { send, stop, continueAnswer, retry, reset, abandon };
  });

  const { abandon } = actions;
  useEffect(() => abandon, [abandon]);

  // La quota riaccende gli invii all'ora in cui riparte.
  useEffect(() => {
    if (quotaUntil === null) return;
    const timer = setTimeout(() => {
      quotaUntilRef.current = null;
      setQuotaUntil(null);
    }, quotaUntil.getTime() - Date.now());
    return () => clearTimeout(timer);
  }, [quotaUntil]);

  return {
    turn,
    followUps,
    continuable,
    quotaUntil,
    busy,
    send: actions.send,
    stop: actions.stop,
    continueAnswer: actions.continueAnswer,
    retry: actions.retry,
    reset: actions.reset,
  };
}
