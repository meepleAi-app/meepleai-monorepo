/**
 * useGameToolkitScoring — i toolkit di un gioco ridotti al loro punteggio, per il default del foglio «Chi gioca?»
 * (#5315, tappa 2 di #5297). Quale toolkit vale lo decide il foglio (`scoringFromToolkits`): per il catalogo il primo
 * pubblicato, per un gioco privato il primo.
 *
 * `GET /api/v1/game-toolkits/by-game/{id}` per un gioco del catalogo, `/by-private-game/{id}` per un gioco privato.
 */

import { useQuery, type UseQueryResult } from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { ToolkitScoringDto } from '@/lib/api/schemas/toolkit.schemas';

export interface GameToolkitScoringGame {
  readonly kind: 'catalog' | 'private';
  readonly id: string;
}

export const gameToolkitScoringKeys = {
  all: ['gameToolkits', 'scoring'] as const,
  byGame: (game: GameToolkitScoringGame) =>
    [...gameToolkitScoringKeys.all, game.kind, game.id] as const,
};

/**
 * @param enabled - Falso mentre il foglio è chiuso.
 */
export function useGameToolkitScoring(
  game: GameToolkitScoringGame,
  enabled: boolean = true
): UseQueryResult<ToolkitScoringDto[], Error> {
  return useQuery<ToolkitScoringDto[], Error>({
    queryKey: gameToolkitScoringKeys.byGame(game),
    queryFn: () =>
      game.kind === 'private'
        ? api.gameToolkit.getToolkitScoringByPrivateGame(game.id)
        : api.gameToolkit.getToolkitScoringByGame(game.id),
    enabled: enabled && !!game.id,
    // Read every time the sheet opens: the scoring template changes on another page (the private game's toolkit
    // configuration, an AI suggestion), and the sheet would start the game with the one it read before.
    staleTime: 0,
    refetchOnMount: true,
  });
}
