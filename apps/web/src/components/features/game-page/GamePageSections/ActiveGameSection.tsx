/**
 * #5315 (tappa 2 di #5297): «Partita in corso» della pagina del gioco (mockup `page-game-and-who-plays.html`,
 * state-01-default). C'è solo se l'utente ha una partita non completata su questo gioco
 * (`GamePlaySummaryDto.active`); «Riprendi» porta alla sua pagina live.
 *
 * Mentre la lettura non è arrivata, o se è fallita, la sezione non c'è: una partita in corso che non si sa se esista
 * non si annuncia. «Strumenti» dice da sé quando la lettura è fallita.
 */

import { useId, type JSX } from 'react';

import Link from 'next/link';

import type { GamePlayActiveSessionDto } from '@/lib/api/schemas/live-sessions.schemas';
import { formatRelativeTime } from '@/lib/utils/timeUtils';

export interface ActiveGameSectionProps {
  /** La partita non completata più recente; null o assente: nessuna sezione. */
  readonly active: GamePlayActiveSessionDto | null | undefined;
}

function playersLabel(count: number): string {
  return count === 1 ? '1 giocatore' : `${count} giocatori`;
}

/** «Iniziata 25 minuti fa», «In pausa», «Non ancora iniziata». */
function stateLabel(active: GamePlayActiveSessionDto): string {
  if (active.status === 'Paused') return 'In pausa';
  if (active.startedAt) return `Iniziata ${formatRelativeTime(new Date(active.startedAt))}`;
  return 'Non ancora iniziata';
}

export function ActiveGameSection({ active }: ActiveGameSectionProps): JSX.Element | null {
  const headingId = useId();
  if (!active) return null;

  return (
    <section
      aria-labelledby={headingId}
      className="flex items-center gap-2 rounded-lg border border-entity-session/45 bg-entity-session/7 p-3 text-sm text-card-foreground"
    >
      <span
        aria-hidden="true"
        className="h-2 w-2 shrink-0 rounded-full bg-destructive ring-[3px] ring-destructive/20"
      />
      <div className="min-w-0 flex-1">
        <h2 id={headingId} className="font-extrabold text-foreground">
          Partita in corso
        </h2>
        <p className="text-muted-foreground">
          {`${stateLabel(active)} · ${playersLabel(active.playerCount)}`}
        </p>
      </div>
      <Link
        href={`/sessions/${active.id}/live`}
        className="inline-flex shrink-0 items-center gap-1 whitespace-nowrap rounded-full bg-tint-cta px-3 py-1.5 text-xs font-extrabold text-tint-cta-fg focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2"
      >
        <span aria-hidden="true">▶</span> Riprendi
      </Link>
    </section>
  );
}
