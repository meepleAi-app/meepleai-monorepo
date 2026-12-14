/**
 * #5315 (tappa 2 di #5297): lo stato delle regole di un gioco per chi guarda la pagina del gioco, quello che dicono la
 * fascia (`GameBand`) e «Chiedi alle regole».
 *
 * - `ready`: le domande hanno un indice da cui rispondere → la chat.
 * - `processing`: un PDF che le risposte leggeranno è ancora in lavorazione → l'avviso «Le regole sono in preparazione».
 * - `missing`: nessun PDF con un indice, o tutti falliti → il caricamento del PDF.
 * - `locked`: il server non fa leggere le regole a chi non ha dichiarato di possedere il gioco (RAG, regola 3) → la
 *   dichiarazione di possesso. È il 404 della lettura, e solo il rifiuto dell'accesso lo dà: un guasto del server è un
 *   500, che non è nessuno dei quattro stati (`useGameRulesStatus`).
 *
 * Lo legge `useGameRulesStatus`, dalla risposta di `GET /api/v1/knowledge-base/{id}/status` come la interpreta il
 * pannello della chat (`kbPanelStatus`, #5280).
 */
export const GAME_RULES_STATUSES = ['ready', 'processing', 'missing', 'locked'] as const;

export type GameRulesStatus = (typeof GAME_RULES_STATUSES)[number];

/**
 * Ciò che la pagina del gioco dice delle regole (la pastiglia della fascia e «Chiedi alle regole»): i quattro stati, più
 * `owners-only`, le regole bloccate per chi da quella pagina non può dichiarare il possesso. È il gioco nella lista dei
 * desideri: il dominio rifiuta la dichiarazione (`UserLibraryEntry.DeclareOwnership`), e «dichiara di avere il gioco»
 * sarebbe un'istruzione che la pagina non permette di seguire.
 */
export const PAGE_RULES_STATUSES = [...GAME_RULES_STATUSES, 'owners-only'] as const;

export type PageRulesStatus = (typeof PAGE_RULES_STATUSES)[number];
