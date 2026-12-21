import { describe, expect, it } from 'vitest';

import { withoutReplacedLine } from '../continuationReplace';

describe('withoutReplacedLine (#5247)', () => {
  it('drops the unfinished line the bubble ends with', () => {
    expect(
      withoutReplacedLine('Punteggio finale:\n- **10 punti', { replace: '- **10 punti' })
    ).toBe('Punteggio finale:\n');
  });

  it('keeps the whole content when the bubble does not end with the line', () => {
    const shown = 'Ogni giocatore pesca\n\n(Risposta non salvata nel thread.)';
    expect(withoutReplacedLine(shown, { replace: 'Ogni giocatore pesca' })).toBe(shown);
  });

  it.each([null, undefined, {}, { replace: '' }, { replace: 3 }])(
    'keeps the whole content for data without a line to replace (%j)',
    data => {
      expect(withoutReplacedLine('Ogni giocatore pesca', data)).toBe('Ogni giocatore pesca');
    }
  );
});
