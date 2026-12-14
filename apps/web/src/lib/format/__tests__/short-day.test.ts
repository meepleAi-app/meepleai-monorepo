/**
 * formatShortDay — il giorno breve della pagina del gioco (#5315): «oggi», «ieri», «4 dic», «4 dic 2025». Lo usano «Le
 * tue domande» e il foglio «Chi gioca?», per i compagni con lo stesso nome.
 *
 * Gli istanti sono a mezzogiorno UTC: il giorno è lo stesso in ogni fuso da UTC−11 a UTC+11.
 */

import { describe, expect, it } from 'vitest';

import { formatShortDay } from '../short-day';

const NOW = new Date('2026-12-12T12:00:00Z');

describe('formatShortDay', () => {
  it('«oggi» and «ieri» by calendar day', () => {
    expect(formatShortDay('2026-12-12T12:00:00Z', NOW)).toBe('oggi');
    expect(formatShortDay('2026-12-11T12:00:00Z', NOW)).toBe('ieri');
  });

  it('then the short date, with the year only when it is not the current one', () => {
    expect(formatShortDay('2026-12-10T12:00:00Z', NOW)).toBe('10 dic');
    expect(formatShortDay('2026-01-04T12:00:00Z', NOW)).toBe('4 gen');
    expect(formatShortDay('2025-12-04T12:00:00Z', NOW)).toBe('4 dic 2025');
  });

  it('a date it cannot read is a dash, not «Invalid Date»', () => {
    expect(formatShortDay('non è una data', NOW)).toBe('—');
  });
});
