/**
 * #5408: i segni di pagina nel testo di una risposta della chat del gioco.
 *
 * La chat mostra i riferimenti al manuale sotto ogni risposta («Nel manuale · p. N», #5367 D3), e il testo non deve
 * ripeterli. Il prompt della chat lo vieta (`AttachedReferencesInstruction` nel backend), ma la misura col modello vero
 * ha trovato i segni ancora in quattro risposte su cinque: «[Page 3]» e «[Pagina 11]», anche due di fila. Questa
 * funzione è il secondo livello, a schermo: pulisce anche le risposte già salvate.
 *
 * Toglie solo un segno intero fra parentesi quadre (la parola della pagina, poi numeri o «unknown»), con gli spazi che
 * lo precedono sulla stessa riga: gli a capo restano. Un'altra parentesi quadra, o un collegamento Markdown, resta
 * com'è. Durante la scrittura un segno ancora aperto («[Pag») si vede finché non si chiude.
 */

/** Una parentesi quadra su una riga, con gli spazi che la precedono. */
const BRACKETED = /[ \t]*\[([^\]\n]{1,40})\]/g;

/** Il contenuto di un segno di pagina: «Page 3», «Pagina 3 e 4», «Pagine 11-12», «p. 7», «Page unknown». */
const PAGE_MARKER_INSIDE =
  /^\s*(?:pages?|pagin[ae]|pag\.?|p\.)\s*(?:unknown|sconosciuta|\d(?:[\d\s,–&-]|e|and)*)$/i;

/** Il testo senza i segni di pagina fra parentesi quadre. */
export function withoutPageMarkers(text: string): string {
  return text.replace(BRACKETED, (bracketed: string, inside: string) =>
    PAGE_MARKER_INSIDE.test(inside) ? '' : bracketed
  );
}
