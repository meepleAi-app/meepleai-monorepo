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
 */

import { useEffect, useRef, useState, type JSX } from 'react';

import { api } from '@/lib/api';
import { cn } from '@/lib/utils';

type RatingOutcome = 'helpful' | 'not_helpful';

const CHOICES: readonly {
  readonly outcome: RatingOutcome;
  readonly label: string;
  readonly icon: string;
}[] = [
  { outcome: 'helpful', label: 'Risposta utile', icon: '👍' },
  { outcome: 'not_helpful', label: 'Risposta non utile', icon: '👎' },
];

export interface AnswerRatingProps {
  /** Il gioco, del catalogo o privato. */
  readonly gameId: string;
  readonly threadId: string;
  /** L'id della risposta salvata nel thread. */
  readonly messageId: string;
}

export function AnswerRating({ gameId, threadId, messageId }: AnswerRatingProps): JSX.Element {
  const [rated, setRated] = useState<RatingOutcome | null>(null);
  /** Un invio in corso: intanto un altro tocco non parte. */
  const sendingRef = useRef(false);
  /** La risposta del server può arrivare a bolla smontata (un'altra conversazione): lo stato allora non si tocca. */
  const mountedRef = useRef(false);

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  const rate = async (outcome: RatingOutcome): Promise<void> => {
    if (sendingRef.current || rated === outcome) return;
    sendingRef.current = true;
    try {
      await api.knowledgeBase.submitKbFeedback(gameId, {
        chatSessionId: threadId,
        messageId,
        outcome,
      });
      if (mountedRef.current) setRated(outcome);
    } catch {
      // Niente da dire: la voce non resta premuta, e il tocco si può ripetere.
    } finally {
      sendingRef.current = false;
    }
  };

  return (
    <div className="-mb-1.5 -ml-1.5 mt-1 flex items-center gap-0.5">
      {CHOICES.map(({ outcome, label, icon }) => (
        <button
          key={outcome}
          type="button"
          aria-label={label}
          aria-pressed={rated === outcome}
          onClick={() => void rate(outcome)}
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
