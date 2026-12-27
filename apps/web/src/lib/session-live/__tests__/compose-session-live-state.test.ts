/**
 * Tests for composeSessionLiveState (Wave D.2, Issue #750)
 *
 * Validates:
 * - Initial DTO → base state conversion
 * - Each of 12 event types → expected state transition
 * - Player-leave marks offline (does NOT remove player)
 * - Heartbeat is a no-op
 * - Multiple sequential events accumulate correctly
 * - #5592: a session:score carries one cell, so the roster keeps the backend's totalScore
 *
 * Foundation schema (Issue #746): SessionEvent is flat-field, NO id/payload wrapper.
 * Idempotency (dedup by SSE envelope ID) is handled by useSessionLiveStream, not here.
 */

import { describe, expect, it } from 'vitest';

import { DELETED_AUTHOR_LABEL } from '@/lib/constants/deleted-author';

import type { SessionEvent } from '../sse-events';
import { composeSessionLiveState, UNKNOWN_AUTHOR_LABEL } from '../compose-session-live-state';
import type { InitialSessionData } from '../compose-session-live-state';
import { parseSseEvent } from '../parse-sse-event';

// ============================================================================
// Fixtures
// ============================================================================

const PLAYER_ALICE = {
  id: 'p-alice',
  displayName: 'Alice',
  role: 'Player',
  totalScore: 10,
  isActive: true,
};

const PLAYER_BOB = {
  id: 'p-bob',
  displayName: 'Bob',
  role: 'Player',
  totalScore: 5,
  isActive: true,
};

const BASE_SESSION: InitialSessionData = {
  status: 'InProgress',
  currentTurnIndex: 2,
  currentTurnPlayerId: 'p-alice',
  players: [PLAYER_ALICE, PLAYER_BOB],
};

const TS = '2026-01-01T10:00:00Z';

function makeScoreEvent(
  participantId: string,
  score: number
): Extract<SessionEvent, { type: 'session:score' }> {
  return {
    type: 'session:score',
    sessionId: 'sess-1',
    participantId,
    score,
    updatedBy: participantId,
    timestamp: TS,
  };
}

// ============================================================================
// Base state conversion
// ============================================================================

describe('composeSessionLiveState — initial DTO → base state', () => {
  it('converts players correctly', () => {
    const state = composeSessionLiveState(BASE_SESSION, []);
    expect(state.players).toHaveLength(2);
    const alice = state.players.find(p => p.id === 'p-alice');
    expect(alice?.name).toBe('Alice');
    expect(alice?.score).toBe(10);
    expect(alice?.role).toBe('Player');
    expect(alice?.isOnline).toBe(true);
  });

  // #5368: a seat proposed to an account is a guest until the account accepts; the roster has to know.
  it('carries a seat awaiting confirmation, and adds nothing to the others', () => {
    const state = composeSessionLiveState(
      { ...BASE_SESSION, players: [PLAYER_ALICE, { ...PLAYER_BOB, awaitingConfirmation: true }] },
      []
    );

    expect(state.players.find(p => p.id === 'p-bob')?.awaitingConfirmation).toBe(true);
    expect(state.players.find(p => p.id === 'p-alice')).not.toHaveProperty('awaitingConfirmation');
  });

  it('maps status InProgress', () => {
    const state = composeSessionLiveState(BASE_SESSION, []);
    expect(state.status).toBe('InProgress');
  });

  it('maps status Paused', () => {
    const state = composeSessionLiveState({ ...BASE_SESSION, status: 'Paused' }, []);
    expect(state.status).toBe('Paused');
  });

  it('defaults status to Setup for unknown values', () => {
    const state = composeSessionLiveState({ ...BASE_SESSION, status: 'Created' }, []);
    expect(state.status).toBe('Setup');
  });

  it('maps currentTurnIndex → currentTurn', () => {
    const state = composeSessionLiveState(BASE_SESSION, []);
    expect(state.currentTurn).toBe(2);
  });

  it('maps currentTurnPlayerId → activePlayerId', () => {
    const state = composeSessionLiveState(BASE_SESSION, []);
    expect(state.activePlayerId).toBe('p-alice');
  });

  it('empty players → empty array', () => {
    const state = composeSessionLiveState({ status: 'InProgress' }, []);
    expect(state.players).toHaveLength(0);
  });

  it('empty events → empty actionLog', () => {
    const state = composeSessionLiveState(BASE_SESSION, []);
    expect(state.actionLog).toHaveLength(0);
  });

  it('accepts fixture-style currentTurn field directly', () => {
    const state = composeSessionLiveState({ currentTurn: 7, totalTurns: 20 }, []);
    expect(state.currentTurn).toBe(7);
    expect(state.totalTurns).toBe(20);
  });

  it('normalizes player.name fallback for displayName', () => {
    const state = composeSessionLiveState(
      { players: [{ id: 'p1', name: 'Direct Name', totalScore: 0 }] },
      []
    );
    expect(state.players[0].name).toBe('Direct Name');
  });

  it('uses player.score when totalScore absent', () => {
    const state = composeSessionLiveState(
      { players: [{ id: 'p1', displayName: 'P1', score: 33 }] },
      []
    );
    expect(state.players[0].score).toBe(33);
  });
});

// ============================================================================
// session:score
// ============================================================================

// #5592: the event says which cell was written and its value, not the player's total. The total is the
// backend's (ADR-089): the roster keeps the DTO's `totalScore`, and the view refetches the session on the event.
describe('composeSessionLiveState — session:score', () => {
  it('the cell the backend sends does not become the total: Marco has 50, not the 10 just written', () => {
    // The payload `LiveSessionStreamForwarder` broadcasts, through the real parser.
    const event = parseSseEvent(
      'session:score',
      JSON.stringify({ playerId: 'p-alice', round: 3, dimension: 'punti', value: 10 }),
      'sess-1'
    );
    expect(event?.type).toBe('session:score');

    const state = composeSessionLiveState(
      { ...BASE_SESSION, players: [{ ...PLAYER_ALICE, totalScore: 50 }, PLAYER_BOB] },
      [event!]
    );

    expect(state.players.find(p => p.id === 'p-alice')?.score).toBe(50);
  });

  it('a refetched session is not overwritten by the events already received', () => {
    const events = [makeScoreEvent('p-alice', 20), makeScoreEvent('p-alice', 35)];

    const before = composeSessionLiveState(BASE_SESSION, events);
    const refetched = composeSessionLiveState(
      { ...BASE_SESSION, players: [{ ...PLAYER_ALICE, totalScore: 65 }, PLAYER_BOB] },
      events
    );

    expect(before.players.find(p => p.id === 'p-alice')?.score).toBe(10);
    expect(refetched.players.find(p => p.id === 'p-alice')?.score).toBe(65);
  });

  it('does not affect other players', () => {
    const state = composeSessionLiveState(BASE_SESSION, [makeScoreEvent('p-alice', 99)]);
    const bob = state.players.find(p => p.id === 'p-bob');
    expect(bob?.score).toBe(5); // unchanged
  });

  it('handles unknown participantId gracefully (no crash, no new player)', () => {
    const state = composeSessionLiveState(BASE_SESSION, [makeScoreEvent('p-unknown', 1)]);
    expect(state.players).toHaveLength(2); // no new player added
  });
});

// ============================================================================
// session:turn
// ============================================================================

describe('composeSessionLiveState — session:turn', () => {
  it('updates activePlayerId and currentTurn', () => {
    const event: Extract<SessionEvent, { type: 'session:turn' }> = {
      type: 'session:turn',
      sessionId: 'sess-1',
      turnNumber: 5,
      activePlayerId: 'p-bob',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.currentTurn).toBe(5);
    expect(state.activePlayerId).toBe('p-bob');
  });
});

// ============================================================================
// session:player-join
// ============================================================================

describe('composeSessionLiveState — session:player-join', () => {
  it('appends new player with score 0', () => {
    const event: Extract<SessionEvent, { type: 'session:player-join' }> = {
      type: 'session:player-join',
      sessionId: 'sess-1',
      participantId: 'p-carol',
      playerName: 'Carol',
      role: 'Player',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.players).toHaveLength(3);
    const carol = state.players.find(p => p.id === 'p-carol');
    expect(carol?.name).toBe('Carol');
    expect(carol?.score).toBe(0);
    expect(carol?.isOnline).toBe(true);
  });

  it('marks existing player online (idempotent join)', () => {
    const event: Extract<SessionEvent, { type: 'session:player-join' }> = {
      type: 'session:player-join',
      sessionId: 'sess-1',
      participantId: 'p-alice',
      playerName: 'Alice',
      role: 'Player',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.players).toHaveLength(2); // no duplicate
    const alice = state.players.find(p => p.id === 'p-alice');
    expect(alice?.isOnline).toBe(true);
  });

  it('Host role is preserved on join', () => {
    const event: Extract<SessionEvent, { type: 'session:player-join' }> = {
      type: 'session:player-join',
      sessionId: 'sess-1',
      participantId: 'p-host',
      playerName: 'Host',
      role: 'Host',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    const host = state.players.find(p => p.id === 'p-host');
    expect(host?.role).toBe('Host');
  });
});

// ============================================================================
// session:player-leave
// ============================================================================

describe('composeSessionLiveState — session:player-leave', () => {
  it('marks player offline, does NOT remove', () => {
    const event: Extract<SessionEvent, { type: 'session:player-leave' }> = {
      type: 'session:player-leave',
      sessionId: 'sess-1',
      participantId: 'p-bob',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.players).toHaveLength(2); // still 2
    const bob = state.players.find(p => p.id === 'p-bob');
    expect(bob?.isOnline).toBe(false);
  });

  it('does not affect other players online status', () => {
    const event: Extract<SessionEvent, { type: 'session:player-leave' }> = {
      type: 'session:player-leave',
      sessionId: 'sess-1',
      participantId: 'p-bob',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    const alice = state.players.find(p => p.id === 'p-alice');
    expect(alice?.isOnline).toBe(true);
  });

  it('join then leave → player is offline', () => {
    const join: Extract<SessionEvent, { type: 'session:player-join' }> = {
      type: 'session:player-join',
      sessionId: 'sess-1',
      participantId: 'p-carol',
      playerName: 'Carol',
      role: 'Player',
      timestamp: TS,
    };
    const leave: Extract<SessionEvent, { type: 'session:player-leave' }> = {
      type: 'session:player-leave',
      sessionId: 'sess-1',
      participantId: 'p-carol',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [join, leave]);
    const carol = state.players.find(p => p.id === 'p-carol');
    expect(carol?.isOnline).toBe(false);
    expect(state.players).toHaveLength(3); // still present
  });
});

// ============================================================================
// session:role-change
// ============================================================================

describe('composeSessionLiveState — session:role-change', () => {
  it('updates only target player role', () => {
    const event: Extract<SessionEvent, { type: 'session:role-change' }> = {
      type: 'session:role-change',
      sessionId: 'sess-1',
      participantId: 'p-alice',
      oldRole: 'Player',
      newRole: 'Host',
      assignedBy: 'p-alice',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    const alice = state.players.find(p => p.id === 'p-alice');
    expect(alice?.role).toBe('Host');
    const bob = state.players.find(p => p.id === 'p-bob');
    expect(bob?.role).toBe('Player'); // unchanged
  });

  it('role-change to Spectator is preserved', () => {
    const event: Extract<SessionEvent, { type: 'session:role-change' }> = {
      type: 'session:role-change',
      sessionId: 'sess-1',
      participantId: 'p-bob',
      oldRole: 'Player',
      newRole: 'Spectator',
      assignedBy: 'p-alice',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.players.find(p => p.id === 'p-bob')?.role).toBe('Spectator');
  });
});

// ============================================================================
// session:pause / session:resume
// ============================================================================

describe('composeSessionLiveState — session:pause / session:resume', () => {
  it('pause sets status to Paused', () => {
    const event: Extract<SessionEvent, { type: 'session:pause' }> = {
      type: 'session:pause',
      sessionId: 'sess-1',
      pausedBy: 'host-1',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.status).toBe('Paused');
  });

  it('resume sets status to InProgress', () => {
    const paused = { ...BASE_SESSION, status: 'Paused' };
    const event: Extract<SessionEvent, { type: 'session:resume' }> = {
      type: 'session:resume',
      sessionId: 'sess-1',
      resumedBy: 'host-1',
      timestamp: TS,
    };
    const state = composeSessionLiveState(paused, [event]);
    expect(state.status).toBe('InProgress');
  });

  it('pause then resume restores InProgress', () => {
    const pause: Extract<SessionEvent, { type: 'session:pause' }> = {
      type: 'session:pause',
      sessionId: 'sess-1',
      pausedBy: 'host-1',
      timestamp: TS,
    };
    const resume: Extract<SessionEvent, { type: 'session:resume' }> = {
      type: 'session:resume',
      sessionId: 'sess-1',
      resumedBy: 'host-1',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [pause, resume]);
    expect(state.status).toBe('InProgress');
  });
});

// ============================================================================
// session:endgame
// ============================================================================

describe('composeSessionLiveState — session:endgame', () => {
  it('sets status to Paused (final state)', () => {
    const event: Extract<SessionEvent, { type: 'session:endgame' }> = {
      type: 'session:endgame',
      sessionId: 'sess-1',
      finalScores: [],
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.status).toBe('Paused');
  });

  it('applies final scores when provided', () => {
    const event: Extract<SessionEvent, { type: 'session:endgame' }> = {
      type: 'session:endgame',
      sessionId: 'sess-1',
      finalScores: [
        { participantId: 'p-alice', score: 150, winner: true },
        { participantId: 'p-bob', score: 90, winner: false },
      ],
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.players.find(p => p.id === 'p-alice')?.score).toBe(150);
    expect(state.players.find(p => p.id === 'p-bob')?.score).toBe(90);
  });

  it('does not crash on empty finalScores', () => {
    const event: Extract<SessionEvent, { type: 'session:endgame' }> = {
      type: 'session:endgame',
      sessionId: 'sess-1',
      finalScores: [],
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.players).toHaveLength(2);
    expect(state.status).toBe('Paused');
  });
});

// ============================================================================
// session:chat
// ============================================================================

describe('composeSessionLiveState — session:chat', () => {
  it('appends chat entry to actionLog with type=chat', () => {
    const event: Extract<SessionEvent, { type: 'session:chat' }> = {
      type: 'session:chat',
      sessionId: 'sess-1',
      messageId: 'msg-1',
      senderId: 'p-alice',
      content: 'Hello!',
      visibility: 'shared',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.actionLog).toHaveLength(1);
    expect(state.actionLog[0].type).toBe('chat');
    expect(state.actionLog[0].content).toBe('Hello!');
    expect(state.actionLog[0].id).toBe('msg-1');
  });

  it('two chat messages → actionLog length 2', () => {
    const makeChat = (
      id: string,
      content: string
    ): Extract<SessionEvent, { type: 'session:chat' }> => ({
      type: 'session:chat',
      sessionId: 'sess-1',
      messageId: id,
      senderId: 'p-alice',
      content,
      visibility: 'shared',
      timestamp: TS,
    });
    const state = composeSessionLiveState(BASE_SESSION, [
      makeChat('m1', 'Hi'),
      makeChat('m2', 'Bye'),
    ]);
    expect(state.actionLog).toHaveLength(2);
  });

  it('propagates citations[] from session:chat into the LiveLogEntry (#2564 AC-SSE-4)', () => {
    const event: Extract<SessionEvent, { type: 'session:chat' }> = {
      type: 'session:chat',
      sessionId: 'sess-1',
      messageId: 'msg-cited',
      senderId: 'agent',
      content: 'Per il setup vedi le regole.',
      visibility: 'shared',
      timestamp: TS,
      citations: [
        { page: 3, source: 'Setup', snippet: 'Place the board...' },
        { page: 7, source: 'Combat' },
      ],
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.actionLog).toHaveLength(1);
    expect(state.actionLog[0].citations).toHaveLength(2);
    expect(state.actionLog[0].citations?.[0].page).toBe(3);
    expect(state.actionLog[0].citations?.[0].source).toBe('Setup');
  });

  it('chat entry without citations leaves citations undefined', () => {
    const event: Extract<SessionEvent, { type: 'session:chat' }> = {
      type: 'session:chat',
      sessionId: 'sess-1',
      messageId: 'msg-plain',
      senderId: 'p-alice',
      content: 'Hi',
      visibility: 'shared',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.actionLog[0].citations).toBeUndefined();
  });
});

// ============================================================================
// session:tool-execution
// ============================================================================

describe('composeSessionLiveState — session:tool-execution', () => {
  it('appends tool entry to actionLog with type=tool', () => {
    const event: Extract<SessionEvent, { type: 'session:tool-execution' }> = {
      type: 'session:tool-execution',
      sessionId: 'sess-1',
      tool: 'dice',
      outcome: 7,
      executedBy: 'p-alice',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.actionLog).toHaveLength(1);
    expect(state.actionLog[0].type).toBe('tool');
    expect(state.actionLog[0].content).toBe('7');
  });

  it('serializes complex outcome to JSON string', () => {
    const event: Extract<SessionEvent, { type: 'session:tool-execution' }> = {
      type: 'session:tool-execution',
      sessionId: 'sess-1',
      tool: 'dice',
      outcome: { rolls: [3, 4], total: 7 },
      executedBy: 'p-alice',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.actionLog[0].content).toBe(JSON.stringify({ rolls: [3, 4], total: 7 }));
  });
});

// ============================================================================
// session:diary
// ============================================================================

describe('composeSessionLiveState — session:diary', () => {
  it('appends diary entry to actionLog with type=event', () => {
    const event: Extract<SessionEvent, { type: 'session:diary' }> = {
      type: 'session:diary',
      sessionId: 'sess-1',
      entryId: 'note-1',
      authorId: 'p-alice',
      content: 'A diary note',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.actionLog).toHaveLength(1);
    expect(state.actionLog[0].type).toBe('event');
    expect(state.actionLog[0].content).toBe('A diary note');
    expect(state.actionLog[0].id).toBe('note-1');
  });

  // #2575: applyDiary resolves the auth-user authorId to a player display name.
  it('resolves authorId to player display name via the player id fallback', () => {
    const event: Extract<SessionEvent, { type: 'session:diary' }> = {
      type: 'session:diary',
      sessionId: 'sess-1',
      entryId: 'note-2',
      authorId: 'p-bob', // matches PLAYER_BOB.id (fallback path when userId is absent)
      content: 'Bob note',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.actionLog[0].authorName).toBe('Bob');
  });

  it('resolves authorId to player display name via userId (real live-API path)', () => {
    // On the live API the diary authorId is an auth-user id (GetUserId()), distinct from the
    // player id — resolution must match on LivePlayerState.userId. #2575.
    const session: InitialSessionData = {
      ...BASE_SESSION,
      players: [{ id: 'p-charlie', userId: 'u-charlie', displayName: 'Charlie', role: 'Player' }],
    };
    const event: Extract<SessionEvent, { type: 'session:diary' }> = {
      type: 'session:diary',
      sessionId: 'sess-1',
      entryId: 'note-u',
      authorId: 'u-charlie', // an auth-user id, NOT the player id 'p-charlie'
      content: 'Charlie note',
      timestamp: TS,
    };
    const state = composeSessionLiveState(session, [event]);
    expect(state.actionLog[0].authorName).toBe('Charlie');
  });

  // The user's decision of 2026-12-26: «Sconosciuto», the label the live session uses for a nameless player,
  // in place of the raw id it used to show.
  it('shows «Sconosciuto» when the author is not in the roster (guest/system)', () => {
    const event: Extract<SessionEvent, { type: 'session:diary' }> = {
      type: 'session:diary',
      sessionId: 'sess-1',
      entryId: 'note-g',
      authorId: 'guest-or-system-xyz',
      content: 'Unknown author note',
      timestamp: TS,
    };
    const state = composeSessionLiveState(BASE_SESSION, [event]);
    expect(state.actionLog[0].authorName).toBe('Sconosciuto');
    expect(state.actionLog[0].authorName).toBe(UNKNOWN_AUTHOR_LABEL);
  });

  it('shows «Sconosciuto» for a seat with no name, not a blank author', () => {
    const session: InitialSessionData = {
      ...BASE_SESSION,
      players: [{ id: 'p-blank', userId: 'u-blank', displayName: '', role: 'Player' }],
    };
    const event: Extract<SessionEvent, { type: 'session:diary' }> = {
      type: 'session:diary',
      sessionId: 'sess-1',
      entryId: 'note-b',
      authorId: 'u-blank',
      content: 'Blank note',
      timestamp: TS,
    };
    expect(composeSessionLiveState(session, [event]).actionLog[0].authorName).toBe('Sconosciuto');
  });

  // #5515, the user's decision of 2026-12-26: the author of an entry read from GET /diary can have deleted the
  // account, and the entry says so.
  it('shows «Account eliminato» for an entry whose author deleted the account — not a guest seat', () => {
    const session: InitialSessionData = {
      ...BASE_SESSION,
      players: [
        { id: 'p-guest', userId: null, displayName: 'Ospite', role: 'Player' },
        { id: 'p-charlie', userId: 'u-charlie', displayName: 'Charlie', role: 'Player' },
      ],
    };
    const event: Extract<SessionEvent, { type: 'session:diary' }> = {
      type: 'session:diary',
      sessionId: 'sess-1',
      entryId: 'note-gone',
      authorId: null,
      content: 'Nota di chi se ne è andato',
      timestamp: TS,
    };
    const [entry] = composeSessionLiveState(session, [event]).actionLog;
    // A guest seat has userId null too: matching on it would sign the entry «Ospite».
    expect(entry.authorName).toBe('Account eliminato');
    expect(entry.authorName).toBe(DELETED_AUTHOR_LABEL);
    expect(entry.authorId).toBeNull();
    expect(entry.content).toBe('Nota di chi se ne è andato');
  });

  // #5640: the notes panel compares the author's account id with the viewer's, so the entry keeps it.
  it('keeps the account id of the author on the entry, next to the resolved name', () => {
    const session: InitialSessionData = {
      ...BASE_SESSION,
      players: [{ id: 'p-charlie', userId: 'u-charlie', displayName: 'Charlie', role: 'Player' }],
    };
    const event: Extract<SessionEvent, { type: 'session:diary' }> = {
      type: 'session:diary',
      sessionId: 'sess-1',
      entryId: 'note-c',
      authorId: 'u-charlie',
      content: 'Charlie note',
      timestamp: TS,
    };
    const [entry] = composeSessionLiveState(session, [event]).actionLog;
    expect(entry.authorName).toBe('Charlie');
    expect(entry.authorId).toBe('u-charlie');
  });

  it('diary event does NOT affect players array (Notes/diary separation — FE side)', () => {
    // Diary is append-only log; it must not alter player scores or roster.
    // BE separation (DiaryEntries_and_Notes_are_distinct_collections,
    // AddDiaryEntry_does_not_affect_Notes) is tested in LiveGameSession_DiaryTests.cs.
    // This test pins the FE compositor side: applyDiary touches only actionLog.
    const event: Extract<SessionEvent, { type: 'session:diary' }> = {
      type: 'session:diary',
      sessionId: 'sess-1',
      entryId: 'note-3',
      authorId: 'p-alice',
      content: 'Some observation',
      timestamp: TS,
    };
    const stateBefore = composeSessionLiveState(BASE_SESSION, []);
    const stateAfter = composeSessionLiveState(BASE_SESSION, [event]);
    expect(stateAfter.players).toHaveLength(stateBefore.players.length);
    expect(stateAfter.players.find(p => p.id === 'p-alice')?.score).toBe(
      stateBefore.players.find(p => p.id === 'p-alice')?.score
    );
    expect(stateAfter.status).toBe(stateBefore.status);
    expect(stateAfter.currentTurn).toBe(stateBefore.currentTurn);
  });
});

// ============================================================================
// session:diary — end-to-end parse → compose (SP3 T7 #2570)
// ============================================================================

describe('session:diary end-to-end: parseSseEvent → composeSessionLiveState', () => {
  it('parsed session:diary event reaches actionLog with correct content and author (T7 pin)', () => {
    // Simulates the SSE pipeline: raw wire bytes → parseSseEvent → composeSessionLiveState.
    // Verifies T6 broadcast is not inert: diary entries DO surface in the live log timeline.
    const rawData = JSON.stringify({
      entryId: 'e2e-note-1',
      authorId: 'p-alice',
      content: 'Played the Forest Witch card',
      timestamp: TS,
    });
    const parsed = parseSseEvent('session:diary', rawData, 'sess-e2e');
    expect(parsed).not.toBeNull();
    expect(parsed?.type).toBe('session:diary');

    const state = composeSessionLiveState(BASE_SESSION, [parsed!]);
    expect(state.actionLog).toHaveLength(1);
    const entry = state.actionLog[0];
    expect(entry.type).toBe('event');
    expect(entry.content).toBe('Played the Forest Witch card');
    expect(entry.authorName).toBe('Alice'); // #2575: authorId 'p-alice' resolves to display name
    expect(entry.id).toBe('e2e-note-1');
    expect(entry.timestamp).toBe(TS);
  });

  it('parsed session:diary with entryId reaches composed actionLog', () => {
    // #2575: the dead `noteId` alias was removed; the BE always emits `entryId`.
    const rawData = JSON.stringify({
      entryId: 'e2e-note-2',
      authorId: 'p-bob',
      content: 'Move to the second chamber',
      timestamp: TS,
    });
    const parsed = parseSseEvent('session:diary', rawData, 'sess-e2e');
    expect(parsed).not.toBeNull();

    const state = composeSessionLiveState(BASE_SESSION, [parsed!]);
    expect(state.actionLog[0].id).toBe('e2e-note-2');
    expect(state.actionLog[0].content).toBe('Move to the second chamber');
  });
});

// ============================================================================
// heartbeat
// ============================================================================

describe('composeSessionLiveState — heartbeat', () => {
  it('is a complete no-op (state unchanged)', () => {
    const event: Extract<SessionEvent, { type: 'heartbeat' }> = {
      type: 'heartbeat',
      timestamp: TS,
    };
    const stateBefore = composeSessionLiveState(BASE_SESSION, []);
    const stateAfter = composeSessionLiveState(BASE_SESSION, [event]);
    expect(stateAfter.status).toBe(stateBefore.status);
    expect(stateAfter.players).toHaveLength(stateBefore.players.length);
    expect(stateAfter.actionLog).toHaveLength(0);
    expect(stateAfter.currentTurn).toBe(stateBefore.currentTurn);
  });
});

// ============================================================================
// Multi-event sequences
// ============================================================================

function makeTurnEvent(
  turnNumber: number,
  activePlayerId: string
): Extract<SessionEvent, { type: 'session:turn' }> {
  return { type: 'session:turn', sessionId: 'sess-1', turnNumber, activePlayerId, timestamp: TS };
}

describe('composeSessionLiveState — multi-event sequences', () => {
  it('applies multiple events in order', () => {
    const events: SessionEvent[] = [
      makeScoreEvent('p-alice', 20),
      makeTurnEvent(4, 'p-bob'),
      {
        type: 'session:chat',
        sessionId: 'sess-1',
        messageId: 'm1',
        senderId: 'p-alice',
        content: 'hi',
        visibility: 'shared',
        timestamp: TS,
      },
    ];
    const state = composeSessionLiveState(BASE_SESSION, events);
    // #5592: the score event leaves the totals of the DTO.
    expect(state.players.find(p => p.id === 'p-alice')?.score).toBe(10);
    expect(state.players.find(p => p.id === 'p-bob')?.score).toBe(5);
    expect(state.activePlayerId).toBe('p-bob');
    expect(state.actionLog).toHaveLength(1);
  });

  it('applies events in provided order (reducer assumes pre-sorted input)', () => {
    // Turn 1 → 2: the last one wins
    const state = composeSessionLiveState(BASE_SESSION, [
      makeTurnEvent(1, 'p-alice'),
      makeTurnEvent(2, 'p-bob'),
    ]);
    expect(state.currentTurn).toBe(2);
    expect(state.activePlayerId).toBe('p-bob');
  });
});
