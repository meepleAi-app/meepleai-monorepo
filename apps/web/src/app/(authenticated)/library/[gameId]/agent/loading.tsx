/**
 * Loading state of the chat of a game (`/library/[gameId]/agent`, #5315): the shape of the chat page, the same the
 * page shows while it decides where to go.
 * Issue #3237 (FRONT-001)
 */

import { ChatPageSkeleton } from './_components/ChatPageSkeleton';

export default function AgentLoading() {
  return <ChatPageSkeleton />;
}
