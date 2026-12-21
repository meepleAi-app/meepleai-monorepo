/**
 * #5315 (tappa 2 di #5297): il giorno breve della pagina del gioco, come nel mockup `page-game-and-who-plays.html`:
 * «oggi», «ieri», poi la data breve («4 dic»), con l'anno se non è quello in corso («4 dic 2025»). Lo scrivono «Le tue
 * domande» (il giorno di una domanda) e il foglio «Chi gioca?» (il giorno dell'ultima partita con un compagno che ha
 * lo stesso nome di un altro).
 *
 * Il giorno è quello del fuso di chi guarda; «oggi» e «ieri» sono giorni di calendario, non 24 ore.
 */

import { differenceInCalendarDays, format, isSameYear, isValid } from 'date-fns';
import { it } from 'date-fns/locale';

/** «oggi», «ieri», «4 dic», «4 dic 2025»; «—» per una data che non si legge. */
export function formatShortDay(iso: string, now: Date = new Date()): string {
  const date = new Date(iso);
  if (!isValid(date)) return '—';
  const days = differenceInCalendarDays(now, date);
  if (days === 0) return 'oggi';
  if (days === 1) return 'ieri';
  return format(date, isSameYear(date, now) ? 'd MMM' : 'd MMM yyyy', { locale: it });
}
