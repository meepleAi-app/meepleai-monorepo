/**
 * Loading state of the game page (`/library/[gameId]`, #5315): the shape of the page, as while the page itself decides
 * where to go.
 */

import { GamePageSkeleton } from '@/components/features/game-page/GamePageSkeleton';

export default function LibraryGameDetailLoading() {
  return <GamePageSkeleton />;
}
