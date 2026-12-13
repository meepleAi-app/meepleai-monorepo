/**
 * #5315 (tappa 2 di #5297, task C5 del piano, decisioni 11 e 12): dove porta `/games/[id]`, dal dettaglio che
 * `useLibraryGameDetail` compone. Una funzione pura; `GameDetailView` la applica (rilegge, reindirizza).
 *
 * La pagina del catalogo resta per chi non ha il gioco: c'è «Aggiungi alla libreria». Un gioco che ha la sua pagina ci va:
 * - un gioco del catalogo con una voce di libreria, anche nella lista dei desideri → `/library/[gameId]`, che mostra ogni
 *   gioco con una voce di libreria (`libraryGameRoute`), il librogame con la sua vista;
 * - un gioco privato dell'utente (il catalogo non lo ha) → `/library/private/[id]`.
 * `?vista=catalogo` («Vedi nel catalogo ›» della pagina del gioco) tiene la pagina del catalogo anche a chi ha il gioco:
 * lì restano le FAQ, l'accordion delle regole e la classifica.
 *
 * Mandare altrove si decide solo su una risposta letta con la pagina montata (`isFresh`), e riuscita. Con una risposta
 * presa dalla cache di una visita di prima la pagina rilegge (`verify`): il gioco può essere uscito dalla libreria nel
 * frattempo, e `/library/[gameId]` rimanda qui i giochi che non ci sono. Una lettura fallita non verifica niente: la
 * pagina resta, con il suo errore. Mostrare la pagina del catalogo non manda nessuno da nessuna parte, quindi si decide
 * anche dalla cache, come `/library/[gameId]` mostra dalla cache un gioco della libreria.
 */

import type { LibraryGameDetail } from '@/hooks/queries/useLibrary';

/** `?vista=catalogo`: la pagina del catalogo anche per chi ha il gioco (`GamePageLinks.catalog`). */
export const CATALOG_VIEW = 'catalogo';

export type GameDetailRoute =
  /** La pagina del catalogo; i suoi stati (caricamento, errore, «non trovato») li dice la pagina. */
  | { readonly kind: 'show' }
  /** La risposta in cache manderebbe altrove: si rilegge prima di decidere. */
  | { readonly kind: 'verify' }
  | { readonly kind: 'redirect'; readonly href: string };

export interface GameDetailRead {
  /** `undefined` finché la prima risposta non è arrivata; `null` se ogni lettura ha detto che il gioco non c'è. */
  readonly data: LibraryGameDetail | null | undefined;
  readonly isError: boolean;
  /** La risposta è stata letta con la pagina montata, non presa dalla cache di una visita di prima. */
  readonly isFresh: boolean;
}

export interface GameDetailRouteParams {
  /** `?vista=`: solo `catalogo` tiene la pagina del catalogo a chi ha il gioco. */
  readonly vista?: string | null;
}

const SHOW: GameDetailRoute = { kind: 'show' };
const VERIFY: GameDetailRoute = { kind: 'verify' };

export function gameDetailRoute(
  gameId: string | null,
  read: GameDetailRead,
  params: GameDetailRouteParams = {}
): GameDetailRoute {
  if (!gameId || params.vista === CATALOG_VIEW) return SHOW;
  const href = ownPage(gameId, read.data);
  if (href === null || read.isError) return SHOW;
  return read.isFresh ? { kind: 'redirect', href } : VERIFY;
}

/** La pagina che il gioco ha fuori dal catalogo, se ne ha una. */
function ownPage(gameId: string, detail: LibraryGameDetail | null | undefined): string | null {
  if (!detail) return null;
  // The same test `libraryGameRoute` uses to show the game page: a game sent there is shown there.
  if (detail.libraryEntryId !== '') return `/library/${gameId}`;
  if (detail.source === 'private') return `/library/private/${gameId}`;
  return null;
}
