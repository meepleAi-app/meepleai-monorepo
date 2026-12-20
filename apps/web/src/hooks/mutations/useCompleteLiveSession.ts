/**
 * useCompleteLiveSession — mutation hook for POST /api/v1/live-sessions/{id}/complete
 * Issue #2503: endgame trigger for host.
 */
import { useMutation, useQueryClient } from '@tanstack/react-query';

import { inProgressLiveSessionKey } from '@/hooks/queries/useInProgressLiveSession';
import { liveSessionKeys } from '@/hooks/queries/useLiveSession';
import { api } from '@/lib/api';
import { gameNightLiveKeys } from '@/lib/game-nights/hooks/useGameNightLive';
import { nightLiveDiaryKeys } from '@/lib/game-nights/hooks/useNightLiveDiary';

export function useCompleteLiveSession(sessionId: string) {
  const queryClient = useQueryClient();

  return useMutation<void, Error, void>({
    mutationFn: () => api.liveSessions.completeSession(sessionId),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: liveSessionKeys.detail(sessionId) });
      // #5464: a completed game is no longer «in corso» on the bar of every page.
      void queryClient.invalidateQueries({ queryKey: inProgressLiveSessionKey });
    },
    // #4752 (the night → live game bridge): a game played from a night closes that night's sitting too, and
    // the night's reads (the detail page's games list, the night-live page, its diary) must follow — or
    // «Concludi serata» stays off until their 30 s of staleness run out. It runs whether the call succeeded
    // OR not: «Termina partita» repeated on a game that is already completed answers 409, but the endpoint
    // also repairs a night whose first follow-up failed, and a client that still shows the game as live (stale
    // state, or a second device) must then see the night as it now is. From the UI that second tap is rare:
    // once the game reads Completed the button is gone, and the organizer's way to close a night left open
    // is «Completa partita» on the night view (#4780). A game that belongs to no night has no such queries
    // cached: nothing refetches.
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: gameNightLiveKeys.all });
      void queryClient.invalidateQueries({ queryKey: nightLiveDiaryKeys.all });
    },
  });
}
