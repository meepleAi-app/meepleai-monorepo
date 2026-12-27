/**
 * Pure helpers for the /sessions v2 surface (Wave D.1).
 *
 * Mirrors the lib/players/players-filters.ts pattern from Wave 4 D1 — no React,
 * no API client, exclusively transforms over SessionListItem so it stays
 * unit-testable in isolation.
 *
 * #4755: the rows are the user's live games, `LiveSessionSummaryDto` from
 * `GET /live-sessions/active` (id, gameName, status, playerCount, createdAt, updatedAt…). The page
 * read the companion `GameSession`s before, which exist only for a game on a catalog or private
 * game, and only once started: a free-name game never showed, and the title was the game's id.
 * The summary carries no scores, outcome or duration.
 *
 * Note on 'active' filter: in the mockup, the filter chips use 'inprogress'
 * (live/paused) vs 'completed' vs 'abandoned'. Our SessionStatusFilter uses
 * those same values for consistency with the mockup; 'active' is treated as a
 * filter-level alias covering both 'inprogress' and 'paused' statuses.
 */

import type { LiveSessionSummaryDto } from '../api/schemas/live-sessions.schemas';

/** Display-ready status values aligned with mockup filter chips. */
export type SessionStatusFilter = 'all' | 'active' | 'completed' | 'abandoned';

/** View mode toggle: list (default) or grid. */
export type SessionViewMode = 'list' | 'grid';

/** Score entry for a single player within a session. */
export interface SessionScoreEntry {
  readonly name: string;
  readonly score: number;
  readonly winner?: boolean;
  readonly note?: string;
}

/**
 * A single row in the /sessions list — display-ready shape derived from a live game summary.
 *
 * Status vocabulary:
 *   'inprogress' = InProgress (live)
 *   'paused'     = Paused
 *   'completed'  = Completed (endedAt present, has outcome)
 *   'abandoned'  = Abandoned
 */
export interface SessionListItem {
  /** Row id. */
  readonly id: string;
  /**
   * Id of the LiveGameSession the session's pages live under, `/sessions/{liveSessionId}` (#4156
   * D4); `null` means the row has no detail page. For a live game it is the row's own id.
   */
  readonly liveSessionId: string | null;
  /** The game's name, or the free name the game was started under. */
  readonly gameName: string;
  /** Formatted display date, e.g. "23 apr 2026". */
  readonly date: string;
  /** Relative time label, e.g. "2 giorni fa". */
  readonly when: string;
  /** Formatted duration string, e.g. "1h 24m". Absent when unknown: a live summary has none (#4755). */
  readonly duration?: string;
  /** Client-side status vocabulary. */
  readonly status: 'inprogress' | 'paused' | 'completed' | 'abandoned';
  /** Session outcome (null for non-completed). */
  readonly outcome: 'won' | 'lost' | 'tie' | null;
  /** Number of players. */
  readonly playerCount: number;
  /** Player scores (may be empty for in-progress sessions with no scoring yet). */
  readonly scores: ReadonlyArray<SessionScoreEntry>;
  /** Whether any chat messages exist for this session. */
  readonly hasChat: boolean;
  /** Chat message count (present when hasChat=true). */
  readonly chatCount?: number;
  /** Current turn display string, e.g. "12/18" (present for inprogress). */
  readonly turn?: string;
  /** True when status='paused'. */
  readonly paused?: boolean;
}

/**
 * Transforms the user's live games (`GET /live-sessions/active`, #4755) to SessionListItem[].
 *
 * The row's id is the live session's, and so is `liveSessionId`: `/sessions/{id}` sends a game in
 * progress on to its live page. `Created` and `Setup` read as in progress, as `Setup` did on the
 * old list. The summary has no scores, outcome or duration, so the row has none.
 */
export function transformLiveSessionsToItems(
  sessions: ReadonlyArray<LiveSessionSummaryDto>
): ReadonlyArray<SessionListItem> {
  return sessions.map(dto => {
    const status = mapLiveStatus(dto.status);
    return {
      id: dto.id,
      liveSessionId: dto.id,
      gameName: dto.gameName,
      date: formatDate(dto.createdAt),
      when: formatRelativeTime(dto.updatedAt),
      status,
      outcome: null,
      playerCount: dto.playerCount,
      scores: [],
      hasChat: false,
      paused: status === 'paused',
    } satisfies SessionListItem;
  });
}

// ---------------------------------------------------------------------------
// Internal helpers
// ---------------------------------------------------------------------------

/** Maps a live session status to SessionListItem.status vocabulary. */
function mapLiveStatus(status: LiveSessionSummaryDto['status']): SessionListItem['status'] {
  if (status === 'Paused') return 'paused';
  if (status === 'Completed') return 'completed';
  return 'inprogress';
}

/** Formats an ISO date string to a human-readable display date in it-IT locale. */
export function formatDate(isoString: string): string {
  try {
    return new Date(isoString).toLocaleDateString('it-IT', {
      day: 'numeric',
      month: 'short',
      year: 'numeric',
    });
  } catch {
    return isoString;
  }
}

/** Returns a human-readable relative time label (simple version for fixtures). */
export function formatRelativeTime(isoString: string): string {
  try {
    const now = Date.now();
    const then = new Date(isoString).getTime();
    const diffMs = now - then;
    const diffDays = Math.floor(diffMs / (1000 * 60 * 60 * 24));
    if (diffDays === 0) return 'oggi';
    if (diffDays === 1) return 'ieri';
    if (diffDays < 7) return `${diffDays} giorni fa`;
    if (diffDays < 14) return '1 settimana fa';
    if (diffDays < 30) return `${Math.floor(diffDays / 7)} settimane fa`;
    if (diffDays < 60) return '1 mese fa';
    return `${Math.floor(diffDays / 30)} mesi fa`;
  } catch {
    return '';
  }
}

// ---------------------------------------------------------------------------
// Filter functions
// ---------------------------------------------------------------------------

/**
 * Applies a SessionStatusFilter to a list of SessionListItem rows.
 * 'all' returns the full list (same reference).
 * 'active' matches both 'inprogress' and 'paused' statuses.
 */
export function applyStatusFilter(
  items: ReadonlyArray<SessionListItem>,
  filter: SessionStatusFilter
): ReadonlyArray<SessionListItem> {
  if (filter === 'all') return items;
  if (filter === 'active') {
    return items.filter(s => s.status === 'inprogress' || s.status === 'paused');
  }
  if (filter === 'completed') {
    return items.filter(s => s.status === 'completed');
  }
  if (filter === 'abandoned') {
    return items.filter(s => s.status === 'abandoned');
  }
  return items;
}

/**
 * Applies a case-insensitive search filter on gameName.
 * Returns the same reference when query is empty or whitespace.
 */
export function applySearchFilter(
  items: ReadonlyArray<SessionListItem>,
  query: string
): ReadonlyArray<SessionListItem> {
  const q = query.trim().toLowerCase();
  if (q === '') return items;
  return items.filter(s => s.gameName.toLowerCase().includes(q));
}

// ---------------------------------------------------------------------------
// URL param parsers
// ---------------------------------------------------------------------------

/** Parses a raw URL param string into a SessionStatusFilter (default: 'all'). */
export function parseStatusFilter(raw: string | null | undefined): SessionStatusFilter {
  const valid: SessionStatusFilter[] = ['all', 'active', 'completed', 'abandoned'];
  if (raw && valid.includes(raw as SessionStatusFilter)) {
    return raw as SessionStatusFilter;
  }
  return 'all';
}

/** Parses a raw URL param string into a SessionViewMode (default: 'list'). */
export function parseViewMode(raw: string | null | undefined): SessionViewMode {
  if (raw === 'grid') return 'grid';
  return 'list';
}
