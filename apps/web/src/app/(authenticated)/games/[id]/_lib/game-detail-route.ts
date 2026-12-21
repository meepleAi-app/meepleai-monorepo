/**
 * #5315 (tappa 2 di #5297, task C5 del piano, decisioni 11 e 12): dove porta `/games/[id]`, dal dettaglio che
 * `useLibraryGameDetail` compone. Una funzione pura; `GameDetailView` la applica (rilegge, reindirizza).
 *
 * La pagina del catalogo resta per chi non ha il gioco: c'è «Aggiungi alla libreria». Un gioco che ha la sua pagina ci va:
 * - un gioco del catalogo con una voce di libreria, anche nella lista dei desideri → `/library/[gameId]`, che mostra ogni
 *   gioco con una voce di libreria (`libraryGameRoute`), il librogame con la sua vista;
 * - un gioco privato dell'utente (il catalogo non lo ha) → `/library/private/[id]`; il librogame privato invece a
 *   `/library/[gameId]`, che lo tiene sulla sua vista da dovunque venga il dettaglio.
 * `?vista=catalogo` («Vedi nel catalogo ›» della pagina del gioco) tiene la pagina del catalogo anche a chi ha il gioco:
 * lì restano le FAQ, l'accordion delle regole e la classifica.
 *
 * Si decide solo su una risposta letta con la pagina montata (`isFresh`). Con una risposta presa dalla cache di una
 * visita di prima la pagina rilegge (`verify`), qualunque cosa dica: il gioco può essere uscito dalla libreria nel
 * frattempo, e `/library/[gameId]` rimanda qui i giochi che non ci sono; o può esserci entrato da una strada che non
 * invalida il dettaglio (il foglio di aggiunta, l'onboarding, il wizard), e l'app non rilegge da sola al montaggio.
 * Con `?vista=catalogo` la pagina resta comunque, quindi non rilegge.
 *
 * Una lettura fallita non verifica niente: la pagina resta, con il suo errore. Una lettura in cui solo la libreria
 * fallisce (`catalog-unverified`) non dice se il gioco è nella libreria: anche quella è un errore, con «Riprova», come
 * su `/library/[gameId]`; la pagina del catalogo offrirebbe «Aggiungi alla libreria» a chi forse il gioco ce l'ha. Se
 * però la libreria l'aveva confermato prima, `useLibraryGameDetail` tiene quella voce (`keepConfirmedLibraryEntry`) e la
 * lettura conta come fatta: la pagina manda alla pagina del gioco, che mostra la stessa voce dalla cache. Nessun
 * rimbalzo, ed è ciò che `/library/[gameId]` fa con la stessa risposta.
 */

import type { LibraryGameDetail } from '@/hooks/queries/useLibrary';
import { isLibroGame } from '@/lib/games/is-libro-game';

/** `?vista=catalogo`: la pagina del catalogo anche per chi ha il gioco. */
export const CATALOG_VIEW = 'catalogo';

/** La pagina del catalogo di un gioco anche per chi ce l'ha: il «Vedi nel catalogo ›» della pagina del gioco. */
export function catalogViewHref(gameId: string): string {
  return `/games/${gameId}?vista=${CATALOG_VIEW}`;
}

export type GameDetailRoute =
  /** La pagina del catalogo; i suoi stati (caricamento, errore, «non trovato») li dice la pagina. */
  | { readonly kind: 'show' }
  /** La risposta viene dalla cache: si rilegge prima di decidere. */
  | { readonly kind: 'verify' }
  /** La lettura della libreria è fallita: non si sa se il gioco ci sia. */
  | { readonly kind: 'error' }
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
const ERROR: GameDetailRoute = { kind: 'error' };

export function gameDetailRoute(
  gameId: string | null,
  read: GameDetailRead,
  params: GameDetailRouteParams = {}
): GameDetailRoute {
  // No id, the first read in progress, or a read that failed: the page says it.
  if (!gameId || read.isError || read.data === undefined) return SHOW;
  if (read.data?.source === 'catalog-unverified') return read.isFresh ? ERROR : VERIFY;
  if (params.vista === CATALOG_VIEW) return SHOW;
  if (!read.isFresh) return VERIFY;
  const href = ownPage(gameId, read.data);
  return href === null ? SHOW : { kind: 'redirect', href };
}

/** La pagina che il gioco ha fuori dal catalogo, se ne ha una. */
function ownPage(gameId: string, detail: LibraryGameDetail | null): string | null {
  if (!detail) return null;
  // The same tests `libraryGameRoute` uses to show the game page: a game sent there is shown there.
  if (detail.libraryEntryId !== '') return `/library/${gameId}`;
  if (detail.source === 'private') {
    return isLibroGame({ gameTitle: detail.gameTitle })
      ? `/library/${gameId}`
      : `/library/private/${gameId}`;
  }
  return null;
}
