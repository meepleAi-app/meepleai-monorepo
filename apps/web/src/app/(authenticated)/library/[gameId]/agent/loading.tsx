/**
 * Loading state of the chat of a game (`/library/[gameId]/agent`, #5367): the shape of the chat page, the same the page
 * shows while it decides where to go and while the chat reads the state of the rules.
 * Issue #3237 (FRONT-001)
 */

import { GameChatSkeleton } from '@/components/features/game-chat/GameChatSkeleton';

export default function AgentLoading() {
  return <GameChatSkeleton />;
}
