/**
 * Loading state of the page of a private game (`/library/private/[id]`, #5315, review of C4): the shape of the game
 * page, as for `/library/[gameId]`, not the grid of the library (the nearest `loading.tsx` until this one).
 */

import { GamePageSkeleton } from '@/components/features/game-page/GamePageSkeleton';

export default function PrivateGameLoading() {
  return <GamePageSkeleton />;
}
