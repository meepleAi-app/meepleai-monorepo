import { describe, expect, it } from 'vitest';

import {
  type SessionListItem,
  type SessionStatusFilter,
  type SessionViewMode,
  applySearchFilter,
  applyStatusFilter,
  parseStatusFilter,
  parseViewMode,
  transformLiveSessionsToItems,
} from '../sessions-filters';

import type { LiveSessionSummaryDto } from '@/lib/api/schemas/live-sessions.schemas';

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

function makeSession(
  overrides: Partial<SessionListItem> & Pick<SessionListItem, 'id' | 'gameName' | 'status'>
): SessionListItem {
  return {
    liveSessionId: null,
    date: '23 apr 2026',
    when: '2 giorni fa',
    duration: '1h 24m',
    outcome: null,
    playerCount: 2,
    scores: [],
    hasChat: false,
    ...overrides,
  };
}

const WINGSPAN_COMPLETED = makeSession({
  id: 's1',
  gameName: 'Wingspan',
  status: 'completed',
  outcome: 'won',
});
const AZUL_COMPLETED = makeSession({
  id: 's2',
  gameName: 'Azul',
  status: 'completed',
  outcome: 'lost',
});
const BRASS_INPROGRESS = makeSession({
  id: 's3',
  gameName: 'Brass: Birmingham',
  status: 'inprogress',
  outcome: null,
});
const WINGSPAN_PAUSED = makeSession({
  id: 's4',
  gameName: 'Wingspan',
  status: 'paused',
  outcome: null,
  paused: true,
});
const WONDERS_ABANDONED = makeSession({
  id: 's5',
  gameName: '7 Wonders',
  status: 'abandoned',
  outcome: null,
});

const ALL_ITEMS: ReadonlyArray<SessionListItem> = [
  WINGSPAN_COMPLETED,
  AZUL_COMPLETED,
  BRASS_INPROGRESS,
  WINGSPAN_PAUSED,
  WONDERS_ABANDONED,
];

// ---------------------------------------------------------------------------
// applyStatusFilter
// ---------------------------------------------------------------------------

describe('applyStatusFilter', () => {
  it("returns the same reference when filter='all'", () => {
    const result = applyStatusFilter(ALL_ITEMS, 'all');
    expect(result).toBe(ALL_ITEMS);
    expect(result).toHaveLength(5);
  });

  it("filter='active' returns inprogress + paused sessions only", () => {
    const result = applyStatusFilter(ALL_ITEMS, 'active');
    expect(result).toHaveLength(2);
    const statuses = result.map(s => s.status);
    expect(statuses).toContain('inprogress');
    expect(statuses).toContain('paused');
    expect(statuses).not.toContain('completed');
    expect(statuses).not.toContain('abandoned');
  });

  it("filter='completed' returns only completed sessions", () => {
    const result = applyStatusFilter(ALL_ITEMS, 'completed');
    expect(result).toHaveLength(2);
    result.forEach(s => expect(s.status).toBe('completed'));
  });

  it("filter='abandoned' returns only abandoned sessions", () => {
    const result = applyStatusFilter(ALL_ITEMS, 'abandoned');
    expect(result).toHaveLength(1);
    expect(result[0].id).toBe('s5');
  });

  it("filter='active' returns empty when no active sessions exist", () => {
    const completedOnly: ReadonlyArray<SessionListItem> = [WINGSPAN_COMPLETED, AZUL_COMPLETED];
    const result = applyStatusFilter(completedOnly, 'active');
    expect(result).toHaveLength(0);
  });

  it("filter='completed' returns empty when no completed sessions", () => {
    const activeOnly: ReadonlyArray<SessionListItem> = [BRASS_INPROGRESS, WINGSPAN_PAUSED];
    const result = applyStatusFilter(activeOnly, 'completed');
    expect(result).toHaveLength(0);
  });

  it('handles empty input array gracefully', () => {
    const result = applyStatusFilter([], 'active');
    expect(result).toHaveLength(0);
  });

  it("filter='all' on empty array returns empty array", () => {
    const result = applyStatusFilter([], 'all');
    expect(result).toHaveLength(0);
  });
});

// ---------------------------------------------------------------------------
// applySearchFilter
// ---------------------------------------------------------------------------

describe('applySearchFilter', () => {
  it('returns same reference when query is empty string', () => {
    const result = applySearchFilter(ALL_ITEMS, '');
    expect(result).toBe(ALL_ITEMS);
  });

  it('returns same reference when query is whitespace only', () => {
    const result = applySearchFilter(ALL_ITEMS, '   ');
    expect(result).toBe(ALL_ITEMS);
  });

  it('matches gameName substring case-insensitively', () => {
    const result = applySearchFilter(ALL_ITEMS, 'WING');
    expect(result).toHaveLength(2); // Wingspan completed + Wingspan paused
    result.forEach(s => expect(s.gameName).toBe('Wingspan'));
  });

  it('matches partial gameName for multi-word game names', () => {
    const result = applySearchFilter(ALL_ITEMS, 'brass');
    expect(result).toHaveLength(1);
    expect(result[0].gameName).toBe('Brass: Birmingham');
  });

  it('returns empty array when search matches nothing', () => {
    const result = applySearchFilter(ALL_ITEMS, 'Catan');
    expect(result).toHaveLength(0);
  });

  it('trims leading/trailing whitespace before matching', () => {
    const result = applySearchFilter(ALL_ITEMS, '  Azul  ');
    expect(result).toHaveLength(1);
    expect(result[0].gameName).toBe('Azul');
  });
});

// ---------------------------------------------------------------------------
// parseStatusFilter
// ---------------------------------------------------------------------------

describe('parseStatusFilter', () => {
  it("returns 'all' for null input", () => {
    expect(parseStatusFilter(null)).toBe('all');
  });

  it("returns 'all' for undefined input", () => {
    expect(parseStatusFilter(undefined)).toBe('all');
  });

  it("returns 'all' for empty string", () => {
    expect(parseStatusFilter('')).toBe('all');
  });

  it("returns 'all' for invalid value", () => {
    expect(parseStatusFilter('invalid')).toBe('all');
  });

  it("returns 'all' for valid 'all' value", () => {
    expect(parseStatusFilter('all')).toBe('all');
  });

  it("returns 'active' for valid 'active' value", () => {
    expect(parseStatusFilter('active')).toBe('active');
  });

  it("returns 'completed' for valid 'completed' value", () => {
    expect(parseStatusFilter('completed')).toBe('completed');
  });

  it("returns 'abandoned' for valid 'abandoned' value", () => {
    expect(parseStatusFilter('abandoned')).toBe('abandoned');
  });
});

// ---------------------------------------------------------------------------
// parseViewMode
// ---------------------------------------------------------------------------

describe('parseViewMode', () => {
  it("returns 'list' for null input (default)", () => {
    expect(parseViewMode(null)).toBe('list');
  });

  it("returns 'list' for undefined input", () => {
    expect(parseViewMode(undefined)).toBe('list');
  });

  it("returns 'list' for empty string", () => {
    expect(parseViewMode('')).toBe('list');
  });

  it("returns 'list' for invalid value", () => {
    expect(parseViewMode('table')).toBe('list');
  });

  it("returns 'list' for explicit 'list' value", () => {
    expect(parseViewMode('list')).toBe('list');
  });

  it("returns 'grid' for valid 'grid' value", () => {
    expect(parseViewMode('grid')).toBe('grid');
  });
});

// ---------------------------------------------------------------------------
// SessionStatusFilter type validation (structural)
// ---------------------------------------------------------------------------

describe('SessionStatusFilter type', () => {
  it('accepts all valid status filter values', () => {
    const filters: SessionStatusFilter[] = ['all', 'active', 'completed', 'abandoned'];
    filters.forEach(f => {
      expect(() => applyStatusFilter(ALL_ITEMS, f)).not.toThrow();
    });
  });
});

// ---------------------------------------------------------------------------
// SessionViewMode type validation (structural)
// ---------------------------------------------------------------------------

describe('SessionViewMode type', () => {
  it('accepts both valid view mode values', () => {
    const modes: SessionViewMode[] = ['list', 'grid'];
    modes.forEach(m => {
      expect(parseViewMode(m)).toBe(m);
    });
  });
});

// ---------------------------------------------------------------------------
// transformLiveSessionsToItems — #4755: «Le tue partite» elenca le partite live
// ---------------------------------------------------------------------------

// La pagina leggeva le GameSession compagne (`GET /sessions/active`): solo le partite su un gioco
// già avviate, col GUID del gioco come titolo. Ora legge `GET /live-sessions/active`.
describe('transformLiveSessionsToItems — #4755', () => {
  const live: LiveSessionSummaryDto = {
    id: 'live-1',
    sessionCode: 'ABC123',
    gameName: 'Brass: Birmingham',
    gameSlug: 'brass-birmingham',
    status: 'InProgress',
    playerCount: 3,
    currentTurnIndex: 4,
    createdAt: '2026-04-20T19:00:00Z',
    updatedAt: '2026-04-20T20:00:00Z',
    lastSavedAt: null,
  };

  it('names the game after the live session, and its id is the one the session pages live under', () => {
    const [item] = transformLiveSessionsToItems([live]);
    expect(item?.id).toBe('live-1');
    expect(item?.liveSessionId).toBe('live-1');
    expect(item?.gameName).toBe('Brass: Birmingham');
    expect(item?.playerCount).toBe(3);
  });

  it('keeps the name of a game played under a free name, which has no GameSession', () => {
    const [item] = transformLiveSessionsToItems([{ ...live, gameName: 'Partita al bar' }]);
    expect(item?.gameName).toBe('Partita al bar');
  });

  it('a paused game is paused, a game being set up or played is in progress', () => {
    const statuses = (['Paused', 'InProgress', 'Setup', 'Created'] as const).map(
      status => transformLiveSessionsToItems([{ ...live, status }])[0]?.status
    );
    expect(statuses).toEqual(['paused', 'inprogress', 'inprogress', 'inprogress']);
    expect(transformLiveSessionsToItems([{ ...live, status: 'Paused' }])[0]?.paused).toBe(true);
  });

  it('has no outcome, no scores and no duration: the summary does not carry them', () => {
    const [item] = transformLiveSessionsToItems([live]);
    expect(item?.outcome).toBeNull();
    expect(item?.scores).toEqual([]);
    expect(item?.duration).toBeUndefined();
  });

  it('lets the search run over the names of the live games', () => {
    const items = transformLiveSessionsToItems([
      live,
      { ...live, id: 'live-2', gameName: 'Wingspan' },
    ]);
    expect(applySearchFilter(items, 'wing').map(s => s.id)).toEqual(['live-2']);
  });
});
