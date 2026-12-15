/**
 * Loading state of the chat of a private game (`/library/private/[id]/agent`, #5367): the shape of the chat page, as for
 * `/library/[gameId]/agent`.
 */

import { GameChatSkeleton } from '@/components/features/game-chat/GameChatSkeleton';

export default function PrivateGameChatLoading() {
  return <GameChatSkeleton />;
}
