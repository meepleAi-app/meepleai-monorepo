/**
 * #5315 (tappa 2 di #5297, decisioni 10 e 11 del piano): dove porta `/library/[gameId]`, dal dettaglio che
 * `useLibraryGameDetail` compone. Una funzione pura; `useLibraryGameRoute` la applica (rilegge, reindirizza).
 *
 * Cosa risponde il server, per l'id della rotta (le quattro letture di `useLibraryGameDetail`):
 * - un gioco del catalogo nella libreria: `GET /api/v1/library/games/{id}` 200 → la pagina del gioco (anche dalla lista
 *   dei desideri, che è uno stato della voce di libreria);
 * - un gioco del catalogo che non è nella libreria: la libreria 404 (`GetGameDetailQueryHandler`, voce assente), il
 *   catalogo 200 → `/games/[id]`. Anche dalla chat, senza la conversazione dell'indirizzo: il thread di un gioco uscito
 *   dalla libreria finisce qui, e per questo «Le tue conversazioni» non lo elenca (#5400). Il thread resta, e torna
 *   rimettendo il gioco nella libreria. Subito dopo la rimozione il dettaglio della libreria può rispondere ancora 200
 *   dalla cache, fino a cinque minuti, e la chat si apre (#5428);
 * - un gioco privato dell'utente: la libreria 404 (la voce c'è, ma senza gioco del catalogo:
 *   `UserLibraryRepository.GetUserGameWithStatsAsync`), il privato 200 → `/library/private/[id]`, con `?play=1`; la chat
 *   (`/library/[gameId]/agent`, che passa `chat`) lo manda invece alla sua chat, `/library/private/[id]/agent`, con la
 *   conversazione che chiedeva l'indirizzo (#5367);
 * - un id che non c'è, o il gioco privato di un altro utente (403): nessuna delle tre → «non trovato». Non un rimbalzo
 *   verso `/games/[id]`, che risponderebbe a sua volta 404. «Non trovato» vuole che ogni lettura l'abbia detto: se una
 *   è fallita per un altro motivo (un guasto, la rete), `useLibraryGameDetail` dà un errore, e la pagina «Riprova».
 *
 * Il librogame resta sulla sua vista (`LibroGameDetailView`), da dovunque venga il dettaglio, come prima. Non la sua
 * chat: la rotta lo dà (`libro`) come sempre, ma la pagina della chat lo monta e non lo rimanda alla vista (#5367).
 *
 * Mandare altrove, o dire «non trovato», si decide solo su una risposta letta con la pagina montata (`isFresh`). Con
 * una risposta presa dalla cache di una visita di prima la pagina rilegge (`verify`): il gioco può essere stato aggiunto
 * alla libreria nel frattempo, e `/games/[id]` rimanda qui i giochi posseduti (C5). Decidere sulla cache farebbe
 * rimbalzare le due pagine. Fanno eccezione le strade che non possono rimbalzare, e si decidono anche dalla cache:
 * mostrare un gioco della libreria (o il librogame), e mandare il gioco della libreria alla sua chat (`?tab=aiChat`),
 * che non rimanda mai qui con un `?tab=`. Per lo stesso motivo un gioco già mostrato resta quando una rilettura
 * fallisce: React Query tiene l'ultima risposta, e un guasto non verifica niente.
 */

import type { LibraryGameDetail } from '@/hooks/queries/useLibrary';
import { gameChatHref, type GameChatHrefOptions } from '@/lib/chat/game-chat-href';
import { isLibroGame } from '@/lib/games/is-libro-game';

/**
 * Il `?tab=` della vecchia scheda della chat. È salvato nelle notifiche già mandate (`NotificationRoutes.cs`,
 * `notification-routes.ts`), che restano valide: porta alla chat del gioco.
 */
export const LEGACY_CHAT_TAB = 'aiChat';

export type LibraryGameRoute =
  /** La prima lettura è in corso. */
  | { readonly kind: 'loading' }
  /** La risposta in cache manderebbe altrove, o direbbe «non trovato»: si rilegge prima di decidere. */
  | { readonly kind: 'verify' }
  /** La lettura è fallita, o non dice se il gioco è nella libreria. */
  | { readonly kind: 'error' }
  | { readonly kind: 'not-found' }
  | { readonly kind: 'redirect'; readonly href: string }
  | { readonly kind: 'libro'; readonly detail: LibraryGameDetail }
  /** Un gioco del catalogo nella libreria: la pagina del gioco. */
  | { readonly kind: 'owned'; readonly detail: LibraryGameDetail };

export interface LibraryGameRead {
  /** `undefined` finché la prima risposta non è arrivata; `null` se ogni lettura ha detto che il gioco non c'è. */
  readonly data: LibraryGameDetail | null | undefined;
  readonly isError: boolean;
  /** La risposta è stata letta con la pagina montata, non presa dalla cache di una visita di prima. */
  readonly isFresh: boolean;
}

export interface LibraryGameRouteParams {
  /** `?tab=`: solo `aiChat` porta da qualche parte; gli altri valori della vecchia pagina a schede si ignorano. */
  readonly tab?: string | null;
  /** `?play=1`: apre il foglio «Chi gioca?»; segue il gioco privato sulla sua pagina, che lo legge da C4. */
  readonly play?: boolean;
  /**
   * La rotta è la chat del gioco (#5367): un id privato va alla sua chat e non alla sua pagina, e `play` non lo segue,
   * perché la chat non lo legge. `options` dice la conversazione da aprire: `?thread=`, `?new=1`, o l'ultima.
   */
  readonly chat?: { readonly options?: GameChatHrefOptions };
}

export function libraryGameRoute(
  gameId: string,
  read: LibraryGameRead,
  params: LibraryGameRouteParams = {}
): LibraryGameRoute {
  const detail = read.data;

  // Shown from any answer, the cache's too, and kept when a rereading fails (React Query keeps the last answer):
  // neither sends the user to a page that could send them back.
  if (detail && isLibroGame({ gameTitle: detail.gameTitle })) {
    return { kind: 'libro', detail };
  }
  if (detail && detail.libraryEntryId !== '') {
    return params.tab === LEGACY_CHAT_TAB
      ? { kind: 'redirect', href: `/library/${gameId}/agent` }
      : { kind: 'owned', detail };
  }

  if (read.isError) return { kind: 'error' };
  if (detail === undefined) return { kind: 'loading' };
  if (!read.isFresh) return { kind: 'verify' };
  if (detail === null) return { kind: 'not-found' };
  switch (detail.source) {
    case 'private':
      return {
        kind: 'redirect',
        href: params.chat
          ? gameChatHref({ kind: 'private', id: gameId }, params.chat.options)
          : `/library/private/${gameId}${params.play ? '?play=1' : ''}`,
      };
    case 'catalog':
      return { kind: 'redirect', href: `/games/${gameId}` };
    default:
      // `catalog-unverified`, or a detail that does not say where it comes from: nothing says the game is not in the
      // library, and sending the user to the catalog would be a guess.
      return { kind: 'error' };
  }
}
