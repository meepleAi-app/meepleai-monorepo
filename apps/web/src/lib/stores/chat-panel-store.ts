/**
 * Chat panel store.
 *
 * Holds the state of the global chat slide-over panel (open/closed + active
 * game context). Pages and components open the panel via the `useChatPanel`
 * hook (Task 2), which also handles URL state sync (?chat=open&gameId=X).
 *
 * The store is framework-agnostic — do NOT add a `'use client'` directive here.
 * Client boundaries live on the consumers (hook + panel components).
 *
 * See: docs/superpowers/specs/2026-04-08-desktop-ux-redesign-design.md §5.3
 */

import { create } from 'zustand';

/**
 * #5248: the state of a game's KB as the chat panel shows it. `no-index` is a KB whose processing ended without a
 * chunk; `unknown` a state the server did not find or could not give; `loading` one not read yet.
 */
export type ChatKbStatus = 'ready' | 'no-index' | 'failed' | 'indexing' | 'unknown' | 'loading';

export interface ChatGameContext {
  id: string;
  name: string;
  year?: number;
  pdfCount: number;
  kbStatus: ChatKbStatus;
  imageUrl?: string;
}

interface ChatPanelState {
  isOpen: boolean;
  gameContext: ChatGameContext | null;
  open: (gameContext?: ChatGameContext) => void;
  close: () => void;
  setGameContext: (gameContext: ChatGameContext) => void;
  clearGameContext: () => void;
}

export const useChatPanelStore = create<ChatPanelState>(set => ({
  isOpen: false,
  gameContext: null,
  open: gameContext =>
    set(state => ({
      isOpen: true,
      gameContext: gameContext ?? state.gameContext,
    })),
  close: () => set({ isOpen: false }),
  setGameContext: gameContext => set({ gameContext }),
  clearGameContext: () => set({ gameContext: null }),
}));
