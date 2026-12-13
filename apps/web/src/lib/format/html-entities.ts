/**
 * decodeHtmlEntities — #5315.
 *
 * Le descrizioni del catalogo arrivano dall'import BGG con le entità HTML ancora scritte (`Alliance&rsquo;s`,
 * `&mdash;`): il parser XML ne ha tolto un livello, ma BGG le scriveva due volte. La pagina mostra testo, quindi le
 * entità si decodificano qui, senza passare dal DOM: niente `dangerouslySetInnerHTML`, e la funzione gira uguale sul
 * server e nel browser.
 *
 * - Un solo passaggio: `&amp;amp;` diventa `&amp;`, non `&`. Ciò che una decodifica produce non si decodifica di nuovo.
 * - Le entità numeriche, decimali (`&#8217;`) ed esadecimali (`&#x2019;`, `&#X2019;`), quando nominano un carattere;
 *   `&#0;`, un surrogato o un numero oltre U+10FFFF restano come sono.
 * - Le entità con nome di HTML 4 che si trovano nei testi: quelle di XML, tutto Latin-1 (accenti, `&frac12;`,
 *   `&times;`), la punteggiatura tipografica (virgolette, trattini, `&hellip;`, `&bull;`) e qualche simbolo. Un nome
 *   fuori dall'elenco, o senza il punto e virgola, resta com'è: meglio un'entità visibile che un carattere inventato.
 * - Un tag resta testo: `&lt;b&gt;` diventa `<b>`, e React lo scrive come caratteri.
 */

/** I nomi di Latin-1 (U+00A0–U+00FF), nell'ordine dei loro caratteri: il primo è U+00A0. */
// prettier-ignore
const LATIN1_NAMES = [
  'nbsp', 'iexcl', 'cent', 'pound', 'curren', 'yen', 'brvbar', 'sect',
  'uml', 'copy', 'ordf', 'laquo', 'not', 'shy', 'reg', 'macr',
  'deg', 'plusmn', 'sup2', 'sup3', 'acute', 'micro', 'para', 'middot',
  'cedil', 'sup1', 'ordm', 'raquo', 'frac14', 'frac12', 'frac34', 'iquest',
  'Agrave', 'Aacute', 'Acirc', 'Atilde', 'Auml', 'Aring', 'AElig', 'Ccedil',
  'Egrave', 'Eacute', 'Ecirc', 'Euml', 'Igrave', 'Iacute', 'Icirc', 'Iuml',
  'ETH', 'Ntilde', 'Ograve', 'Oacute', 'Ocirc', 'Otilde', 'Ouml', 'times',
  'Oslash', 'Ugrave', 'Uacute', 'Ucirc', 'Uuml', 'Yacute', 'THORN', 'szlig',
  'agrave', 'aacute', 'acirc', 'atilde', 'auml', 'aring', 'aelig', 'ccedil',
  'egrave', 'eacute', 'ecirc', 'euml', 'igrave', 'iacute', 'icirc', 'iuml',
  'eth', 'ntilde', 'ograve', 'oacute', 'ocirc', 'otilde', 'ouml', 'divide',
  'oslash', 'ugrave', 'uacute', 'ucirc', 'uuml', 'yacute', 'thorn', 'yuml',
] as const;

const LATIN1_FIRST = 0xa0;

/** Le altre entità con nome, col loro carattere. */
// prettier-ignore
const OTHER_NAMED: ReadonlyArray<readonly [string, number]> = [
  ['quot', 0x22], ['amp', 0x26], ['apos', 0x27], ['lt', 0x3c], ['gt', 0x3e],
  ['OElig', 0x152], ['oelig', 0x153], ['Scaron', 0x160], ['scaron', 0x161], ['Yuml', 0x178],
  ['fnof', 0x192], ['circ', 0x2c6], ['tilde', 0x2dc],
  ['ensp', 0x2002], ['emsp', 0x2003], ['thinsp', 0x2009],
  ['zwnj', 0x200c], ['zwj', 0x200d], ['lrm', 0x200e], ['rlm', 0x200f],
  ['ndash', 0x2013], ['mdash', 0x2014], ['lsquo', 0x2018], ['rsquo', 0x2019], ['sbquo', 0x201a],
  ['ldquo', 0x201c], ['rdquo', 0x201d], ['bdquo', 0x201e],
  ['dagger', 0x2020], ['Dagger', 0x2021], ['bull', 0x2022], ['hellip', 0x2026], ['permil', 0x2030],
  ['prime', 0x2032], ['Prime', 0x2033], ['lsaquo', 0x2039], ['rsaquo', 0x203a], ['oline', 0x203e],
  ['frasl', 0x2044], ['euro', 0x20ac], ['trade', 0x2122],
  ['larr', 0x2190], ['uarr', 0x2191], ['rarr', 0x2192], ['darr', 0x2193], ['harr', 0x2194],
  ['minus', 0x2212], ['infin', 0x221e], ['asymp', 0x2248], ['ne', 0x2260], ['le', 0x2264], ['ge', 0x2265],
  ['spades', 0x2660], ['clubs', 0x2663], ['hearts', 0x2665], ['diams', 0x2666],
];

/** Una `Map`, non un oggetto: `&constructor;` o `&toString;` non devono trovare niente. */
const NAMED: ReadonlyMap<string, string> = new Map<string, string>([
  ...LATIN1_NAMES.map((name, index): [string, string] => [
    name,
    String.fromCodePoint(LATIN1_FIRST + index),
  ]),
  ...OTHER_NAMED.map(([name, codePoint]): [string, string] => [
    name,
    String.fromCodePoint(codePoint),
  ]),
]);

const ENTITY = /&(?:#(\d+)|#[xX]([0-9a-fA-F]+)|([A-Za-z][A-Za-z0-9]*));/g;

/** Il carattere di un'entità numerica; null se il numero non nomina un carattere. */
function fromCodePoint(codePoint: number): string | null {
  const isCharacter =
    codePoint > 0 && codePoint <= 0x10ffff && (codePoint < 0xd800 || codePoint > 0xdfff);
  return isCharacter ? String.fromCodePoint(codePoint) : null;
}

export function decodeHtmlEntities(text: string): string {
  return text.replace(
    ENTITY,
    (match, decimal: string | undefined, hex: string | undefined, name: string | undefined) => {
      if (decimal !== undefined) return fromCodePoint(Number.parseInt(decimal, 10)) ?? match;
      if (hex !== undefined) return fromCodePoint(Number.parseInt(hex, 16)) ?? match;
      return (name !== undefined ? NAMED.get(name) : undefined) ?? match;
    }
  );
}
