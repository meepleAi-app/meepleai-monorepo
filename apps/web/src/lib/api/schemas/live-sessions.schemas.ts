/**
 * Live Sessions API Schemas
 *
 * Zod schemas for LiveGameSession bounded context (GameManagement).
 * Maps to LiveSessionEndpoints.cs DTOs.
 *
 * Issue #5041 — Sessions Redesign Phase 1
 */

import { z } from 'zod';

import { GameIdString } from './common.schemas';
import { CitationSchema } from './streaming.schemas';

// ========== Enums ==========

export const LiveSessionStatusSchema = z.enum([
  'Created',
  'Setup',
  'InProgress',
  'Paused',
  'Completed',
]);

export type LiveSessionStatus = z.infer<typeof LiveSessionStatusSchema>;

export const PlayRecordVisibilitySchema = z.enum(['Private', 'Public', 'Group']);

export type PlayRecordVisibility = z.infer<typeof PlayRecordVisibilitySchema>;

export const AgentSessionModeSchema = z.enum(['None', 'Passive', 'Active', 'Moderator']);

export type AgentSessionMode = z.infer<typeof AgentSessionModeSchema>;

export const PlayerColorSchema = z.enum([
  'Red',
  'Blue',
  'Green',
  'Yellow',
  'Purple',
  'Orange',
  'White',
  'Black',
  'Pink',
  'Teal',
]);

export type PlayerColor = z.infer<typeof PlayerColorSchema>;

export const PlayerRoleSchema = z.enum(['Player', 'Spectator', 'Moderator', 'Host']);

export type PlayerRole = z.infer<typeof PlayerRoleSchema>;

export const SnapshotTriggerSchema = z.enum([
  'Manual',
  'TurnEnd',
  'PhaseEnd',
  'RoundEnd',
  'Checkpoint',
]);

export type SnapshotTrigger = z.infer<typeof SnapshotTriggerSchema>;

export const BaseToolTypeSchema = z.enum(['TurnOrder', 'DiceSet', 'Whiteboard', 'Scoreboard']);

export type BaseToolType = z.infer<typeof BaseToolTypeSchema>;

// ========== Response DTOs ==========

export const LiveSessionPlayerDtoSchema = z.object({
  id: z.string().uuid(),
  userId: z.string().uuid().nullable(),
  displayName: z.string(),
  avatarUrl: z.string().nullable(),
  color: PlayerColorSchema,
  role: PlayerRoleSchema,
  teamId: z.string().uuid().nullable(),
  totalScore: z.number().int(),
  currentRank: z.number().int(),
  joinedAt: z.string(),
  isActive: z.boolean(),
  // #5368: the seat was proposed to an account that has not answered yet; until then it is a guest (userId null).
  // Optional: an older API, and the fixtures that predate it, leave it out, which means «no».
  awaitingConfirmation: z.boolean().optional(),
});

export type LiveSessionPlayerDto = z.infer<typeof LiveSessionPlayerDtoSchema>;

export const LiveSessionTeamDtoSchema = z.object({
  id: z.string().uuid(),
  name: z.string(),
  color: z.string(),
  playerIds: z.array(z.string().uuid()),
  teamScore: z.number().int(),
  currentRank: z.number().int(),
});

export type LiveSessionTeamDto = z.infer<typeof LiveSessionTeamDtoSchema>;

export const LiveSessionRoundScoreDtoSchema = z.object({
  playerId: z.string().uuid(),
  round: z.number().int(),
  dimension: z.string(),
  value: z.number().int(),
  unit: z.string().nullable(),
  recordedAt: z.string(),
});

export type LiveSessionRoundScoreDto = z.infer<typeof LiveSessionRoundScoreDtoSchema>;

export const LiveSessionScoringConfigDtoSchema = z.object({
  enabledDimensions: z.array(z.string()),
  dimensionUnits: z.record(z.string(), z.string()),
});

export type LiveSessionScoringConfigDto = z.infer<typeof LiveSessionScoringConfigDtoSchema>;

export const LiveSessionDtoSchema = z.object({
  id: z.string().uuid(),
  sessionCode: z.string(),
  gameId: GameIdString.nullable(),
  gameName: z.string(),
  gameSlug: z.string(),
  createdByUserId: z.string().uuid().nullable(), // #5369: null when the creator's account was deleted
  status: LiveSessionStatusSchema,
  visibility: PlayRecordVisibilitySchema,
  groupId: z.string().uuid().nullable(),
  createdAt: z.string(),
  startedAt: z.string().nullable(),
  pausedAt: z.string().nullable(),
  completedAt: z.string().nullable(),
  updatedAt: z.string(),
  lastSavedAt: z.string().nullable(),
  currentTurnIndex: z.number().int(),
  currentTurnPlayerId: z.string().uuid().nullable(),
  agentMode: AgentSessionModeSchema,
  notes: z.string().nullable(),
  players: z.array(LiveSessionPlayerDtoSchema),
  teams: z.array(LiveSessionTeamDtoSchema),
  roundScores: z.array(LiveSessionRoundScoreDtoSchema),
  scoringConfig: LiveSessionScoringConfigDtoSchema,
  // #3025 L1: opaque live game-state (per-game typing = L2). Optional for back-compat.
  gameState: z.unknown().nullable().optional(),
  // #4780: a completed game whose night still holds its sitting in progress — the follow-up of «Termina partita»
  // did not reach the night. Filled by the BE for a completed game only; optional for an older payload.
  gameNightId: z.string().uuid().nullable().optional(),
  nightSittingStillOpen: z.boolean().optional(),
});

export type LiveSessionDto = z.infer<typeof LiveSessionDtoSchema>;

// ── Public lobby projection (#2590) — anonymous-safe, narrow scoreboard ──────────
// Served by GET /api/v1/live-sessions/code/{code}/public. Deliberately omits
// userId, createdByUserId, notes, roundScores, teams, visibility, groupId, timestamps.
export const PublicLiveSessionPlayerDtoSchema = z.object({
  id: z.string().uuid(),
  displayName: z.string(),
  color: PlayerColorSchema,
  totalScore: z.number().int(),
  currentRank: z.number().int(),
  isActive: z.boolean(),
});

export type PublicLiveSessionPlayerDto = z.infer<typeof PublicLiveSessionPlayerDtoSchema>;

export const PublicLiveSessionDtoSchema = z.object({
  id: z.string().uuid(),
  sessionCode: z.string(),
  gameName: z.string(),
  gameSlug: z.string(),
  status: LiveSessionStatusSchema,
  players: z.array(PublicLiveSessionPlayerDtoSchema),
});

export type PublicLiveSessionDto = z.infer<typeof PublicLiveSessionDtoSchema>;

export const LiveSessionSummaryDtoSchema = z.object({
  id: z.string().uuid(),
  sessionCode: z.string(),
  gameName: z.string(),
  gameSlug: z.string(),
  status: LiveSessionStatusSchema,
  playerCount: z.number().int(),
  currentTurnIndex: z.number().int(),
  createdAt: z.string(),
  updatedAt: z.string(),
  lastSavedAt: z.string().nullable(),
});

export type LiveSessionSummaryDto = z.infer<typeof LiveSessionSummaryDtoSchema>;

// ── Pagina del gioco e foglio «Chi gioca?» (#5315) ──────────────────────────────
// GET /live-sessions/game-summary e GET /live-sessions/recent-companions: GamePlaySummaryDto e RecentCompanionDto
// del backend. Il server scrive i null (nessun WhenWritingNull): un campo nullable arriva `null`, mai assente.

/** Una partita non ancora completata del gioco, per «Riprendi» (`ActiveSessionDto` del backend). */
export const GamePlayActiveSessionDtoSchema = z.object({
  id: z.string().uuid(),
  /** Il nome dello stato: `Created`, `Setup`, `InProgress` o `Paused`. */
  status: LiveSessionStatusSchema,
  startedAt: z.string().nullable(),
  /** I giocatori seduti, senza chi guarda e senza chi è stato tolto dalla partita. */
  playerCount: z.number().int().nonnegative(),
});

export type GamePlayActiveSessionDto = z.infer<typeof GamePlayActiveSessionDtoSchema>;

/**
 * Un giocatore dell'ultima partita (`CompletedSessionPlayerDto` del backend). `userId` è il suo account, null per un
 * ospite: «Tu» si riconosce dall'id, non dal nome, che due giocatori possono avere uguale.
 */
export const GamePlayCompletedSessionPlayerDtoSchema = z.object({
  userId: z.string().uuid().nullable(),
  displayName: z.string(),
  /** Il solo primo classificato; nessuno senza punti o con il primo posto condiviso. */
  isWinner: z.boolean(),
});

export type GamePlayCompletedSessionPlayerDto = z.infer<
  typeof GamePlayCompletedSessionPlayerDtoSchema
>;

/** L'ultima partita completata del gioco (`CompletedSessionDto` del backend). */
export const GamePlayCompletedSessionDtoSchema = z.object({
  id: z.string().uuid(),
  completedAt: z.string(),
  /** Null per una partita senza ora d'inizio. */
  durationMinutes: z.number().int().nullable(),
  /** I giocatori in ordine di posto, senza chi guardava. */
  players: z.array(GamePlayCompletedSessionPlayerDtoSchema),
});

export type GamePlayCompletedSessionDto = z.infer<typeof GamePlayCompletedSessionDtoSchema>;

/** Le partite dell'utente su un gioco: quella in corso e l'ultima completata, ciascuna null se non c'è. */
export const GamePlaySummaryDtoSchema = z.object({
  active: GamePlayActiveSessionDtoSchema.nullable(),
  lastCompleted: GamePlayCompletedSessionDtoSchema.nullable(),
});

export type GamePlaySummaryDto = z.infer<typeof GamePlaySummaryDtoSchema>;

/** Una persona con cui l'utente ha giocato di recente; `userId` null per un ospite senza account. */
export const RecentCompanionDtoSchema = z.object({
  userId: z.string().uuid().nullable(),
  displayName: z.string(),
  lastPlayedAt: z.string(),
});

export type RecentCompanionDto = z.infer<typeof RecentCompanionDtoSchema>;

export const SessionSnapshotDtoSchema = z.object({
  id: z.string().uuid(),
  sessionId: z.string().uuid(),
  snapshotIndex: z.number().int(),
  triggerType: SnapshotTriggerSchema,
  triggerDescription: z.string().nullable(),
  isCheckpoint: z.boolean(),
  turnIndex: z.number().int(),
  phaseIndex: z.number().int().nullable(),
  timestamp: z.string(),
  createdByPlayerId: z.string().uuid().nullable(),
  attachmentCount: z.number().int().optional(),
});

export type SessionSnapshotDto = z.infer<typeof SessionSnapshotDtoSchema>;

export const BaseToolDtoSchema = z.object({
  toolId: z.string(),
  name: z.string(),
  toolType: BaseToolTypeSchema,
  isAvailable: z.boolean(),
  defaultConfig: z.unknown(),
});

export type BaseToolDto = z.infer<typeof BaseToolDtoSchema>;

export const BaseToolkitDtoSchema = z.object({
  turnOrder: BaseToolDtoSchema,
  diceSet: BaseToolDtoSchema,
  whiteboard: BaseToolDtoSchema,
  scoreboard: BaseToolDtoSchema,
});

export type BaseToolkitDto = z.infer<typeof BaseToolkitDtoSchema>;

export const ToolStateDtoSchema = z.object({
  id: z.string().uuid(),
  sessionId: z.string().uuid(),
  toolkitId: z.string().uuid(),
  toolName: z.string(),
  toolType: z.string(),
  stateData: z.unknown(),
  createdAt: z.string(),
  lastUpdatedAt: z.string(),
});

export type ToolStateDto = z.infer<typeof ToolStateDtoSchema>;

export const SessionToolsDtoSchema = z.object({
  sessionId: z.string().uuid(),
  toolkitId: z.string().uuid().nullable(),
  baseTools: BaseToolkitDtoSchema,
  customTools: z.array(ToolStateDtoSchema),
});

export type SessionToolsDto = z.infer<typeof SessionToolsDtoSchema>;

export const TurnPhasesDtoSchema = z.object({
  currentTurnIndex: z.number().int(),
  currentPhaseIndex: z.number().int(),
  currentPhaseName: z.string().nullable(),
  phaseNames: z.array(z.string()),
  totalPhases: z.number().int(),
  hasPhases: z.boolean(),
});

export type TurnPhasesDto = z.infer<typeof TurnPhasesDtoSchema>;

// ========== Request DTOs ==========

/**
 * #5315: un giocatore del foglio «Chi gioca?» (`InitialPlayerRequest` del backend). Senza `userId` è un ospite senza
 * account. Il server rifiuta un nome vuoto o oltre 50 caratteri (dopo aver tolto gli spazi attorno).
 */
export const LiveSessionInitialPlayerSchema = z.object({
  displayName: z.string().min(1).max(50),
  userId: z.string().uuid().optional(),
});

export type LiveSessionInitialPlayer = z.infer<typeof LiveSessionInitialPlayerSchema>;

export const CreateLiveSessionRequestSchema = z.object({
  gameName: z.string().min(1).optional(),
  /** Un gioco del catalogo; mai insieme a `privateGameId` (il server risponde 422). */
  gameId: GameIdString.optional(),
  /** #5315: un gioco privato del chiamante; 404 se non è suo. */
  privateGameId: GameIdString.optional(),
  visibility: PlayRecordVisibilitySchema.optional(),
  groupId: z.string().uuid().optional(),
  scoringDimensions: z.array(z.string()).optional(),
  dimensionUnits: z.record(z.string(), z.string()).optional(),
  agentMode: AgentSessionModeSchema.optional(),
  /**
   * #5315: chi siede, in ordine di turno, host compreso (il chiamante, con il suo `userId`). Al massimo 10, uno per
   * colore.
   */
  initialPlayers: z.array(LiveSessionInitialPlayerSchema).max(10).optional(),
  /**
   * #5315: crea, fa sedere `initialPlayers` e avvia in una transazione sola: un avvio rifiutato (la quota) non lascia
   * nessuna partita.
   */
  startImmediately: z.boolean().optional(),
});

export type CreateLiveSessionRequest = z.infer<typeof CreateLiveSessionRequestSchema>;

export const AddPlayerRequestSchema = z.object({
  displayName: z.string().min(1),
  color: PlayerColorSchema.optional(),
  userId: z.string().uuid().optional(),
  role: PlayerRoleSchema.optional(),
  avatarUrl: z.string().url().optional(),
});

export type AddPlayerRequest = z.infer<typeof AddPlayerRequestSchema>;

export const UpdateTurnOrderRequestSchema = z.object({
  playerIds: z.array(z.string().uuid()),
});

export type UpdateTurnOrderRequest = z.infer<typeof UpdateTurnOrderRequestSchema>;

export const CreateTeamRequestSchema = z.object({
  name: z.string().min(1),
  color: z.string(),
});

export type CreateTeamRequest = z.infer<typeof CreateTeamRequestSchema>;

export const RecordScoreRequestSchema = z.object({
  playerId: z.string().uuid(),
  round: z.number().int().min(1),
  dimension: z.string().min(1),
  value: z.number().int(),
  unit: z.string().optional(),
});

export type RecordScoreRequest = z.infer<typeof RecordScoreRequestSchema>;

/**
 * The answer to a score write (#4728): the value written and the one it replaced, `null` when the
 * cell was empty. A cell that held 0 answers 0. The backend writes both fields on every answer.
 */
export const LiveSessionScoreWriteSchema = z.object({
  value: z.number().int(),
  previousValue: z.number().int().nullable(),
});

export type LiveSessionScoreWrite = z.infer<typeof LiveSessionScoreWriteSchema>;

/**
 * Undo a score write (#4728): the cell, the value written and the one it replaced, as the write
 * answered them (`LiveSessionScoreWrite`). The backend restores `previousValue`, or empties the cell
 * when it is `null`, and answers `409 score_changed` if the cell no longer holds `writtenValue`.
 */
export const UndoScoreRequestSchema = z.object({
  playerId: z.string().uuid(),
  round: z.number().int().min(1),
  dimension: z.string().min(1),
  writtenValue: z.number().int(),
  previousValue: z.number().int().nullable(),
});

export type UndoScoreRequest = z.infer<typeof UndoScoreRequestSchema>;

export const ConfigurePhasesRequestSchema = z.object({
  phaseNames: z.array(z.string()),
});

export type ConfigurePhasesRequest = z.infer<typeof ConfigurePhasesRequestSchema>;

export const TriggerSnapshotRequestSchema = z.object({
  triggerType: SnapshotTriggerSchema,
  description: z.string().optional(),
  createdByPlayerId: z.string().uuid().optional(),
});

export type TriggerSnapshotRequest = z.infer<typeof TriggerSnapshotRequestSchema>;

export const UpdateNotesRequestSchema = z.object({
  notes: z.string().nullable(),
});

export type UpdateNotesRequest = z.infer<typeof UpdateNotesRequestSchema>;

// ── Diary (SP3 #2570 / write-path #2575) ──
// Mirrors BE DiaryEntryDto (id, authorId, createdAt, text). Named distinctly to avoid collision
// with the unrelated DiaryEntryDto types in session-flow/types.ts and gameNightSessionClient.ts.
// #5515: `authorId` is null when the author deleted the account — the entry stays in the diary.
export const LiveSessionDiaryEntryDtoSchema = z.object({
  id: z.string().uuid(),
  authorId: z.string().uuid().nullable(),
  createdAt: z.string(),
  text: z.string(),
});

export type LiveSessionDiaryEntryDto = z.infer<typeof LiveSessionDiaryEntryDtoSchema>;

// Mirrors BE AddDiaryEntryCommandValidator: NotEmpty + MaximumLength(2000).
export const AddDiaryEntryRequestSchema = z.object({
  text: z.string().min(1).max(2000),
});

export type AddDiaryEntryRequest = z.infer<typeof AddDiaryEntryRequestSchema>;

// ── In-game assistant (#4238 A4, spec 2026-10-11 §5–§6) ──
// Tolerant on purpose (#4154: consumers before producers). Unknown keys are stripped, and `kind`,
// `status` and every code are plain strings: a value the server adds later must not break the panel.
// Ids are plain strings for the same reason.

/** The statuses of a proposal the panel acts on. A status not listed here is shown as closed. */
export const ASSISTANT_PROPOSAL_STATUS = {
  pending: 'Pending',
  applying: 'Applying',
  accepted: 'Accepted',
  edited: 'Edited',
  failed: 'Failed',
  rejected: 'Rejected',
  expired: 'Expired',
  stale: 'Stale',
} as const;

export const ASSISTANT_PROPOSAL_KIND = { score: 'Score', advanceTurn: 'AdvanceTurn' } as const;

/** Mirrors BE `AssistantProposalDto`: the `proposal` event, the panel read, confirm and reject. */
export const AssistantProposalDtoSchema = z.object({
  id: z.string().min(1),
  kind: z.string(),
  status: z.string(),
  messageId: z.string().min(1),
  playerId: z.string().nullish(),
  playerName: z.string().nullish(),
  dimension: z.string().nullish(),
  round: z.number().int().nullish(),
  points: z.number().int().nullish(),
  cellValueBefore: z.number().int().nullish(),
  /**
   * #4728: the cell did not exist when the proposal was made (`cellValueBefore` is 0 then). Undoing the
   * confirmation removes the cell instead of writing 0. Null for a turn proposal and for one saved before #5605.
   */
  cellWasEmpty: z.boolean().nullish(),
  resultingValue: z.number().int().nullish(),
  expectedTurnIndex: z.number().int().nullish(),
  confirmedPoints: z.number().int().nullish(),
  failureCode: z.string().nullish(),
  summary: z.string(),
});

export type AssistantProposalDto = z.infer<typeof AssistantProposalDtoSchema>;

/**
 * #4411: the citations of an answer, already gated by copyright tier on the server. Tolerant: a citation
 * the schema does not know drops the citations, never the answer.
 */
const AssistantCitationsSchema = z.array(CitationSchema).nullish().catch(null);

/**
 * Mirrors BE `AssistantTurnEvent`: one `data:` line of the turn stream. `type` is `status`,
 * `proposal`, `answer`, `done` or `error`; each type fills some of the other fields.
 */
export const AssistantTurnEventSchema = z.object({
  type: z.string(),
  tool: z.string().nullish(),
  proposal: AssistantProposalDtoSchema.nullish(),
  text: z.string().nullish(),
  responseId: z.string().nullish(),
  profileVersionId: z.string().nullish(),
  profileVersionNumber: z.number().nullish(),
  code: z.string().nullish(),
  citations: AssistantCitationsSchema,
});

export type AssistantTurnEvent = z.infer<typeof AssistantTurnEventSchema>;

export const SessionAssistantMessageDtoSchema = z.object({
  id: z.string().min(1),
  role: z.string(),
  content: z.string(),
  createdAt: z.string(),
  citations: AssistantCitationsSchema,
});

export type SessionAssistantMessageDto = z.infer<typeof SessionAssistantMessageDtoSchema>;

/** Mirrors BE `SessionAssistantPanelDto` (#4372): `GET /live-sessions/{id}/assistant`. */
export const SessionAssistantPanelDtoSchema = z.object({
  availability: z.object({
    enabled: z.boolean(),
    code: z.string().nullish(),
    // #5420: with code `tier_limit_exceeded`, the session queries of the plan used today, the limit
    // and when the count restarts (ISO 8601, UTC).
    quota: z
      .object({
        used: z.number(),
        max: z.number(),
        resetsAt: z.string(),
      })
      .nullish(),
  }),
  messages: z.array(SessionAssistantMessageDtoSchema).default([]),
  proposals: z.array(AssistantProposalDtoSchema).default([]),
  // #4729: false when the game has no rulebook ready for the assistant to consult; null/absent when the
  // session has no game or the game is private (the server cannot tell, and says nothing).
  rulesLoaded: z.boolean().nullish(),
});

export type SessionAssistantPanelDto = z.infer<typeof SessionAssistantPanelDtoSchema>;
