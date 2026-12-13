/**
 * decodeHtmlEntities — #5315: le descrizioni del catalogo arrivano dall'import BGG con le entità HTML ancora scritte
 * (`Alliance&rsquo;s`, `&mdash;`). La pagina mostra testo: le entità si decodificano, una volta sola, e un tag resta
 * testo (React lo scrive com'è, niente `dangerouslySetInnerHTML`).
 */

import { describe, expect, it } from 'vitest';

import { decodeHtmlEntities } from '../html-entities';

describe('decodeHtmlEntities', () => {
  it('decodifica le entità con nome della descrizione di Root', () => {
    expect(
      decodeHtmlEntities('sympathize with the Alliance&rsquo;s hopes &mdash; and dreams')
    ).toBe('sympathize with the Alliance’s hopes — and dreams');
  });

  it('decodifica la punteggiatura tipografica che arriva dal catalogo', () => {
    expect(decodeHtmlEntities('&ldquo;Root&rdquo; &ndash; &lsquo;a&rsquo; &bull; &hellip;')).toBe(
      '“Root” – ‘a’ • …'
    );
  });

  it('decodifica le lettere accentate e i simboli di Latin-1, distinguendo maiuscole e minuscole', () => {
    expect(
      decodeHtmlEntities(
        'caf&eacute; &Eacute;cole &uuml;ber &auml; &ouml; &ucirc; &ocirc; &aacute;'
      )
    ).toBe('café École über ä ö û ô á');
    expect(decodeHtmlEntities('&frac12; &pound;5 2&times;3 &copy; &deg;')).toBe('½ £5 2×3 © °');
    // The two ends of the range and one in the middle: the names line up with their characters.
    expect(decodeHtmlEntities('&iexcl; &divide; &yuml;')).toBe('¡ ÷ ÿ');
  });

  it('decodifica lo spazio indivisibile', () => {
    expect(decodeHtmlEntities('a&nbsp;b')).toBe(`a${String.fromCodePoint(0xa0)}b`);
  });

  it('decodifica le entità numeriche decimali', () => {
    expect(decodeHtmlEntities('Alliance&#8217;s &#39;x&#39; &#8212;')).toBe("Alliance’s 'x' —");
  });

  it('decodifica le entità numeriche esadecimali, con la x minuscola o maiuscola', () => {
    expect(decodeHtmlEntities('&#x2014; &#X27;a&#x27; &#x1F3B2;')).toBe("— 'a' 🎲");
  });

  it('decodifica una volta sola: &amp;amp; diventa &amp;, &amp;rsquo; diventa &rsquo;', () => {
    expect(decodeHtmlEntities('Tom &amp;amp; Jerry')).toBe('Tom &amp; Jerry');
    expect(decodeHtmlEntities('&amp;rsquo; &amp;#39;')).toBe('&rsquo; &#39;');
  });

  it('un tag resta testo: &lt; e &gt; diventano i caratteri, non un elemento', () => {
    expect(decodeHtmlEntities('&lt;b&gt;bold&lt;/b&gt; &quot;q&quot; &apos;a&apos;')).toBe(
      '<b>bold</b> "q" \'a\''
    );
    expect(decodeHtmlEntities('<i>già un tag</i>')).toBe('<i>già un tag</i>');
  });

  it('lascia com’è ciò che non è un’entità nota', () => {
    expect(decodeHtmlEntities('AT&T & co. &foo; &rsquo &#;')).toBe('AT&T & co. &foo; &rsquo &#;');
    // A name of an object property is not an entity.
    expect(decodeHtmlEntities('&constructor; &toString; &hasOwnProperty;')).toBe(
      '&constructor; &toString; &hasOwnProperty;'
    );
  });

  it('lascia com’è un’entità numerica che non è un carattere', () => {
    expect(decodeHtmlEntities('&#0; &#xD800; &#x110000; &#99999999999;')).toBe(
      '&#0; &#xD800; &#x110000; &#99999999999;'
    );
  });

  it('un testo senza entità resta identico', () => {
    const text = 'Root is a game of adventure and war.\n\nThe Marquise de Cat — 2–4 players.';
    expect(decodeHtmlEntities(text)).toBe(text);
    expect(decodeHtmlEntities('')).toBe('');
  });
});
