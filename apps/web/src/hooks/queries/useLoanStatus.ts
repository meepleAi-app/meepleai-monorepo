/**
 * useLoanStatus - TanStack Query hooks for game loan management
 *
 * Library Improvements: Loan flow UI
 *
 * Provides hooks that mutate a game's loan state. The read of the loan status went in #3954:
 * the backend has no `loan-status` route, and nothing showed it.
 */

import { useMutation, useQueryClient } from '@tanstack/react-query';

import { api } from '@/lib/api';

/**
 * Query key factory for loan status queries
 */
export const loanStatusKeys = {
  all: ['library', 'loan-status'] as const,
  byGame: (gameId: string) => [...loanStatusKeys.all, gameId] as const,
};

/**
 * Hook to mark a game as on loan (state → InPrestito)
 * stateNotes is used to store the borrower info
 *
 * @param gameId - Game UUID
 */
export function useMarkAsOnLoan(gameId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (borrowerInfo: string) =>
      api.library.updateGameState(gameId, { newState: 'InPrestito', stateNotes: borrowerInfo }),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: loanStatusKeys.byGame(gameId) });
      queryClient.invalidateQueries({ queryKey: ['library'] });
    },
  });
}

/**
 * Hook to mark a game as returned (state → Owned)
 *
 * @param gameId - Game UUID
 */
export function useMarkAsReturned(gameId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => api.library.updateGameState(gameId, { newState: 'Owned', stateNotes: null }),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: loanStatusKeys.byGame(gameId) });
      queryClient.invalidateQueries({ queryKey: ['library'] });
    },
  });
}
