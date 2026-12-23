/**
 * Game Memory Hook (Issue #1464)
 *
 * React Query hooks for the AgentMemory game-memory aggregate: query + 3 mutations
 * (add/update/remove house rules) with cache invalidation. Mirror useGameAgents
 * lazy-gating pattern; mutations invalidate the cached game-memory entry, after a refusal too (#5419): a rule
 * deleted on another device leaves the list, instead of a 404 at every save.
 *
 * #5315: a game without a memory answers 404 until its first house rule creates one. The query gives `null` for it, not
 * an error: «no memory yet» is an answer (an empty list), and after the first rule the read again starts from that
 * answer instead of from nothing, so a page that shows a list does not go back to «reading» and unmount it.
 */

import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { GameMemoryDto } from '@/lib/api/clients/agentMemoryClient';
import { isNotFoundError } from '@/lib/api/core/errors';

export const GAME_MEMORY_QUERY_KEY = (gameId: string) => ['game-memory', gameId] as const;

export interface UseGameMemoryOptions {
  enabled?: boolean;
}

export function useGameMemory(gameId: string, options?: UseGameMemoryOptions) {
  const enabled = options?.enabled !== false;
  return useQuery<GameMemoryDto | null, Error>({
    queryKey: GAME_MEMORY_QUERY_KEY(gameId),
    queryFn: async () => {
      try {
        return await api.agentMemory.getGameMemory(gameId);
      } catch (error) {
        if (isNotFoundError(error)) return null;
        throw error;
      }
    },
    staleTime: 5 * 60 * 1000,
    enabled: !!gameId && enabled,
  });
}

export function useAddHouseRule(gameId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (description: string) => api.agentMemory.addHouseRule(gameId, description),
    onSettled: () => queryClient.invalidateQueries({ queryKey: GAME_MEMORY_QUERY_KEY(gameId) }),
  });
}

export function useUpdateHouseRule(gameId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (vars: { ruleId: string; description: string }) =>
      api.agentMemory.updateHouseRule(gameId, vars.ruleId, vars.description),
    onSettled: () => queryClient.invalidateQueries({ queryKey: GAME_MEMORY_QUERY_KEY(gameId) }),
  });
}

export function useRemoveHouseRule(gameId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (ruleId: string) => api.agentMemory.removeHouseRule(gameId, ruleId),
    onSettled: () => queryClient.invalidateQueries({ queryKey: GAME_MEMORY_QUERY_KEY(gameId) }),
  });
}
