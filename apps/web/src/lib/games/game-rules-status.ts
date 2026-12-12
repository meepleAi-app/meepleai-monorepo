/**
 * #5315 (tappa 2 di #5297): lo stato delle regole di un gioco per chi guarda la pagina del gioco, quello che dicono la
 * fascia (`GameBand`) e «Chiedi alle regole».
 *
 * - `ready`: le domande hanno un indice da cui rispondere → la chat.
 * - `processing`: un PDF che le risposte leggeranno è ancora in lavorazione → l'avviso «Le regole sono in preparazione».
 * - `missing`: nessun PDF con un indice, o tutti falliti → il caricamento del PDF.
 * - `locked`: il server non fa leggere le regole a chi non ha dichiarato di possedere il gioco (RAG, regola 3) → la
 *   dichiarazione di possesso. Oggi lo stesso 404 arriva anche da un guasto che il server cattura su quella lettura:
 *   vedi `useGameRulesStatus`.
 *
 * Lo legge `useGameRulesStatus`, dalla risposta di `GET /api/v1/knowledge-base/{id}/status` come la interpreta il
 * pannello della chat (`kbPanelStatus`, #5280).
 */
export const GAME_RULES_STATUSES = ['ready', 'processing', 'missing', 'locked'] as const;

export type GameRulesStatus = (typeof GAME_RULES_STATUSES)[number];
