import { describe, expect, it } from 'vitest';

import { withoutPageMarkers } from '../page-markers';

/**
 * #5408: le forme sono quelle delle risposte vere della chat del gioco (stack locale, modello vero), che il prompt non
 * è bastato a togliere: «[Page 3]» e «[Pagina 11]» a fine frase, due di fila, a fine riga di un elenco. Le altre sono
 * quelle che la revisione ha indicato come probabili: più pagine, altre lingue, il grassetto, un segno su una riga sua.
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

  it('toglie le forme ripetute, con i due punti, in altre lingue e il segnaposto dell’esempio', () => {
    expect(
      withoutPageMarkers(
        'a [Page 3, Page 5] b [pp. 3-5] c [Pages 3 to 5] d [Page: 3] e [Página 3] f [Seite 3] g [Page N].'
      )
    ).toBe('a b c d e f g.');
  });

  it('toglie il grassetto che racchiude il segno, non quello del testo', () => {
    expect(withoutPageMarkers('vince **[Page 3]** e **Nota**[Page 4].')).toBe('vince e **Nota**.');
  });

  it('un segno a inizio riga non lascia lo spazio che lo seguiva', () => {
    expect(withoutPageMarkers('[Page 3] Si parte dal giocatore più giovane.')).toBe(
      'Si parte dal giocatore più giovane.'
    );
  });

  it('una riga con il solo segno se ne va con il suo a capo', () => {
    expect(withoutPageMarkers('Si pescano due carte.\n[Page 3]\n- [Page 4]\n\nPoi si gioca.')).toBe(
      'Si pescano due carte.\n\nPoi si gioca.'
    );
  });

  it('tiene le righe dell’elenco, gli a capo e il Markdown intorno', () => {
    const answer = '- Prima mossa [Page 3].\n- Seconda mossa [Page 4].\n\n**Nota**: fine.\n';

    expect(withoutPageMarkers(answer)).toBe(
      '- Prima mossa.\n- Seconda mossa.\n\n**Nota**: fine.\n'
    );
  });

  it('non tocca le altre parentesi quadre, i collegamenti né la pagina detta nella prosa', () => {
    const text =
      'Vedi [la nota](https://example.org), [Page 3](https://example.org/p3) e il segnalino [Re], la carta [Pagina], ' +
      '[Page 3 del retro] e a pagina 21.\n[Page 3]: https://example.org/p3';

    expect(withoutPageMarkers(text)).toBe(text);
  });

  it('toglie il segno dentro un’altra parentesi quadra, che resta', () => {
    expect(withoutPageMarkers('la nota [vedi [Page 3]] resta')).toBe('la nota [vedi] resta');
  });

  it('toglie anche «[P. 3]» quando non è una pagina: falso positivo accettato', () => {
    expect(withoutPageMarkers('il segnalino [P. 3] va sul tabellone')).toBe(
      'il segnalino va sul tabellone'
    );
  });

  it('lascia un testo senza segni com’è', () => {
    expect(withoutPageMarkers('Al massimo cinque.')).toBe('Al massimo cinque.');
  });

  describe('mentre scrive', () => {
    it('non mostra una parentesi quadra ancora aperta in fondo', () => {
      expect(withoutPageMarkers('Si pescano due carte [Pag', true)).toBe('Si pescano due carte');
      expect(withoutPageMarkers('Si pescano due carte **[', true)).toBe('Si pescano due carte');
    });

    it('la mostra appena si chiude, se non è un segno', () => {
      expect(withoutPageMarkers('Vedi [la nota](https://example.org)', true)).toBe(
        'Vedi [la nota](https://example.org)'
      );
      expect(withoutPageMarkers('il segnalino [Re]', true)).toBe('il segnalino [Re]');
    });

    it('a risposta finita lascia una parentesi aperta com’è', () => {
      expect(withoutPageMarkers('Si pescano due carte [Pag')).toBe('Si pescano due carte [Pag');
    });

    it('una parentesi aperta su una riga prima dell’ultima resta', () => {
      expect(withoutPageMarkers('una [nota\nseconda riga', true)).toBe('una [nota\nseconda riga');
    });
  });
});
