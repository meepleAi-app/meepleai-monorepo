/**
 * #5464 (tappa 4 di #5297): le stringhe della barra della partita in corso («In corso da 45 min · 3 giocatori»).
 * Il tempo si conta in minuti interi, per difetto: «da 59 secondi» non è un tempo che una barra debba dire.
 */

import { describe, expect, it } from 'vitest';

import type { InProgressLiveSession } from '@/lib/api/schemas/in-progress-live-session.schemas';

import { formatElapsed, liveSessionBarLabel, playersLabel } from '../live-session-bar-label';

const MIN = 60_000;

describe('formatElapsed', () => {
  it.each([
    [0, 'meno di un minuto'],
    [-5, 'meno di un minuto'],
    [3, '3 min'],
    [45, '45 min'],
    [60, '1 ora'],
    [70, '1 h 10 min'],
    [120, '2 ore'],
    [125, '2 h 5 min'],
  ])('%i minuti → «%s»', (minutes, expected) => {
    expect(formatElapsed(minutes * MIN)).toBe(expected);
  });

  it('un valore negativo, per orologi sfasati, non è un tempo', () => {
    expect(formatElapsed(-5 * MIN)).toBe('meno di un minuto');
  });

  it.each([NaN, Infinity, -Infinity])(
    '%s non è un tempo: «meno di un minuto», mai «NaN h NaN min»',
    ms => {
      expect(formatElapsed(ms)).toBe('meno di un minuto');
    }
  );

  it('conta i minuti interi, per difetto', () => {
    expect(formatElapsed(59_999)).toBe('meno di un minuto');
    expect(formatElapsed(MIN)).toBe('1 min');
    expect(formatElapsed(2 * MIN + 59_999)).toBe('2 min');
    expect(formatElapsed(119 * MIN + 59_999)).toBe('1 h 59 min');
  });
});

describe('playersLabel', () => {
  it('al singolare per uno', () => {
    expect(playersLabel(1)).toBe('1 giocatore');
  });

  it('al plurale per gli altri', () => {
    expect(playersLabel(3)).toBe('3 giocatori');
    expect(playersLabel(0)).toBe('0 giocatori');
  });
});

describe('liveSessionBarLabel', () => {
  const NOW = new Date('2026-12-20T20:00:00.000Z');
  const minutesAgo = (minutes: number): string =>
    new Date(NOW.getTime() - minutes * MIN).toISOString();

  function session(overrides: Partial<InProgressLiveSession>): InProgressLiveSession {
    return {
      id: 's1',
      status: 'InProgress',
      startedAt: minutesAgo(45),
      pausedAt: null,
      playerCount: 3,
      game: { id: 'g1', isPrivate: false, title: 'Wingspan', tint: 'Bosco', coverUrl: null },
      ...overrides,
    };
  }

  it("in corso: conta dall'inizio", () => {
    expect(liveSessionBarLabel(session({}), NOW)).toBe('In corso da 45 min');
  });

  it("in pausa: conta dall'ora della pausa", () => {
    const paused = session({
      status: 'Paused',
      startedAt: minutesAgo(300),
      pausedAt: minutesAgo(120),
    });
    expect(liveSessionBarLabel(paused, NOW)).toBe('In pausa da 2 ore');
  });

  it("in pausa senza l'ora della pausa: il conto parte dall'inizio", () => {
    const paused = session({ status: 'Paused', startedAt: minutesAgo(70), pausedAt: null });
    expect(liveSessionBarLabel(paused, NOW)).toBe('In pausa da 1 h 10 min');
  });

  it("un'ora d'inizio nel futuro, per orologi sfasati, non dà un tempo negativo", () => {
    const skewed = session({ startedAt: new Date(NOW.getTime() + 5 * MIN).toISOString() });
    expect(liveSessionBarLabel(skewed, NOW)).toBe('In corso da meno di un minuto');
  });

  // Lo schema accetta `startedAt`/`pausedAt` come stringhe qualunque: una data illeggibile fa `Date.parse` → NaN, e la
  // barra dice «meno di un minuto» invece di «NaN h NaN min» (il guasto è del server: non c'è un tempo da inventare).
  it("una data d'inizio illeggibile dà «meno di un minuto», non «NaN»", () => {
    const label = liveSessionBarLabel(session({ startedAt: 'non-una-data' }), NOW);

    expect(label).toBe('In corso da meno di un minuto');
    expect(label).not.toMatch(/NaN/);
  });

  it('una data di pausa illeggibile dà «meno di un minuto», non «NaN»', () => {
    const label = liveSessionBarLabel(session({ status: 'Paused', pausedAt: 'non-una-data' }), NOW);

    expect(label).toBe('In pausa da meno di un minuto');
    expect(label).not.toMatch(/NaN/);
  });
});
