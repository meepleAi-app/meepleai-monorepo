/**
 * «Le tue conversazioni»: i gruppi e la data di una riga (#5367, tappa 3 di #5297, compito D3, D9, D-7).
 *
 * I gruppi sono giorni di calendario nel fuso di chi guarda: Oggi, Ultimi 7 giorni (da ieri a sei giorni fa), Prima.
 * Le date si costruiscono con l'ora locale (`new Date(2026, 11, 14, 15, 0)`), quindi valgono in ogni fuso: la stessa
 * cartella gira anche con `TZ=Asia/Tokyo`. Il 14 dicembre 2026 è un lunedì.
 */

import { describe, expect, it } from 'vitest';

import {
  CONVERSATION_GROUP_LABEL,
  conversationGroupOf,
  conversationWhen,
  groupConversations,
} from '../conversation-groups';

const NOW = new Date(2026, 11, 14, 15, 0);

/** L'istante come lo scrive il server: ISO, in UTC. */
function iso(...parts: [number, number, number, number?, number?]): string {
  const [year, month, day, hour = 12, minute = 0] = parts;
  return new Date(year, month, day, hour, minute).toISOString();
}

describe('conversationGroupOf', () => {
  it('oggi: today', () => {
    expect(conversationGroupOf(iso(2026, 11, 14, 0, 5), NOW)).toBe('today');
  });

  it('ieri: week', () => {
    expect(conversationGroupOf(iso(2026, 11, 13, 23, 59), NOW)).toBe('week');
  });

  it('sei giorni di calendario fa: week', () => {
    expect(conversationGroupOf(iso(2026, 11, 8, 0, 1), NOW)).toBe('week');
  });

  it('sette giorni fa: earlier', () => {
    expect(conversationGroupOf(iso(2026, 11, 7, 23, 59), NOW)).toBe('earlier');
  });

  it('un istante nel futuro (orologi sfasati): today', () => {
    expect(conversationGroupOf(iso(2026, 11, 14, 15, 3), NOW)).toBe('today');
    expect(conversationGroupOf(iso(2026, 11, 15, 9, 0), NOW)).toBe('today');
  });
});

describe('groupConversations', () => {
  it('raggruppa mantenendo l’ordine del server e salta i gruppi vuoti', () => {
    const items = [
      { id: 'a', lastMessageAt: iso(2026, 11, 14, 14, 20) },
      { id: 'b', lastMessageAt: iso(2026, 10, 28) },
      { id: 'c', lastMessageAt: iso(2026, 11, 14, 10, 5) },
      { id: 'd', lastMessageAt: iso(2026, 10, 12) },
    ];

    const groups = groupConversations(items, NOW);

    expect(groups.map(group => [group.id, group.label, group.items.map(item => item.id)])).toEqual([
      ['today', 'Oggi', ['a', 'c']],
      ['earlier', 'Prima', ['b', 'd']],
    ]);
    expect(CONVERSATION_GROUP_LABEL).toEqual({
      today: 'Oggi',
      week: 'Ultimi 7 giorni',
      earlier: 'Prima',
    });
    expect(groupConversations([], NOW)).toEqual([]);
  });
});

describe('conversationWhen', () => {
  it('when: oggi «14:20»; ieri «ieri»; 2–6 giorni il giorno della settimana; poi «21 nov», con l’anno se diverso «28 nov 2025»', () => {
    expect(conversationWhen(iso(2026, 11, 14, 14, 20), NOW)).toBe('14:20');
    expect(conversationWhen(iso(2026, 11, 14, 9, 5), NOW)).toBe('09:05');
    expect(conversationWhen(iso(2026, 11, 13, 23, 59), NOW)).toBe('ieri');
    expect(conversationWhen(iso(2026, 11, 12, 18, 0), NOW)).toBe('sabato');
    expect(conversationWhen(iso(2026, 11, 8, 0, 1), NOW)).toBe('martedì');
    expect(conversationWhen(iso(2026, 11, 7, 23, 59), NOW)).toBe('7 dic');
    expect(conversationWhen(iso(2026, 10, 21), NOW)).toBe('21 nov');
    expect(conversationWhen(iso(2025, 10, 28), NOW)).toBe('28 nov 2025');
  });
});
