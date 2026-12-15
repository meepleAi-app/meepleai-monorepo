/**
 * #5367 (C10, D10): le domande suggerite della chat del gioco.
 *
 * Stanno nella chat vuota (mockup state-02, state-09) e sotto «Prova a chiedere» dopo NO_RESULTS (state-08). Sono le
 * stesse per un gioco del catalogo e per uno privato, e non vengono dal server: il manuale non si legge (A-12).
 */

import { describe, expect, it } from 'vitest';

import { noResultsQuestions, startingQuestions } from '../starting-questions';

describe('startingQuestions', () => {
  it('catalogo e privato: tre modelli col nome del gioco, poi due frasi fisse (mockup state-02, state-09)', () => {
    expect(startingQuestions('Porto Ventoso')).toEqual([
      'Come si prepara una partita a Porto Ventoso?',
      'Come si vince a Porto Ventoso?',
      'Quando finisce una partita a Porto Ventoso?',
      'Spiegami un turno in breve',
      'Cosa succede in caso di pareggio?',
    ]);
  });

  it('un titolo con $& entra com’è', () => {
    expect(startingQuestions('A$&B')[0]).toBe('Come si prepara una partita a A$&B?');
  });

  it('un titolo vuoto o di soli spazi diventa «questo gioco»', () => {
    expect(startingQuestions('')[0]).toBe('Come si prepara una partita a questo gioco?');
    expect(startingQuestions('   ')[1]).toBe('Come si vince a questo gioco?');
  });

  it('dopo NO_RESULTS, «Prova a chiedere»: le prime due domande d’avvio (mockup state-08)', () => {
    expect(noResultsQuestions('Porto Ventoso')).toEqual([
      'Come si prepara una partita a Porto Ventoso?',
      'Come si vince a Porto Ventoso?',
    ]);
  });
});
