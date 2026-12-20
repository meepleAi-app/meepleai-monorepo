/**
 * #5464 (tappa 4 di #5297): il giorno di una partita, come lo scrivono «Ultima partita» della pagina del gioco e il
 * sottotitolo di «Giocati di recente» nella libreria: «mercoledì 2 dicembre», con l'anno solo se non è quello di
 * `now` («mercoledì 15 ottobre 2025»). Una sola fonte, perché le due pagine dicono la stessa cosa.
 *
 * Il giorno è quello del fuso del browser. Minuscolo: chi lo mette a inizio frase lo capitalizza.
 */

import { format, isSameYear } from 'date-fns';
import { it } from 'date-fns/locale';

export function formatPlayedOn(date: Date, now: Date): string {
  return format(date, isSameYear(date, now) ? 'EEEE d MMMM' : 'EEEE d MMMM yyyy', { locale: it });
}
