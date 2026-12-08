/* eslint-disable local/no-hardcoded-color-utility -- text-white / button color on style-prop colored bg or entity-colored CTA; mockup .e-bg pattern. DS-12 will introduce primitives encoding bg via className. */
'use client';

import { SafeImg } from '@/components/ui/data-display/safe-img';
import type { ChatKbStatus } from '@/lib/stores/chat-panel-store';
import { cn } from '@/lib/utils';

import { kbStatusLabel } from './kbPanelStatus';

export interface ChatRecentItem {
  id: string;
  emoji: string;
  title: string;
  timestamp: string;
  active?: boolean;
}

export interface ChatKbGame {
  id: string;
  name: string;
  status: ChatKbStatus;
  imageUrl?: string;
}

interface ChatSidebarProps {
  chats: ChatRecentItem[];
  kbGames: ChatKbGame[];
  onNewChat: () => void;
  onSelectChat: (chatId: string) => void;
  onSelectGame: (gameId: string) => void;
  /**
   * True when the library has more games than the page the list was built from (#4187): the
   * KB filter runs on that page, so a game with a ready KB may be missing, and the list says so.
   */
  kbGamesTruncated?: boolean;
}

// #5248: green only for a KB that answers; grey for one with no index, one not found, one not read yet.
const STATUS_COLORS: Record<ChatKbGame['status'], string> = {
  ready: 'hsl(140 60% 45%)',
  indexing: 'hsl(38 92% 50%)',
  failed: 'hsl(0 70% 55%)',
  'no-index': 'hsl(30 8% 60%)',
  unknown: 'hsl(30 8% 60%)',
  loading: 'hsl(30 8% 78%)',
};

export function ChatSidebar({
  chats,
  kbGames,
  onNewChat,
  onSelectChat,
  onSelectGame,
  kbGamesTruncated = false,
}: ChatSidebarProps) {
  return (
    <aside className="flex w-[220px] flex-shrink-0 flex-col gap-1 overflow-y-auto border-r border-[var(--border)] bg-[rgba(255,252,248,0.5)] px-2.5 py-3.5">
      <button
        type="button"
        onClick={onNewChat}
        className="mb-2.5 flex items-center justify-center gap-2 rounded-[10px] px-3.5 py-2.5 font-nunito text-[0.8rem] font-extrabold text-white transition-all hover:-translate-y-px"
        style={{
          background: 'linear-gradient(135deg, hsl(220 80% 58%), hsl(220 80% 42%))',
          boxShadow: '0 2px 8px hsla(220, 80%, 55%, 0.3)',
        }}
      >
        ＋ Nuova chat
      </button>

      <div className="mt-2 px-2.5 pb-1 text-[0.64rem] font-extrabold uppercase tracking-wider text-[var(--text-muted)]">
        ▾ Chat recenti
      </div>
      {chats.map(chat => (
        <button
          key={chat.id}
          type="button"
          onClick={() => onSelectChat(chat.id)}
          className={cn(
            'relative flex items-start gap-2.5 rounded-[10px] px-2.5 py-2.5 text-left transition-all',
            chat.active
              ? 'bg-[hsla(220,80%,55%,0.08)] shadow-[inset_0_0_0_1px_hsla(220,80%,55%,0.2)]'
              : 'hover:bg-[var(--bg-card)]'
          )}
        >
          {chat.active && (
            <span
              aria-hidden
              className="absolute left-0 top-2.5 bottom-2.5 w-[3px] rounded-r"
              style={{ background: 'hsl(220 80% 55%)' }}
            />
          )}
          <span aria-hidden className="flex-shrink-0 text-[15px] leading-tight">
            {chat.emoji}
          </span>
          <div className="min-w-0 flex-1">
            <div className="truncate font-quicksand text-[0.76rem] font-bold leading-tight text-[var(--text)]">
              {chat.title}
            </div>
            <div className="mt-0.5 text-[0.66rem] text-[var(--text-muted)]">{chat.timestamp}</div>
          </div>
        </button>
      ))}

      <div className="mt-4 px-2.5 pb-1 text-[0.64rem] font-extrabold uppercase tracking-wider text-[var(--text-muted)]">
        ▾ Giochi con KB
      </div>
      {kbGames.map(game => (
        <button
          key={game.id}
          type="button"
          onClick={() => onSelectGame(game.id)}
          className="flex items-center gap-2.5 rounded-[9px] px-2.5 py-1.5 text-left transition-all hover:bg-[var(--bg-card)]"
        >
          <div
            aria-hidden
            className="flex h-[26px] w-[26px] flex-shrink-0 items-center justify-center overflow-hidden rounded-md"
            style={{
              background: 'linear-gradient(135deg, hsl(25 75% 78%), hsl(25 80% 55%))',
            }}
          >
            <SafeImg
              src={game.imageUrl}
              alt=""
              className="h-full w-full object-cover"
              fallback={<span className="text-[11px]">🎲</span>}
            />
          </div>
          <span className="min-w-0 flex-1 truncate font-nunito text-[0.74rem] font-bold text-[var(--text)]">
            {game.name}
          </span>
          <span
            aria-hidden="true"
            title={kbStatusLabel(game.status)}
            data-kb-status={game.status}
            className={cn(
              'h-[7px] w-[7px] flex-shrink-0 rounded-full',
              (game.status === 'indexing' || game.status === 'loading') && 'animate-pulse'
            )}
            style={{ background: STATUS_COLORS[game.status] }}
          />
        </button>
      ))}
      {kbGamesTruncated && (
        <p className="px-2.5 pt-1 font-nunito text-[0.66rem] text-[var(--text-muted)]">
          La libreria ha altri giochi: cerca nella tendina in alto.
        </p>
      )}
    </aside>
  );
}
