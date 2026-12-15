/**
 * #5367 (C4): la decodifica dei dati degli eventi di `qaStream`.
 *
 * Il filo non è tipato: ogni evento arriva come `unknown`, e finora ogni vista lo leggeva a modo suo, con un cast.
 * Queste funzioni pure sono l'unico posto che lo legge, e davanti a un dato di forma sbagliata danno il valore vuoto
 * invece di lanciare: un evento guasto non deve rompere una risposta già in corso.
 */

import { describe, expect, it } from 'vitest';

import {
  FOLLOW_UPS_MAX,
  qaCompleteOf,
  qaContinuationTokenOf,
  qaErrorOf,
  qaFollowUpsOf,
  qaTokenOf,
} from '../qa-stream-events';

const UUID_A = '3f2b8c1e-5a4d-4e6f-8a9b-0c1d2e3f4a5b';
const UUID_B = '9d8c7b6a-1e2f-4a3b-9c4d-5e6f7a8b9c0d';
const UUID_M = 'b7a6c5d4-3e2f-4b1a-8c9d-0e1f2a3b4c5d';

describe('qaTokenOf', () => {
  it('legge il token da un oggetto, da una stringa, e dà il vuoto per il resto', () => {
    expect(qaTokenOf({ token: 'Sì' })).toBe('Sì');
    expect(qaTokenOf('Sì')).toBe('Sì');
    expect(qaTokenOf(null)).toBe('');
    expect(qaTokenOf(undefined)).toBe('');
    expect(qaTokenOf({ token: 42 })).toBe('');
    expect(qaTokenOf({})).toBe('');
  });
});

describe('qaErrorOf', () => {
  it('legge codice e messaggio dai nomi che manda il backend', () => {
    expect(qaErrorOf({ errorCode: 'NO_RESULTS', errorMessage: 'x' })).toEqual({
      code: 'NO_RESULTS',
      message: 'x',
    });
  });

  it('ricade su `message` quando manca `errorMessage`', () => {
    expect(qaErrorOf({ message: 'y' })).toEqual({ code: null, message: 'y' });
    expect(qaErrorOf({ errorCode: 'C', errorMessage: '', message: 'y' })).toEqual({
      code: 'C',
      message: 'y',
    });
  });

  it('preferisce `errorMessage` a `message` quando ci sono entrambi', () => {
    expect(qaErrorOf({ errorMessage: 'a', message: 'b' }).message).toBe('a');
  });

  it('dà codice e messaggio nulli per un dato che non è un errore', () => {
    expect(qaErrorOf(undefined)).toEqual({ code: null, message: null });
    expect(qaErrorOf(null)).toEqual({ code: null, message: null });
    expect(qaErrorOf('boom')).toEqual({ code: null, message: null });
    expect(qaErrorOf({ errorCode: 7, errorMessage: false })).toEqual({ code: null, message: null });
  });
});

describe('qaFollowUpsOf', () => {
  it('toglie spazi, vuoti e doppioni senza badare alle maiuscole, e tiene i primi tre', () => {
    expect(FOLLOW_UPS_MAX).toBe(3);
    expect(qaFollowUpsOf({ questions: [' A ', 'a', '', 'B', 'C', 'D'] })).toEqual(['A', 'B', 'C']);
  });

  it('il tetto conta dopo la pulizia, non prima', () => {
    expect(qaFollowUpsOf({ questions: ['', '  ', 'A', 'A', 'a', 'B'] })).toEqual(['A', 'B']);
  });

  it('salta ciò che non è una stringa', () => {
    expect(qaFollowUpsOf({ questions: [1, null, 'A', { q: 'B' }] })).toEqual(['A']);
  });

  it('dà nessuna domanda se `questions` non è una lista, o il dato non è un oggetto', () => {
    expect(qaFollowUpsOf({ questions: 'x' })).toEqual([]);
    expect(qaFollowUpsOf({})).toEqual([]);
    expect(qaFollowUpsOf(null)).toEqual([]);
    expect(qaFollowUpsOf(undefined)).toEqual([]);
  });
});

describe('qaContinuationTokenOf', () => {
  it('dà il gettone, e nulla se manca o è vuoto', () => {
    expect(qaContinuationTokenOf({ continuationToken: 'tok', reason: 'length' })).toBe('tok');
    expect(qaContinuationTokenOf({ continuationToken: '' })).toBeNull();
    expect(qaContinuationTokenOf({ continuationToken: 5 })).toBeNull();
    expect(qaContinuationTokenOf({})).toBeNull();
    expect(qaContinuationTokenOf(null)).toBeNull();
  });
});

describe('qaCompleteOf', () => {
  it("tiene solo i riferimenti che puntano a un PDF, e l'id del messaggio salvato", () => {
    expect(
      qaCompleteOf({
        answerMessageId: UUID_M,
        references: [
          { pdfId: UUID_A, page: 9 },
          { pdfId: 'vec-1', page: 3 },
        ],
      })
    ).toEqual({ answerMessageId: UUID_M, references: [{ pdfId: UUID_A, page: 9 }] });
  });

  it("conserva l'ordine, e un riferimento senza pagina nota (page: null)", () => {
    expect(
      qaCompleteOf({
        references: [
          { pdfId: UUID_B, page: null },
          { pdfId: UUID_A, page: 2 },
        ],
      }).references
    ).toEqual([
      { pdfId: UUID_B, page: null },
      { pdfId: UUID_A, page: 2 },
    ]);
  });

  it('scarta la pagina che non è un intero positivo', () => {
    expect(
      qaCompleteOf({
        references: [
          { pdfId: UUID_A, page: 0 },
          { pdfId: UUID_A, page: 1.5 },
          { pdfId: UUID_A, page: '4' },
        ],
      }).references
    ).toEqual([]);
  });

  it('un Complete senza i due campi non ha messaggio né riferimenti', () => {
    expect(qaCompleteOf({})).toEqual({ answerMessageId: null, references: [] });
    expect(qaCompleteOf(null)).toEqual({ answerMessageId: null, references: [] });
    expect(qaCompleteOf({ answerMessageId: '', references: 'x' })).toEqual({
      answerMessageId: null,
      references: [],
    });
  });
});
