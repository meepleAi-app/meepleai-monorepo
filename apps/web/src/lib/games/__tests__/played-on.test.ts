/**
 * formatPlayedOn — il giorno di una partita («mercoledì 2 dicembre»), da «Ultima partita» della pagina del gioco e dal
 * sottotitolo di «Giocati di recente» nella libreria (#5464).
 *
 * Le date sono in ora locale, a mezzogiorno: con una stringa ISO il giorno dipenderebbe dal fuso della macchina.
 */

import { describe, expect, it } from 'vitest';

import { formatPlayedOn } from '../played-on';

const NOW = new Date(2026, 11, 20, 12);

describe('formatPlayedOn', () => {
  it("nell'anno corrente: giorno della settimana, giorno e mese, senza l'anno", () => {
    expect(formatPlayedOn(new Date(2026, 11, 2, 12), NOW)).toBe('mercoledì 2 dicembre');
  });

  it("in un altro anno: anche l'anno", () => {
    expect(formatPlayedOn(new Date(2025, 9, 15, 12), NOW)).toBe('mercoledì 15 ottobre 2025');
  });

  it("l'anno è quello di `now`, non quello della macchina", () => {
    expect(formatPlayedOn(new Date(2026, 0, 6, 12), new Date(2027, 0, 10, 12))).toBe(
      'martedì 6 gennaio 2026'
    );
  });

  it('il giorno scritto è quello locale, anche a ridosso della mezzanotte', () => {
    expect(formatPlayedOn(new Date(2026, 11, 2, 23, 59), NOW)).toBe('mercoledì 2 dicembre');
    expect(formatPlayedOn(new Date(2026, 11, 3, 0, 1), NOW)).toBe('giovedì 3 dicembre');
  });
});
