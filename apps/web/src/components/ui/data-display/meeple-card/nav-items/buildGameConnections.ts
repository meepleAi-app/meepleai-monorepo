import { gameChatHref, gamePageHref } from '@/lib/chat/game-chat-href';

import type { ConnectionChipProps } from '../types';

export interface GameConnectionsCounts {
  kbCount: number;
  chatCount: number;
  sessionCount: number;
}

export interface GameConnectionsHandlers {
  onKbClick?: () => void;
  onChatClick?: () => void;
  onSessionClick?: () => void;
  onKbPlus?: () => void;
  onChatPlus?: () => void;
  onSessionPlus?: () => void;
}

/**
 * Build the canonical 3-slot connection channel for game entity cards.
 *
 * Slots: KB | Chat | Sessioni
 *
 * Issue #4138: there was a fourth slot, Agent, between KB and Chat. With a single
 * system agent (ADR-094) it showed the same global agent on every card, so it said
 * nothing about the game. Chat is the way into that agent.
 * - gameId provided → items get href for direct Link navigation: KB → the game's documents hub
 *   (`/library/{id}/kb`), Chat → the one chat of the game (`/library/{id}/agent`), Sessioni → `/games/{id}/sessions`
 * - count > 0 → shows count badge
 * - count === 0 → plus indicator wired via onCreate (fires onXxxPlus handler)
 * - missing click handler AND no gameId → slot rendered disabled
 *
 * Note: this is the only builder that legitimately emits BOTH `href` AND
 * `onClick` on the same entry (see spec §1.1) — ConnectionChip renders as a
 * Link and onClick fires on left-click while href preserves middle-click
 * semantics.
 */
export function buildGameConnections(
  counts: GameConnectionsCounts,
  handlers: GameConnectionsHandlers,
  gameId?: string
): ConnectionChipProps[] {
  return [
    {
      label: 'KB',
      entityType: 'kb',
      count: counts.kbCount > 0 ? counts.kbCount : undefined,
      disabled: !handlers.onKbClick && !gameId,
      onClick: handlers.onKbClick,
      onCreate: counts.kbCount === 0 ? handlers.onKbPlus : undefined,
      // #5367: the documents hub of the game. `/games/{id}/kb` has no page (`games/[id]/` holds card, faqs, rules and
      // sessions), and the chip is a <Link> when it has a count: a Ctrl/Cmd/Shift-click would land on a 404.
      href: gameId ? `${gamePageHref({ kind: 'catalog', id: gameId })}/kb` : undefined,
    },
    {
      label: 'Chat',
      entityType: 'chat',
      count: counts.chatCount > 0 ? counts.chatCount : undefined,
      disabled: !handlers.onChatClick && !gameId,
      onClick: handlers.onChatClick,
      onCreate: counts.chatCount === 0 ? handlers.onChatPlus : undefined,
      // #5367: the one chat of the game. /games/{id}/chat was removed (ADR-061, orphan) and its stand-in, the
      // `/chat/new?gameId=` redirect, is no longer needed.
      href: gameId ? gameChatHref({ kind: 'catalog', id: gameId }) : undefined,
    },
    {
      label: 'Sessioni',
      entityType: 'session',
      count: counts.sessionCount > 0 ? counts.sessionCount : undefined,
      disabled: !handlers.onSessionClick && !gameId,
      onClick: handlers.onSessionClick,
      onCreate: counts.sessionCount === 0 ? handlers.onSessionPlus : undefined,
      href: gameId ? `/games/${encodeURIComponent(gameId)}/sessions` : undefined,
    },
  ];
}
