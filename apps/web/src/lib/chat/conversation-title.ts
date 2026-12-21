/**
 * Il titolo di una conversazione (#5367, tappa 3 di #5297, K11).
 *
 * Una regola sola: il titolo dato con «Rinomina», altrimenti la prima domanda, altrimenti «Nuova conversazione». La
 * chiamano la testata della chat, la riga di «Le tue conversazioni» e la voce dell'hub. Funzione pura, senza il client:
 * chi la usa le passa i due valori che ha.
 */

/** Cosa si legge di una conversazione che non ha né un titolo né una domanda. */
export const NEW_CONVERSATION_TITLE = 'Nuova conversazione';

/**
 * @param c.title - Il titolo dato con «Rinomina», `null` se nessuno l'ha dato.
 * @param c.firstQuestion - La prima domanda della conversazione, `null` se non ce n'è.
 * @returns Il titolo senza spazi ai bordi; un valore di soli spazi non conta.
 */
export function conversationTitle(c: {
  readonly title: string | null;
  readonly firstQuestion: string | null;
}): string {
  return c.title?.trim() || c.firstQuestion?.trim() || NEW_CONVERSATION_TITLE;
}
