/**
 * #5464 (tappa 4 di #5297): le stringhe della barra della partita in corso, «In corso da 45 min · 3 giocatori» e «In
 * pausa da 2 ore» (mockup `page-library-home-and-nav.html`, state-03-live-bar).
 */

import type { InProgressLiveSession } from '@/lib/api/schemas/in-progress-live-session.schemas';

const MINUTE_MS = 60_000;
const MINUTES_PER_HOUR = 60;

/**
 * Un tempo trascorso in minuti interi, per difetto: «meno di un minuto», «45 min», «1 ora», «2 ore», «1 h 10 min». Un
 * valore negativo (l'orologio del telefono indietro rispetto a quello del server) o che non è un numero non è un
 * tempo: «meno di un minuto», non «-3 min».
 */
export function formatElapsed(ms: number): string {
  if (!Number.isFinite(ms)) return 'meno di un minuto';
  const minutes = Math.floor(ms / MINUTE_MS);
  if (minutes < 1) return 'meno di un minuto';
  if (minutes < MINUTES_PER_HOUR) return `${minutes} min`;

  const hours = Math.floor(minutes / MINUTES_PER_HOUR);
  const rest = minutes % MINUTES_PER_HOUR;
  if (rest === 0) return hours === 1 ? '1 ora' : `${hours} ore`;
  return `${hours} h ${rest} min`;
}

/**
 * «In corso da …» conta dall'inizio; «In pausa da …» dall'ora della pausa, e se il server non la manda (una pausa che
 * non l'ha registrata) dall'inizio.
 */
export function liveSessionBarLabel(session: InProgressLiveSession, now: Date): string {
  if (session.status === 'Paused') {
    const since = Date.parse(session.pausedAt ?? session.startedAt);
    return `In pausa da ${formatElapsed(now.getTime() - since)}`;
  }
  return `In corso da ${formatElapsed(now.getTime() - Date.parse(session.startedAt))}`;
}

/** «1 giocatore», «3 giocatori». */
export function playersLabel(count: number): string {
  return count === 1 ? '1 giocatore' : `${count} giocatori`;
}
