import { describe, expect, it } from 'vitest';

import { withoutPageMarkers } from '../page-markers';

/**
 * #5408: le forme sono quelle delle risposte vere della chat del gioco (stack locale, modello vero), che il prompt non
 * è bastato a togliere: «[Page 3]» e «[Pagina 11]» a fine frase, due di fila, a fine riga di un elenco.
 */
describe('withoutPageMarkers', () => {
  it('toglie il segno in inglese a fine frase, con lo spazio che lo precede', () => {
    expect(withoutPageMarkers('con due anche l’Alleanza [Page 3].')).toBe(
      'con due anche l’Alleanza.'
    );
  });

  it('toglie il segno in italiano', () => {
    expect(withoutPageMarkers('si scarta fino a cinque carte [Pagina 11].')).toBe(
      'si scarta fino a cinque carte.'
    );
  });

  it('toglie due segni di fila', () => {
    expect(withoutPageMarkers('vince subito [Page 1][Page 10].')).toBe('vince subito.');
  });

  it('toglie le forme con più pagine, abbreviate o senza pagina', () => {
    expect(
      withoutPageMarkers(
        'a [Page 3, 5] b [Pagine 11-12] c [Pag. 4] d [p. 7] e [pages 2 and 3] f [Page unknown] g [Pagina 3 e 4].'
      )
    ).toBe('a b c d e f g.');
  });

  it('tiene le righe dell’elenco e il Markdown intorno', () => {
    const answer = '- Prima mossa [Page 3].\n- Seconda mossa [Page 4].\n\n**Nota**: fine.';

    expect(withoutPageMarkers(answer)).toBe('- Prima mossa.\n- Seconda mossa.\n\n**Nota**: fine.');
  });

  it('non tocca le altre parentesi quadre né i collegamenti', () => {
    const text =
      'Vedi [la nota](https://example.org) e il segnalino [Re], la carta [Pagina] e [Page 3 del retro].';

    expect(withoutPageMarkers(text)).toBe(text);
  });

  it('lascia un testo senza segni com’è', () => {
    expect(withoutPageMarkers('Al massimo cinque.')).toBe('Al massimo cinque.');
  });
});
