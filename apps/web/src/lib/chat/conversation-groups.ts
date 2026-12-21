/**
 * «Le tue conversazioni»: i gruppi e la data di una riga (#5367, tappa 3 di #5297, compito D3, D9, D-7).
 *
 * Mockup approvato: `admin-mockups/design_files/page-game-chat.html`, state-10-conversations. Le righe arrivano dal
 * server già in ordine, dalla più recente; qui si dividono in Oggi, Ultimi 7 giorni e Prima, e ciascuna dice quando:
 * «14:20» oggi, «ieri», il giorno della settimana fino a sei giorni fa («sabato»), poi la data breve («21 nov», con
 * l'anno se non è quello in corso).
 *
 * Funzioni pure con `now`: i giorni sono giorni di calendario nel fuso di chi guarda, non blocchi di 24 ore. Un istante
 * nel futuro (l'orologio del telefono indietro rispetto al server) vale oggi.
 */

import { differenceInCalendarDays, format, isValid } from 'date-fns';
import { it } from 'date-fns/locale';

import { formatShortDay } from '@/lib/format/short-day';

export type ConversationGroupId = 'today' | 'week' | 'earlier';

export const CONVERSATION_GROUP_LABEL: Record<ConversationGroupId, string> = {
  today: 'Oggi',
  week: 'Ultimi 7 giorni',
  earlier: 'Prima',
};

/** L'ordine dei gruppi nella pagina. */
const GROUP_ORDER: readonly ConversationGroupId[] = ['today', 'week', 'earlier'];

/** Fino a quanti giorni di calendario fa una conversazione sta in «Ultimi 7 giorni»: da ieri a sei giorni fa. */
const WEEK_DAYS = 6;

/** I giorni di calendario fra `iso` e `now`; zero o meno per oggi e per un istante nel futuro. */
function daysAgo(iso: string, now: Date): number {
  return differenceInCalendarDays(now, new Date(iso));
}

/** Il gruppo di una conversazione, dall'istante del suo ultimo messaggio. */
export function conversationGroupOf(iso: string, now: Date): ConversationGroupId {
  const days = daysAgo(iso, now);
  if (days <= 0) return 'today';
  if (days <= WEEK_DAYS) return 'week';
  return 'earlier';
}

/**
 * Le conversazioni divise nei loro gruppi, nell'ordine Oggi, Ultimi 7 giorni, Prima. Dentro un gruppo resta l'ordine
 * del server; un gruppo senza conversazioni non c'è.
 */
export function groupConversations<T extends { lastMessageAt: string }>(
  items: readonly T[],
  now: Date
): Array<{ id: ConversationGroupId; label: string; items: T[] }> {
  const byGroup = new Map<ConversationGroupId, T[]>(GROUP_ORDER.map(id => [id, []]));
  for (const item of items) byGroup.get(conversationGroupOf(item.lastMessageAt, now))?.push(item);
  return GROUP_ORDER.filter(id => (byGroup.get(id)?.length ?? 0) > 0).map(id => ({
    id,
    label: CONVERSATION_GROUP_LABEL[id],
    items: byGroup.get(id) ?? [],
  }));
}

/** Quando, per la riga: «14:20», «ieri», «sabato», «21 nov», «28 nov 2025»; «—» per una data che non si legge. */
export function conversationWhen(iso: string, now: Date): string {
  const date = new Date(iso);
  if (!isValid(date)) return '—';
  const days = daysAgo(iso, now);
  if (days <= 0) return format(date, 'HH:mm');
  if (days === 1) return 'ieri';
  if (days <= WEEK_DAYS) return format(date, 'EEEE', { locale: it });
  return formatShortDay(iso, now);
}
