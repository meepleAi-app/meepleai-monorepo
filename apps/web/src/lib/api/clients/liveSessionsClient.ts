/**
 * Live Sessions API Client
 *
 * Issue #5041 — Sessions Redesign Phase 1
 *
 * Maps to LiveSessionEndpoints.cs (~24 endpoints).
 * Handles session lifecycle, players, scoring, teams, turns, phases, snapshots.
 */

import { z } from 'zod';

import {
  RuleDisputeResponseSchema,
  CreatePauseSnapshotResponseSchema,
  SessionDisputesResultSchema,
  type RuleDisputeResponse,
  type RuleDisputeDto,
  type CreatePauseSnapshotResponse,
} from '../schemas/improvvisata.schemas';
import {
  InProgressLiveSessionSchema,
  type InProgressLiveSession,
} from '../schemas/in-progress-live-session.schemas';
import {
  LiveSessionDtoSchema,
  PublicLiveSessionDtoSchema,
  LiveSessionSummaryDtoSchema,
  LiveSessionPlayerDtoSchema,
  LiveSessionRoundScoreDtoSchema,
  SessionToolsDtoSchema,
  TurnPhasesDtoSchema,
  type LiveSessionDto,
  type PublicLiveSessionDto,
  type LiveSessionSummaryDto,
  type LiveSessionPlayerDto,
  type LiveSessionRoundScoreDto,
  type SessionToolsDto,
  type TurnPhasesDto,
  GamePlaySummaryDtoSchema,
  RecentCompanionDtoSchema,
  type GamePlaySummaryDto,
  type RecentCompanionDto,
  type CreateLiveSessionRequest,
  type AddPlayerRequest,
  type UpdateTurnOrderRequest,
  type CreateTeamRequest,
  type RecordScoreRequest,
  LiveSessionScoreWriteSchema,
  type LiveSessionScoreWrite,
  type UndoScoreRequest,
  type ConfigurePhasesRequest,
  type UpdateNotesRequest,
  LiveSessionDiaryEntryDtoSchema,
  type LiveSessionDiaryEntryDto,
  type AddDiaryEntryRequest,
  AssistantProposalDtoSchema,
  SessionAssistantPanelDtoSchema,
  type AssistantProposalDto,
  type SessionAssistantPanelDto,
} from '../schemas/live-sessions.schemas';
import {
  SessionSaveResultSchema,
  SessionResumeContextSchema,
  type SessionSaveResult,
  type SessionResumeContext,
} from '../schemas/save-resume.schemas';

import type { HttpClient } from '../core/httpClient';

// ─── Setup Wizard Types ──────────────────────────────────────────────────────

export interface SetupChecklistComponent {
  name: string;
  quantity: number;
  checked: boolean;
}

export interface SetupChecklistStep {
  order: number;
  instruction: string;
  completed: boolean;
}

export interface SetupChecklistData {
  components: SetupChecklistComponent[];
  steps: SetupChecklistStep[];
}

const BASE = '/api/v1/live-sessions';

/** #5315: the game of a summary, a catalog game or the caller's private game, exactly one of the two. */
export type GamePlaySummaryParams = { gameId: string } | { privateGameId: string };
const GAME_NIGHT_BASE = '/api/v1/game-night';

export interface LiveSessionsClient {
  // ========== Queries ==========

  /** Get all active sessions for the current user */
  getActive(): Promise<LiveSessionSummaryDto[]>;

  /**
   * #5464: the game the caller started and has not finished (`InProgress` or `Paused`, the most recent of the ones they
   * created), for the bar on top of every page. `null` when there is none (204) and when the caller has no access (401).
   */
  getInProgress(): Promise<InProgressLiveSession | null>;

  /** Get a session by ID */
  getSession(sessionId: string): Promise<LiveSessionDto>;

  /** Get a session by join code */
  getByCode(code: string): Promise<LiveSessionDto>;

  /** PUBLIC — anonymous-safe. Get a narrow read-only lobby/scoreboard by join code (#2590). */
  getPublicByCode(code: string): Promise<PublicLiveSessionDto>;

  /** Get scores for a session */
  getScores(sessionId: string): Promise<LiveSessionRoundScoreDto[]>;

  /** Get players for a session */
  getPlayers(sessionId: string): Promise<LiveSessionPlayerDto[]>;

  /** Get turn phases configuration */
  getPhases(sessionId: string): Promise<TurnPhasesDto>;

  /** Get session tools (toolkit) */
  getTools(sessionId: string): Promise<SessionToolsDto>;

  /**
   * #5315: the caller's unfinished and last completed game on a catalog game or on their private game.
   * Throws `NotFoundError` for a private game that is not the caller's.
   */
  getGamePlaySummary(params: GamePlaySummaryParams): Promise<GamePlaySummaryDto>;

  /** #5315: the people the caller played with in the last 90 days, most recent first, at most 8. */
  getRecentCompanions(): Promise<RecentCompanionDto[]>;

  // ========== Session Lifecycle ==========

  /**
   * Create a new live session. #5315: with `initialPlayers` and `startImmediately` it is created, seated and started
   * in one request. Never resent on its own: a create is not idempotent.
   */
  createSession(request: CreateLiveSessionRequest): Promise<string>;

  /** Start a session (transition to InProgress) */
  startSession(sessionId: string): Promise<void>;

  /** Pause an in-progress session */
  pauseSession(sessionId: string): Promise<void>;

  /** Resume a paused session */
  resumeSession(sessionId: string): Promise<void>;

  /** Complete/finalize a session */
  completeSession(sessionId: string): Promise<void>;

  /** Save session state */
  saveSession(sessionId: string): Promise<void>;

  // ========== Players ==========

  /** Add a player to the session */
  addPlayer(sessionId: string, request: AddPlayerRequest): Promise<string>;

  /** Remove a player from the session */
  removePlayer(sessionId: string, playerId: string): Promise<void>;

  /**
   * #5368: the caller accepts the seat proposed to them in this game: the seat becomes theirs, with their profile name.
   * 404 when there is nothing to accept any more, 409 when the game is over.
   */
  acceptSeatProposal(sessionId: string): Promise<void>;

  /** #5368: the caller declines the seat proposed to them in this game, which stays a guest. 404 when it is gone. */
  declineSeatProposal(sessionId: string): Promise<void>;

  /** Update player turn order */
  updateTurnOrder(sessionId: string, request: UpdateTurnOrderRequest): Promise<void>;

  // ========== Teams ==========

  /** Create a team */
  createTeam(sessionId: string, request: CreateTeamRequest): Promise<string>;

  /** Assign a player to a team */
  assignPlayerToTeam(sessionId: string, teamId: string, playerId: string): Promise<void>;

  // ========== Scoring ==========

  /**
   * Record a new score entry. Answers the value written and the one it replaced (#4728), or `null`
   * when a backend from before #5590 answers 204.
   */
  recordScore(
    sessionId: string,
    request: RecordScoreRequest
  ): Promise<LiveSessionScoreWrite | null>;

  /**
   * Edit an existing score entry. Answers as {@link recordScore}: the backend replaces the cell
   * either way.
   */
  editScore(sessionId: string, request: RecordScoreRequest): Promise<LiveSessionScoreWrite | null>;

  /**
   * Undo a score write (#4728): the cell goes back to the value the write replaced, or empties when
   * there was none. Rejects with a `ConflictError` coded `score_changed` when the cell no longer holds
   * the value written: someone rewrote or undid it meanwhile.
   */
  undoScore(sessionId: string, request: UndoScoreRequest): Promise<void>;

  // ========== Turns & Phases ==========

  /** Advance to the next turn */
  advanceTurn(sessionId: string): Promise<void>;

  /** Advance to the next phase */
  advancePhase(sessionId: string): Promise<void>;

  /** Configure phase names */
  configurePhases(sessionId: string, request: ConfigurePhasesRequest): Promise<void>;

  // ========== Notes ==========

  /** Update session notes */
  updateNotes(sessionId: string, request: UpdateNotesRequest): Promise<void>;

  /** #3025 L1: replace the opaque live game-state (host/participant only). */
  updateGameState(sessionId: string, state: unknown): Promise<void>;

  // ========== Diary (SP3 #2570 / write-path #2575) ==========

  /** Append an immutable diary entry to the session. Returns the new entry id. */
  addDiary(sessionId: string, request: AddDiaryEntryRequest): Promise<string>;

  /** Get all diary entries for the session, ordered by createdAt ascending. */
  getDiary(sessionId: string): Promise<LiveSessionDiaryEntryDto[]>;

  /**
   * Get all rule disputes for the session, ordered by timestamp ascending (#3391).
   * Powers the Arbitro tab's REST hydration on reload (SignalR keeps it live thereafter).
   */
  getDisputes(sessionId: string): Promise<RuleDisputeDto[]>;

  // ========== In-game assistant (#4238 A4) ==========

  /**
   * Host only (#4372). Whether the assistant answers (and, if not, the code the turn would
   * return), the conversation and the proposals: what the panel shows on mount and on reload.
   * `language` is the UI language: it picks the prompt, so it decides availability too.
   */
  getAssistant(sessionId: string, language?: string): Promise<SessionAssistantPanelDto>;

  /**
   * Host only. Applies a proposal, optionally with the host's correction of the points. A second
   * call returns the current state; a closed proposal answers 409 with its code.
   */
  confirmAssistantProposal(
    sessionId: string,
    proposalId: string,
    points?: number
  ): Promise<AssistantProposalDto>;

  /** Host only. Rejects a proposal; a second call returns it already rejected. */
  rejectAssistantProposal(sessionId: string, proposalId: string): Promise<AssistantProposalDto>;

  // ========== Enhanced Save/Resume (Issue #122) ==========

  /** Save complete session state: pause + snapshot + agent persist + recap */
  saveComplete(sessionId: string): Promise<SessionSaveResult>;

  /** Get session resume context with recap, scores, and photos */
  getResumeContext(sessionId: string): Promise<SessionResumeContext>;

  // ========== Game Night Improvvisata ==========

  /**
   * Submit a rule dispute and get an AI verdict.
   * POST /api/v1/game-night/sessions/{sessionId}/disputes
   */
  submitDispute(
    sessionId: string,
    description: string,
    raisedByPlayerName: string
  ): Promise<RuleDisputeResponse>;

  /**
   * Create a pause snapshot for the session.
   * POST /api/v1/game-night/sessions/{sessionId}/pause-snapshot
   */
  createPauseSnapshot(sessionId: string): Promise<CreatePauseSnapshotResponse>;

  // ========== Setup Wizard (Task 8) ==========

  /**
   * Generate a setup checklist for the session.
   * POST /api/v1/live-sessions/{sessionId}/setup-checklist
   */
  generateSetupChecklist(sessionId: string, playerCount: number): Promise<SetupChecklistData>;

  /**
   * Update the setup checklist for the session.
   * PUT /api/v1/live-sessions/{sessionId}/setup-checklist
   */
  updateSetupChecklist(sessionId: string, data: SetupChecklistData): Promise<void>;
}

export function createLiveSessionsClient({
  httpClient,
}: {
  httpClient: HttpClient;
}): LiveSessionsClient {
  return {
    // ========== Queries ==========

    async getActive() {
      const response = await httpClient.get<LiveSessionSummaryDto[]>(`${BASE}/active`);
      return z.array(LiveSessionSummaryDtoSchema).parse(response ?? []);
    },

    async getInProgress() {
      // 204: no game in progress. `get` answers null for it, as it does for a 401.
      return httpClient.get(`${BASE}/in-progress`, InProgressLiveSessionSchema);
    },

    async getSession(sessionId) {
      const response = await httpClient.get<LiveSessionDto>(
        `${BASE}/${encodeURIComponent(sessionId)}`
      );
      if (!response) throw new Error('Session not found');
      return LiveSessionDtoSchema.parse(response);
    },

    async getByCode(code) {
      const response = await httpClient.get<LiveSessionDto>(
        `${BASE}/code/${encodeURIComponent(code)}`
      );
      if (!response) throw new Error('Session not found');
      return LiveSessionDtoSchema.parse(response);
    },

    // PUBLIC — anonymous-safe; narrow DTO. Maps to GET /code/{code}/public (#2590).
    async getPublicByCode(code) {
      const response = await httpClient.get<PublicLiveSessionDto>(
        `${BASE}/code/${encodeURIComponent(code)}/public`
      );
      if (!response) throw new Error('Session not found');
      return PublicLiveSessionDtoSchema.parse(response);
    },

    async getScores(sessionId) {
      const response = await httpClient.get<LiveSessionRoundScoreDto[]>(
        `${BASE}/${encodeURIComponent(sessionId)}/scores`
      );
      return z.array(LiveSessionRoundScoreDtoSchema).parse(response ?? []);
    },

    async addDiary(sessionId, request) {
      const response = await httpClient.post<string>(
        `${BASE}/${encodeURIComponent(sessionId)}/diary`,
        request
      );
      return response as string;
    },

    async getDiary(sessionId) {
      const response = await httpClient.get<LiveSessionDiaryEntryDto[]>(
        `${BASE}/${encodeURIComponent(sessionId)}/diary`
      );
      return z.array(LiveSessionDiaryEntryDtoSchema).parse(response ?? []);
    },

    async getAssistant(sessionId, language) {
      const query = language ? `?language=${encodeURIComponent(language)}` : '';
      const response = await httpClient.get<unknown>(
        `${BASE}/${encodeURIComponent(sessionId)}/assistant${query}`
      );
      if (!response) throw new Error('Session not found');
      return SessionAssistantPanelDtoSchema.parse(response);
    },

    async confirmAssistantProposal(sessionId, proposalId, points) {
      const response = await httpClient.post<unknown>(
        `${BASE}/${encodeURIComponent(sessionId)}/assistant/proposals/${encodeURIComponent(proposalId)}/confirm`,
        points === undefined ? {} : { points }
      );
      return AssistantProposalDtoSchema.parse(response);
    },

    async rejectAssistantProposal(sessionId, proposalId) {
      const response = await httpClient.post<unknown>(
        `${BASE}/${encodeURIComponent(sessionId)}/assistant/proposals/${encodeURIComponent(proposalId)}/reject`
      );
      return AssistantProposalDtoSchema.parse(response);
    },

    async getDisputes(sessionId) {
      const response = await httpClient.get<unknown>(
        `${BASE}/${encodeURIComponent(sessionId)}/disputes`
      );
      if (!response) return [];
      return SessionDisputesResultSchema.parse(response).disputes;
    },

    async getPlayers(sessionId) {
      const response = await httpClient.get<LiveSessionPlayerDto[]>(
        `${BASE}/${encodeURIComponent(sessionId)}/players`
      );
      return z.array(LiveSessionPlayerDtoSchema).parse(response ?? []);
    },

    async getPhases(sessionId) {
      const response = await httpClient.get<TurnPhasesDto>(
        `${BASE}/${encodeURIComponent(sessionId)}/phases`
      );
      if (!response) throw new Error('Phases not found');
      return TurnPhasesDtoSchema.parse(response);
    },

    async getTools(sessionId) {
      const response = await httpClient.get<SessionToolsDto>(
        `${BASE}/${encodeURIComponent(sessionId)}/tools`
      );
      if (!response) throw new Error('Tools not found');
      return SessionToolsDtoSchema.parse(response);
    },

    async getGamePlaySummary(params) {
      const query =
        'gameId' in params
          ? `gameId=${encodeURIComponent(params.gameId)}`
          : `privateGameId=${encodeURIComponent(params.privateGameId)}`;
      const response = await httpClient.get(
        `${BASE}/game-summary?${query}`,
        GamePlaySummaryDtoSchema
      );
      // The client answers null only on a 401: there is no summary to show, as for a game never played.
      return response ?? { active: null, lastCompleted: null };
    },

    async getRecentCompanions() {
      const response = await httpClient.get(
        `${BASE}/recent-companions`,
        z.array(RecentCompanionDtoSchema)
      );
      return response ?? [];
    },

    // ========== Session Lifecycle ==========

    async createSession(request) {
      // #5315: never resent on a 502/503 or a dropped connection. The server may have created the game already, and
      // with `startImmediately` a second send would start a second one and spend the quota twice. The sheet shows the
      // error and the user decides whether to try again.
      const response = await httpClient.post<string>(`${BASE}`, request, undefined, {
        retry: { skipRetry: true },
      });
      return response as string;
    },

    async startSession(sessionId) {
      await httpClient.post(`${BASE}/${encodeURIComponent(sessionId)}/start`);
    },

    async pauseSession(sessionId) {
      await httpClient.post(`${BASE}/${encodeURIComponent(sessionId)}/pause`);
    },

    async resumeSession(sessionId) {
      await httpClient.post(`${BASE}/${encodeURIComponent(sessionId)}/resume`);
    },

    async completeSession(sessionId) {
      await httpClient.post(`${BASE}/${encodeURIComponent(sessionId)}/complete`);
    },

    async saveSession(sessionId) {
      await httpClient.post(`${BASE}/${encodeURIComponent(sessionId)}/save`);
    },

    // ========== Players ==========

    async addPlayer(sessionId, request) {
      const response = await httpClient.post<string>(
        `${BASE}/${encodeURIComponent(sessionId)}/players`,
        request
      );
      return response as string;
    },

    async removePlayer(sessionId, playerId) {
      await httpClient.delete(
        `${BASE}/${encodeURIComponent(sessionId)}/players/${encodeURIComponent(playerId)}`
      );
    },

    // #5368: never retried. A second send of an answer that went through finds no proposal and answers 404, which the
    // user would read as a failure.
    async acceptSeatProposal(sessionId) {
      await httpClient.post(
        `${BASE}/${encodeURIComponent(sessionId)}/seat-proposal/accept`,
        undefined,
        undefined,
        { retry: { skipRetry: true } }
      );
    },

    async declineSeatProposal(sessionId) {
      await httpClient.post(
        `${BASE}/${encodeURIComponent(sessionId)}/seat-proposal/decline`,
        undefined,
        undefined,
        { retry: { skipRetry: true } }
      );
    },

    async updateTurnOrder(sessionId, request) {
      await httpClient.put(`${BASE}/${encodeURIComponent(sessionId)}/turn-order`, request);
    },

    // ========== Teams ==========

    async createTeam(sessionId, request) {
      const response = await httpClient.post<string>(
        `${BASE}/${encodeURIComponent(sessionId)}/teams`,
        request
      );
      return response as string;
    },

    async assignPlayerToTeam(sessionId, teamId, playerId) {
      await httpClient.put(
        `${BASE}/${encodeURIComponent(sessionId)}/teams/${encodeURIComponent(teamId)}/players/${encodeURIComponent(playerId)}`,
        {}
      );
    },

    // ========== Scoring ==========

    async recordScore(sessionId, request) {
      // On a 204 the HTTP client returns `undefined`: a backend from before #5590 saved the score
      // and said nothing about what it replaced.
      const written: LiveSessionScoreWrite | undefined = await httpClient.post(
        `${BASE}/${encodeURIComponent(sessionId)}/scores`,
        request,
        LiveSessionScoreWriteSchema
      );
      return written ?? null;
    },

    async editScore(sessionId, request) {
      const written: LiveSessionScoreWrite | undefined = await httpClient.put(
        `${BASE}/${encodeURIComponent(sessionId)}/scores`,
        request,
        LiveSessionScoreWriteSchema
      );
      return written ?? null;
    },

    async undoScore(sessionId, request) {
      await httpClient.post(`${BASE}/${encodeURIComponent(sessionId)}/scores/undo`, request);
    },

    async updateGameState(sessionId, state) {
      await httpClient.put(`${BASE}/${encodeURIComponent(sessionId)}/game-state`, { state });
    },

    // ========== Turns & Phases ==========

    async advanceTurn(sessionId) {
      await httpClient.post(`${BASE}/${encodeURIComponent(sessionId)}/advance-turn`);
    },

    async advancePhase(sessionId) {
      await httpClient.post(`${BASE}/${encodeURIComponent(sessionId)}/advance-phase`);
    },

    async configurePhases(sessionId, request) {
      await httpClient.put(`${BASE}/${encodeURIComponent(sessionId)}/phases`, request);
    },

    // ========== Notes ==========

    async updateNotes(sessionId, request) {
      await httpClient.put(`${BASE}/${encodeURIComponent(sessionId)}/notes`, request);
    },

    // ========== Enhanced Save/Resume (Issue #122) ==========

    async saveComplete(sessionId) {
      const response = await httpClient.post<SessionSaveResult>(
        `${BASE}/${encodeURIComponent(sessionId)}/save-complete`
      );
      if (!response) throw new Error('Save complete failed');
      return SessionSaveResultSchema.parse(response);
    },

    async getResumeContext(sessionId) {
      const response = await httpClient.get<SessionResumeContext>(
        `${BASE}/${encodeURIComponent(sessionId)}/resume-context`
      );
      if (!response) throw new Error('Resume context not found');
      return SessionResumeContextSchema.parse(response);
    },

    // ========== Game Night Improvvisata ==========

    async submitDispute(sessionId, description, raisedByPlayerName) {
      // #4751: every attempt is a paid model call, and not an idempotent one. The server answers 503
      // when the arbitro gave no verdict or the AI gateway refused the call, and the HTTP client retries
      // 502/503 by default: one click would cost several model calls and a minute of spinner before the
      // message arrives. The player asks again with the button, if they want to.
      const response = await httpClient.post<RuleDisputeResponse>(
        `${GAME_NIGHT_BASE}/sessions/${encodeURIComponent(sessionId)}/disputes`,
        { description, raisedByPlayerName },
        undefined,
        { retry: { skipRetry: true } }
      );
      if (!response) throw new Error('Dispute submission failed');
      return RuleDisputeResponseSchema.parse(response);
    },

    async createPauseSnapshot(sessionId) {
      const response = await httpClient.post<CreatePauseSnapshotResponse>(
        `${GAME_NIGHT_BASE}/sessions/${encodeURIComponent(sessionId)}/save`,
        {}
      );
      if (!response) throw new Error('Pause snapshot creation failed');
      return CreatePauseSnapshotResponseSchema.parse(response);
    },

    // ========== Setup Wizard (Task 8) ==========

    async generateSetupChecklist(sessionId, playerCount) {
      const response = await httpClient.post<SetupChecklistData>(
        `${BASE}/${encodeURIComponent(sessionId)}/setup-checklist`,
        { playerCount }
      );
      if (!response) throw new Error('Setup checklist generation failed');
      return response;
    },

    async updateSetupChecklist(sessionId, data) {
      await httpClient.put(`${BASE}/${encodeURIComponent(sessionId)}/setup-checklist`, data);
    },
  };
}
