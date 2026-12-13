/**
 * The game `game-nights/new` opens with (#5315, tappa 2 di #5297, decision 8 of the plan).
 *
 * «Programma per un altro giorno» of the «Chi gioca?» sheet links here with `?gameId`. The wizard offers the games of
 * the user's library (`useGameNightCandidates`), so the game is chosen only when it is one of them: the library says
 * so (`GET /library/games/{id}/status`, `inLibrary`, wishlist included, as in the candidates). A game outside the
 * library, an id the server does not know (404) or a failed read choose nothing and break nothing.
 *
 * A private game is not part of the library endpoint, and the sheet does not offer it this action.
 */

import { useGameInLibraryStatus } from '@/hooks/queries/useLibrary';

/** The id of `?gameId` once the library says it holds that game; `null` until then, and for any other answer. */
export function usePreselectedGame(gameId: string | null | undefined): string | null {
  const id = gameId?.trim() ?? '';
  // Without an id the status query does not run (`useGameInLibraryStatus` asks only with one).
  const status = useGameInLibraryStatus(id);
  return id !== '' && status.data?.inLibrary === true ? id : null;
}
