/**
 * useGamePlaySummary — la partita in corso e l'ultima completata di un gioco, per la pagina del gioco (#5315, tappa 2
 * di #5297): «Partita in corso» con «Riprendi», e «Ultima partita».
 *
 * `GET /api/v1/live-sessions/game-summary?gameId=|privateGameId=`: le partite live create dall'utente, non quelle in
 * cui un altro lo ha fatto sedere (decisione del 2026-12-13); un giocatore con account ha il nome del suo profilo. Per
 * il gioco privato di un altro utente il server risponde 404.
 */

import { useQuery, type UseQueryResult } from '@tanstack/react-query';

import { api } from '@/lib/api';
import { isNotFoundError } from '@/lib/api/core/errors';
import type { GamePlaySummaryDto } from '@/lib/api/schemas/live-sessions.schemas';

import { liveSessionKeys } from './useLiveSession';

/** Il gioco della pagina: del catalogo o privato dell'utente. */
export interface GamePlaySummaryGame {
  readonly kind: 'catalog' | 'private';
  readonly id: string;
}

export const gamePlaySummaryKeys = {
  all: [...liveSessionKeys.all, 'gameSummary'] as const,
  byGame: (game: GamePlaySummaryGame) => [...gamePlaySummaryKeys.all, game.kind, game.id] as const,
};

/**
 * @param game - Il gioco della pagina; `null` o senza id: nessuna lettura.
 */
export function useGamePlaySummary(
  game: GamePlaySummaryGame | null | undefined
): UseQueryResult<GamePlaySummaryDto, Error> {
  const kind = game?.kind ?? 'catalog';
  const id = game?.id ?? '';

  return useQuery<GamePlaySummaryDto, Error>({
    queryKey: gamePlaySummaryKeys.byGame({ kind, id }),
    queryFn: () =>
      api.liveSessions.getGamePlaySummary(
        kind === 'private' ? { privateGameId: id } : { gameId: id }
      ),
    enabled: !!id,
    // A game finished or started on the live page must show when the game page opens again: a «Riprendi» on a game
    // already completed would lead to its closed table.
    staleTime: 0,
    refetchOnMount: true,
    // A 404 is an answer (not the caller's private game), not a fault.
    retry: (failureCount, error) => !isNotFoundError(error) && failureCount < 1,
  });
}
