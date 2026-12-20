/**
 * #5408: i segni di pagina nel testo di una risposta della chat del gioco.
 *
 * La chat mostra i riferimenti al manuale sotto ogni risposta («Nel manuale · p. N», #5367 D3), e il testo non deve
 * ripeterli. Il prompt della chat lo vieta (`AttachedReferencesInstruction` nel backend), ma la misura col modello vero
 * ha trovato i segni ancora in quattro risposte su cinque: «[Page 3]» e «[Pagina 11]», anche due di fila. Questa
 * funzione è il secondo livello, a schermo: pulisce anche le risposte già salvate, il cui testo li conserva.
 *
 * Toglie solo un segno intero fra parentesi quadre: una parola della pagina, poi numeri, «unknown» o «N», anche più di
 * uno («[Page 3, Page 5]», «[pp. 3-5]»). Con il segno vanno gli spazi che lo precedono e il grassetto che lo racchiude;
 * una riga che conteneva solo segni se ne va con il suo a capo, le altre righe restano. Un'altra parentesi quadra, un
 * collegamento Markdown («[Page 3](url)», «[Page 3]: url») e «a pagina 21» nella prosa restano come sono. Un falso
 * positivo accettato: «[P. 3]» si toglie anche quando non è una pagina.
 *
 * Durante la scrittura (`writing`) una parentesi quadra ancora aperta in fondo al testo non si mostra finché non si
 * chiude: un segno a metà («[Pag») non deve lampeggiare. Se poi non è un segno, appare intera con il token che la chiude.
 */

/** Una parentesi quadra su una riga, con il grassetto o il corsivo attaccati, purché non apra un collegamento. */
const BRACKETED = /(\*\*|\*|__|_)?\[([^[\]\n]{1,60})\](\*\*|\*|__|_)?(?![(:])/g;

/** Ciò che separa i pezzi di un segno: «Page 3, 5», «Pagine 11-12», «Page: 3». */
const SEPARATORS = /[\s,:;&–-]+/;

const PAGE_WORDS = new Set([
  'page',
  'pages',
  'pagina',
  'pagine',
  'página',
  'páginas',
  'pag',
  'pag.',
  'pág',
  'pág.',
  'pg',
  'pg.',
  'p.',
  'pp.',
  'seite',
  'seiten',
]);

const CONNECTORS = new Set(['and', 'e', 'to']);

/** Ciò che sta al posto del numero: la pagina non nota, o il segnaposto dell'esempio copiato. */
const NO_NUMBER = new Set(['unknown', 'sconosciuta', 'n']);

const NUMBER = /^\d{1,4}$/;

/** Il contenuto di una parentesi quadra è un segno di pagina: una parola della pagina, poi solo numeri e congiunzioni. */
function isPageMarker(inside: string): boolean {
  const words = inside.trim().toLowerCase().split(SEPARATORS).filter(Boolean);
  if (words.length < 2 || !PAGE_WORDS.has(words[0])) return false;

  let numbers = 0;
  for (const word of words.slice(1)) {
    if (NUMBER.test(word) || NO_NUMBER.has(word)) numbers++;
    else if (!CONNECTORS.has(word) && !PAGE_WORDS.has(word)) return false;
  }
  return numbers > 0;
}

function isBlank(char: string): boolean {
  return char === ' ' || char === '\t';
}

/** Il testo senza gli spazi in coda: un ciclo, non una regex, perché una lunga fila di spazi non costi il quadrato. */
function withoutTrailingBlanks(text: string): string {
  let end = text.length;
  while (end > 0 && isBlank(text[end - 1])) end--;
  return text.slice(0, end);
}

function withoutMarkersOnALine(line: string): string {
  let out = '';
  let from = 0;
  BRACKETED.lastIndex = 0;
  for (let match = BRACKETED.exec(line); match !== null; match = BRACKETED.exec(line)) {
    const [whole, open = '', inside, close = ''] = match;
    if (!isPageMarker(inside)) continue;

    out = withoutTrailingBlanks(out + line.slice(from, match.index));
    // Il grassetto che racchiude il segno se ne va con lui; un asterisco spaiato appartiene al testo intorno.
    out += open === close ? '' : open + close;
    from = match.index + whole.length;
    // Un segno a inizio riga non lascia lo spazio che lo seguiva.
    if (out === '') {
      while (from < line.length && isBlank(line[from])) from++;
    }
  }
  return out + line.slice(from);
}

/** Il solo segno di un elenco: «-», «*», «+», «1.», «2)». */
const LIST_MARK = /^(?:[-*+]|\d{1,3}[.)])$/;

/** Una riga rimasta vuota, o con il solo segno di un elenco, dopo che le si sono tolti i segni. */
function isBareListItem(line: string): boolean {
  const rest = line.trim();
  return rest === '' || LIST_MARK.test(rest);
}

/** Durante la scrittura, il testo senza una parentesi quadra ancora aperta sull'ultima riga. */
function withoutAnOpenBracketAtTheEnd(text: string): string {
  const at = text.lastIndexOf('[');
  if (at < 0 || text.length - at > 61 || /[\]\n]/.test(text.slice(at))) return text;

  let end = at;
  while (end > 0 && (text[end - 1] === '*' || text[end - 1] === '_')) end--;
  return withoutTrailingBlanks(text.slice(0, end));
}

/** Il testo senza i segni di pagina fra parentesi quadre. */
export function withoutPageMarkers(text: string, writing = false): string {
  const source = writing ? withoutAnOpenBracketAtTheEnd(text) : text;
  const kept: string[] = [];
  for (const line of source.split('\n')) {
    const cleaned = withoutMarkersOnALine(line);
    if (cleaned !== line && isBareListItem(cleaned)) continue;
    kept.push(cleaned);
  }
  return kept.join('\n');
}
