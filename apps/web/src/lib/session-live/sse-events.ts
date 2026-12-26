/**
 * SSE event type definitions for `/sessions/[id]/live` (Wave D.2).
 *
 * Typed event names enum + payload discriminated unions for the SSE stream
 * at `GET /api/v1/live-sessions/{id}/stream`.
 *
 * SCHEMA REALITY V1 CARRYOVER (Gate B audit, mirror Wave D.1 PR #736 pattern):
 *
 * SSE event payload shapes documented based on Phase 0.5 contract §3.1.
 * Verification against backend event records DEFERRED to Interactions sub-PR
 * implementation (when useSessionLiveStream is wired):
 *   grep -rn "INotification|public sealed record.*Event" \
 *     apps/api/src/Api/BoundedContexts/SessionTracking/Application/Events/
 *
 * If backend payload differs from this contract, document v1 carryover gaps
 * in Interactions sub-PR (similar to D.1 SessionPlayerDto pattern).
 *
 * For Foundation sub-PR: this enum is REFERENCE ONLY (no actual SSE handling).
 *
 * Wave D.2 Foundation sub-PR — Issue #746
 */

import type { Citation } from '@/lib/api/schemas/streaming.schemas';

import type { ParticipantRole } from './participant-role';

/**
 * All typed event names broadcast by the SSE endpoint.
 *
 * Backend event record mapping:
 *   'session:score'          → ScoreUpdatedEvent
 *   'session:score-removed'  → LiveSessionScoreRemovedEvent (#4728: an undo emptied a cell; no value)
 *   'session:turn'           → TurnAdvancedEvent
 *   'session:phase'          → PhaseAdvancedEvent (T5 SP2 #2561: {turnIndex, newPhaseIndex, phaseName, totalPhases})
 *   'session:player-join'    → ParticipantJoinedEvent
 *   'session:player-leave'   → ParticipantLeftEvent
 *   'session:role-change'    → ParticipantRoleChangedEvent
 *   'session:pause'          → SessionPausedEvent
 *   'session:resume'         → SessionResumedEvent
 *   'session:endgame'        → SessionEndedEvent ({completedAt, totalTurns, gameName} — T5 SP2 #2561)
 *   'session:chat'           → ChatMessageEvent (private + shared visibility; citations[] — T8 SP2 #2561)
 *   'session:tool-execution' → ToolExecutedEvent (dice/timer/card)
 *   'session:diary'          → DiaryEntryEvent (note added)
 *   'heartbeat'              → server keep-alive (no payload action required)
 */
export type SessionEventType =
  | 'session:score'
  | 'session:score-removed'
  | 'session:turn'
  | 'session:phase'
  | 'session:player-join'
  | 'session:player-leave'
  | 'session:role-change'
  | 'session:pause'
  | 'session:resume'
  | 'session:endgame'
  | 'session:chat'
  | 'session:tool-execution'
  | 'session:diary'
  | 'session:game-state'
  | 'heartbeat';

/**
 * Array of all valid event type strings.
 * Useful for runtime validation of raw SSE `event:` header values.
 */
export const SESSION_EVENT_TYPES: ReadonlyArray<SessionEventType> = [
  'session:score',
  'session:score-removed',
  'session:turn',
  'session:phase',
  'session:player-join',
  'session:player-leave',
  'session:role-change',
  'session:pause',
  'session:resume',
  'session:endgame',
  'session:chat',
  'session:tool-execution',
  'session:diary',
  'session:game-state',
  'heartbeat',
];

/**
 * Discriminated union of all SSE event payloads.
 * Discriminant: `type` field matching SessionEventType.
 *
 * NOTE: All timestamp fields are ISO-8601 strings from the backend.
 */
export type SessionEvent =
  | {
      type: 'session:score';
      sessionId: string;
      participantId: string;
      score: number;
      updatedBy: string;
      timestamp: string;
    }
  | {
      /**
       * An undo emptied a cell of the session's `RoundScores` (#4728). Unlike `session:score` it
       * carries no value: there is none left. `participantId` is the player of the cell.
       */
      type: 'session:score-removed';
      sessionId: string;
      participantId: string;
      round: number;
      dimension: string;
      timestamp: string;
    }
  | {
      type: 'session:turn';
      sessionId: string;
      turnNumber: number;
      activePlayerId: string;
      timestamp: string;
    }
  | {
      type: 'session:player-join';
      sessionId: string;
      participantId: string;
      playerName: string;
      role: ParticipantRole;
      timestamp: string;
    }
  | {
      type: 'session:player-leave';
      sessionId: string;
      participantId: string;
      timestamp: string;
    }
  | {
      type: 'session:role-change';
      sessionId: string;
      participantId: string;
      oldRole: ParticipantRole;
      newRole: ParticipantRole;
      assignedBy: string;
      timestamp: string;
    }
  | {
      type: 'session:pause';
      sessionId: string;
      pausedBy: string;
      reason?: string;
      timestamp: string;
    }
  | {
      type: 'session:resume';
      sessionId: string;
      resumedBy: string;
      timestamp: string;
    }
  | {
      type: 'session:endgame';
      sessionId: string;
      finalScores: ReadonlyArray<{
        participantId: string;
        score: number;
        winner: boolean;
      }>;
      timestamp: string;
    }
  | {
      type: 'session:chat';
      sessionId: string;
      messageId: string;
      senderId: string;
      content: string;
      visibility: 'private' | 'shared';
      /**
       * RAG citations attached to this chat message (T8/T9 SP2 #2561).
       * Populated when the message was generated by the AI agent with KB retrieval.
       * Absent (undefined) for regular player messages.
       * Each element matches CitationDto from the BE wire (streaming.schemas.ts CitationSchema).
       */
      citations?: ReadonlyArray<Citation>;
      timestamp: string;
    }
  | {
      /**
       * Phase advanced within a turn (T5 SP2 #2561).
       * Emitted by the BE forwarder when the game transitions to a new phase.
       * Fields match the canonical BE payload: {turnIndex, newPhaseIndex, phaseName?, totalPhases?}
       */
      type: 'session:phase';
      sessionId: string;
      turnIndex: number;
      newPhaseIndex: number;
      phaseName?: string;
      totalPhases?: number;
      timestamp: string;
    }
  | {
      type: 'session:tool-execution';
      sessionId: string;
      tool: 'dice' | 'timer' | 'card';
      outcome: unknown;
      executedBy: string;
      timestamp: string;
    }
  | {
      type: 'session:diary';
      sessionId: string;
      entryId: string;
      /**
       * The author's account id. `null` only on an entry hydrated from GET /diary whose author deleted the
       * account (#5515); the SSE event is sent when the entry is written, so it always has one.
       */
      authorId: string | null;
      content: string;
      timestamp: string;
    }
  | {
      /**
       * Opaque live game-state updated (#3025 L1). `state` is game-agnostic JSON —
       * per-game typing is L2, rich rendering is L3. Forwarded from
       * LiveSessionGameStateEvent as `{ state: <object|null> }`. `timestamp` keeps the
       * variant uniform with every other SSE event (used only for chronological merge
       * ordering; game-state is a store mirror, never rendered in the action log).
       */
      type: 'session:game-state';
      sessionId: string;
      state: unknown;
      timestamp: string;
    }
  | {
      type: 'heartbeat';
      timestamp: string;
    };

/**
 * Type guard: narrows an unknown value to SessionEvent.
 *
 * Checks that `type` is a known SessionEventType. Full payload shape
 * validation is deferred to the SSE hook implementation (Interactions sub-PR).
 */
export function isSessionEvent(value: unknown): value is SessionEvent {
  if (typeof value !== 'object' || value === null) return false;
  const candidate = value as Record<string, unknown>;
  return (
    typeof candidate['type'] === 'string' &&
    SESSION_EVENT_TYPES.includes(candidate['type'] as SessionEventType)
  );
}
