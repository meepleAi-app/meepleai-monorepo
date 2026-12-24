/**
 * useUndoRoundScore — undoes a score write on a LiveGameSession's `RoundScores` (#4728 fetta 3b).
 *
 * `POST /api/v1/live-sessions/{id}/scores/undo` with the cell, the value written and the one it
 * replaced, as the write answered them. The backend restores the previous value, or empties the cell,
 * and refuses with `409 score_changed` if the cell no longer holds the value written. The live session
 * is refetched either way: after an undo the totals change, and after a refusal the cell on screen is
 * stale — someone else wrote it.
 */

import { useMutation, useQueryClient, type UseMutationResult } from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { UndoScoreRequest } from '@/lib/api/schemas/live-sessions.schemas';

import { liveSessionKeys } from './useLiveSession';

export function useUndoRoundScore(
  sessionId: string
): UseMutationResult<void, Error, UndoScoreRequest> {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: UndoScoreRequest) => api.liveSessions.undoScore(sessionId, request),
    onSettled: () => queryClient.invalidateQueries({ queryKey: liveSessionKeys.detail(sessionId) }),
  });
}
