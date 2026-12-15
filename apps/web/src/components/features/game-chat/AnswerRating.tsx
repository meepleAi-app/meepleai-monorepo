'use client';

/**
 * #5367 (tappa 3 di #5297, compito C16, D14): «utile» e «non utile» sotto una risposta salvata, poi «Grazie!». Mockup
 * approvato: `admin-mockups/design_files/page-game-chat.html` (`.acts`, state-01 :343).
 *
 * Lo stesso contratto della chat di oggi (`ChatMessageList`): il feedback va al messaggio del thread, e la voce resta
 * premuta solo quando il server l'ha ricevuto. Se fallisce non si dice niente: la valutazione non è essenziale, e si
 * può ritoccare.
 *
 * Vive nella sessione: nessuna lettura la restituisce, quindi riaprendo la conversazione nessuna voce è premuta
 * (decisione dell'utente del 2026-12-14, «Da verificare» 3). Un secondo tocco sulla voce già premuta non rimanda: ogni
 * invio aggiunge una riga, e le righe doppie gonfiano i conteggi admin (#5377).
 *
 * Lo stato non sta nella bolla ma in chi monta l'elenco (`useAnswerRatings`), per id del messaggio, come la mappa di
 * `ChatMessageList`. La bolla di una risposta si rimonta: quando il thread riletto prende il posto del turno (K1), e
 * quando «Continua» prolunga la risposta. Con lo stato nella bolla il pollice si spegneva, un nuovo tocco mandava una
 * seconda riga, e la conferma di un invio in volo andava persa.
 */

import { useCallback, useEffect, useRef, useState, type JSX } from 'react';

import { api } from '@/lib/api';
import { cn } from '@/lib/utils';

export type RatingOutcome = 'helpful' | 'not_helpful';

const CHOICES: readonly {
  readonly outcome: RatingOutcome;
  readonly label: string;
  readonly icon: string;
}[] = [
  { outcome: 'helpful', label: 'Risposta utile', icon: '👍' },
  { outcome: 'not_helpful', label: 'Risposta non utile', icon: '👎' },
];

/** La risposta da valutare: il messaggio salvato nel thread, l'unico che il feedback trova. */
export interface SavedAnswer {
  readonly threadId: string;
  readonly messageId: string;
}

export interface AnswerRatings {
  /** La voce che il server ha confermato per quella risposta, in questa sessione; `null` se nessuna. */
  readonly ratedOf: (messageId: string) => RatingOutcome | null;
  /** Manda la valutazione, se non c'è già un invio per quella risposta e se la voce non è già premuta. */
  readonly rate: (answer: SavedAnswer, outcome: RatingOutcome) => void;
}

/** Le valutazioni della sessione, per id del messaggio. Le tiene chi monta l'elenco, sopra le bolle che si rimontano. */
export function useAnswerRatings(gameId: string): AnswerRatings {
  const [rated, setRated] = useState<ReadonlyMap<string, RatingOutcome>>(() => new Map());
  /** Ciò che il server ha confermato, letto dalle guardie: un tocco che arriva prima del nuovo render lo vede già. */
  const ratedRef = useRef(rated);
  /** Le risposte con un invio in corso: intanto un altro tocco sulla stessa non parte. */
  const sendingRef = useRef(new Set<string>());
  /** La risposta del server può arrivare a elenco smontato (un'altra pagina): lo stato allora non si tocca. */
  const mountedRef = useRef(false);

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  const rate = useCallback(
    (answer: SavedAnswer, outcome: RatingOutcome): void => {
      const { threadId, messageId } = answer;
      const sending = sendingRef.current;
      if (sending.has(messageId) || ratedRef.current.get(messageId) === outcome) return;
      sending.add(messageId);
      void (async () => {
        try {
          await api.knowledgeBase.submitKbFeedback(gameId, {
            chatSessionId: threadId,
            messageId,
            outcome,
          });
          const next = new Map(ratedRef.current).set(messageId, outcome);
          ratedRef.current = next;
          if (mountedRef.current) setRated(next);
        } catch {
          // Niente da dire: la voce non resta premuta, e il tocco si può ripetere.
        } finally {
          sending.delete(messageId);
        }
      })();
    },
    [gameId]
  );

  const ratedOf = useCallback((messageId: string) => rated.get(messageId) ?? null, [rated]);

  return { ratedOf, rate };
}

export interface AnswerRatingProps {
  /** La voce confermata dal server; `null` se nessuna. */
  readonly rated: RatingOutcome | null;
  readonly onRate: (outcome: RatingOutcome) => void;
}

export function AnswerRating({ rated, onRate }: AnswerRatingProps): JSX.Element {
  return (
    <div className="-mb-1.5 -ml-1.5 mt-1 flex items-center gap-0.5">
      {CHOICES.map(({ outcome, label, icon }) => (
        <button
          key={outcome}
          type="button"
          aria-label={label}
          aria-pressed={rated === outcome}
          onClick={() => onRate(outcome)}
          className={cn(
            'inline-flex h-11 w-11 shrink-0 items-center justify-center rounded-full text-[17px]',
            'focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2',
            rated === outcome ? 'bg-muted text-foreground' : 'text-muted-foreground'
          )}
        >
          <span aria-hidden="true">{icon}</span>
        </button>
      ))}
      {/* Una regione che c'è da prima e poi si riempie: «Grazie!» si sente anche dopo il tocco. */}
      <span role="status" className="ml-1 text-sm font-bold text-muted-foreground">
        {rated !== null ? 'Grazie!' : null}
      </span>
    </div>
  );
}
