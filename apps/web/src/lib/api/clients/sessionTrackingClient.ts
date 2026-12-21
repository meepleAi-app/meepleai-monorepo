/**
 * Session Tracking API Client
 *
 * Issue #5041 — Sessions Redesign Phase 1
 *
 * Maps to SessionTrackingEndpoints.cs (legacy tools system).
 * Handles dice, cards, notes, chat, timer, media, and session tools.
 *
 * #3954: the methods whose route the backend does not have, and that nothing called, went:
 * `markPlayerReady`, `kickParticipant`, `assignRole`, `updatePlayerScore`, `rollDiceForPlayer`,
 * `getHand`, `getNotes`, `getNote`, `revealNote`, `hideNote`, `askAgent`, `flipCoin`, `spinWheel`.
 */

import { z } from 'zod';

import {
  SessionDtoSchema,
  SessionDetailsDtoSchema,
  ScoreEntryDtoSchema,
  ParticipantDtoSchema,
  PlayerNoteDtoSchema,
  ScoreboardDtoSchema,
  SessionSummaryDtoSchema,
  DiceRollResultDtoSchema,
  DiceRollHistoryDtoSchema,
  DeckDtoSchema,
  DrawnCardsDtoSchema,
  CardDtoSchema,
  GameSessionChatMessageDtoSchema,
  MediaDtoSchema,
  type SessionDto,
  type SessionDetailsDto,
  type ScoreEntryDto,
  type ParticipantDto,
  type PlayerNoteDto,
  type ScoreboardDto,
  type SessionSummaryDto,
  type DiceRollResultDto,
  type DiceRollHistoryDto,
  type DeckDto,
  type DrawnCardsDto,
  type CardDto,
  type GameSessionChatMessageDto,
  type MediaDto,
  type CreateSessionCommand,
  type AddParticipantCommand,
  type UpdateScoreCommand,
  type RollDiceCommand,
  type CreateDeckCommand,
  type DrawCardsCommand,
  type SaveNoteCommand,
  type SendChatMessageCommand,
  type FinalizeSessionCommand,
  TurnSummaryResultSchema,
  type TurnSummaryResult,
  type TurnSummaryRequest,
  CreateCheckpointResultSchema,
  ListCheckpointsResultSchema,
  RestoreCheckpointResultSchema,
  type CreateCheckpointRequest,
  type CreateCheckpointResult,
  type ListCheckpointsResult,
  type RestoreCheckpointResult,
} from '../schemas/session-tracking.schemas';

import type { HttpClient } from '../core/httpClient';

const BASE = '/api/v1/game-sessions';

export interface SessionTrackingClient {
  // ========== Session CRUD ==========

  /** Create a new game session */
  createSession(request: CreateSessionCommand): Promise<SessionDto>;

  /** Get session details */
  getSession(sessionId: string): Promise<SessionDetailsDto>;

  /** Get active session */
  getActiveSession(): Promise<SessionDto | null>;

  // #4939: no `getByCode` here. GET /game-sessions/code/{code} answers the full session to its participants
  // only, and no screen reads it; the join flow is `joinByCode` below.

  /** Join a session by code */
  joinByCode(code: string): Promise<void>;

  /** Get session history (paginated) */
  getHistory(options?: { limit?: number; offset?: number }): Promise<SessionSummaryDto[]>;

  /** Finalize a session */
  finalizeSession(sessionId: string, request?: FinalizeSessionCommand): Promise<void>;

  // ========== Turn Summary AI (Issue #277) ==========

  /** Generate an AI-powered turn summary */
  getTurnSummary(sessionId: string, request: TurnSummaryRequest): Promise<TurnSummaryResult>;

  // ========== Participants ==========

  /** Add a participant */
  addParticipant(sessionId: string, request: AddParticipantCommand): Promise<ParticipantDto>;

  // ========== Scores ==========

  /** Update a score */
  updateScore(sessionId: string, request: UpdateScoreCommand): Promise<ScoreEntryDto>;

  /** Get scoreboard */
  getScoreboard(sessionId: string): Promise<ScoreboardDto>;

  // ========== Dice ==========

  /** Roll dice for the session */
  rollDice(sessionId: string, request: RollDiceCommand): Promise<DiceRollResultDto>;

  /** Get dice roll history */
  getDiceHistory(sessionId: string): Promise<DiceRollHistoryDto[]>;

  // ========== Card Decks ==========

  /** Create a new card deck */
  createDeck(sessionId: string, request: CreateDeckCommand): Promise<DeckDto>;

  /** Get all decks */
  getDecks(sessionId: string): Promise<DeckDto[]>;

  /** Shuffle a deck */
  shuffleDeck(sessionId: string, deckId: string): Promise<void>;

  /** Draw cards from a deck */
  drawCards(sessionId: string, deckId: string, request: DrawCardsCommand): Promise<DrawnCardsDto>;

  /** Get discard pile */
  getDiscardPile(sessionId: string, deckId: string): Promise<CardDto[]>;

  /** Discard cards */
  discardCards(sessionId: string, deckId: string, cardIds: string[]): Promise<void>;

  // ========== Notes ==========

  /** Save a private note */
  saveNote(sessionId: string, request: SaveNoteCommand): Promise<PlayerNoteDto>;

  /** Delete a note */
  deleteNote(sessionId: string, noteId: string): Promise<void>;

  // ========== Chat ==========

  /** Get chat messages */
  getChatMessages(sessionId: string): Promise<GameSessionChatMessageDto[]>;

  /** Send a chat message */
  sendMessage(
    sessionId: string,
    request: SendChatMessageCommand
  ): Promise<GameSessionChatMessageDto>;

  /** Delete a chat message */
  deleteMessage(sessionId: string, messageId: string): Promise<void>;

  // ========== Timer ==========

  /** Start timer */
  startTimer(sessionId: string): Promise<void>;

  /** Pause timer */
  pauseTimer(sessionId: string): Promise<void>;

  /** Resume timer */
  resumeTimer(sessionId: string): Promise<void>;

  /** Reset timer */
  resetTimer(sessionId: string): Promise<void>;

  // ========== Media ==========

  /** Get session media */
  getMedia(sessionId: string): Promise<MediaDto[]>;

  /** Delete a media item */
  deleteMedia(sessionId: string, mediaId: string): Promise<void>;

  /** Update media caption */
  updateMediaCaption(sessionId: string, mediaId: string, caption: string): Promise<void>;

  // ========== Session Checkpoints (Issue #278) ==========

  /** Create a session checkpoint (deep save) */
  createCheckpoint(
    sessionId: string,
    request: CreateCheckpointRequest
  ): Promise<CreateCheckpointResult>;

  /** List all checkpoints for a session */
  listCheckpoints(sessionId: string): Promise<ListCheckpointsResult>;

  /** Restore session state from a checkpoint */
  restoreCheckpoint(sessionId: string, checkpointId: string): Promise<RestoreCheckpointResult>;

  // ========== SSE Streams ==========

  /** Get SSE stream URL for a session */
  getStreamUrl(sessionId: string): string;

  /** Get enhanced SSE stream URL */
  getEnhancedStreamUrl(sessionId: string): string;
}

export function createSessionTrackingClient({
  httpClient,
}: {
  httpClient: HttpClient;
}): SessionTrackingClient {
  return {
    // ========== Session CRUD ==========

    async createSession(request) {
      const response = await httpClient.post<SessionDto>(`${BASE}`, request);
      return SessionDtoSchema.parse(response);
    },

    async getSession(sessionId) {
      const response = await httpClient.get<SessionDetailsDto>(
        `${BASE}/${encodeURIComponent(sessionId)}`
      );
      if (!response) throw new Error('Session not found');
      return SessionDetailsDtoSchema.parse(response);
    },

    async getActiveSession() {
      return httpClient.get<SessionDto>(`${BASE}/active`, SessionDtoSchema);
    },

    async joinByCode(code) {
      await httpClient.post(`${BASE}/code/${encodeURIComponent(code)}/join`);
    },

    async getHistory(options) {
      const params = new URLSearchParams();
      if (options?.limit) params.set('limit', options.limit.toString());
      if (options?.offset) params.set('offset', options.offset.toString());
      const query = params.toString();
      const url = `${BASE}/history${query ? `?${query}` : ''}`;
      const response = await httpClient.get<SessionSummaryDto[]>(url);
      return z.array(SessionSummaryDtoSchema).parse(response ?? []);
    },

    async finalizeSession(sessionId, request) {
      await httpClient.post(`${BASE}/${encodeURIComponent(sessionId)}/finalize`, request ?? {});
    },

    // ========== Turn Summary AI (Issue #277) ==========

    async getTurnSummary(sessionId, request) {
      const response = await httpClient.post<TurnSummaryResult>(
        `${BASE}/${encodeURIComponent(sessionId)}/turn-summary`,
        request
      );
      return TurnSummaryResultSchema.parse(response);
    },

    // ========== Participants ==========

    async addParticipant(sessionId, request) {
      const response = await httpClient.post<ParticipantDto>(
        `${BASE}/${encodeURIComponent(sessionId)}/participants`,
        request
      );
      return ParticipantDtoSchema.parse(response);
    },

    // ========== Scores ==========

    async updateScore(sessionId, request) {
      const response = await httpClient.put<ScoreEntryDto>(
        `${BASE}/${encodeURIComponent(sessionId)}/scores`,
        request
      );
      return ScoreEntryDtoSchema.parse(response);
    },

    async getScoreboard(sessionId) {
      const response = await httpClient.get<ScoreboardDto>(
        `${BASE}/${encodeURIComponent(sessionId)}/scoreboard`
      );
      if (!response) throw new Error('Scoreboard not found');
      return ScoreboardDtoSchema.parse(response);
    },

    // ========== Dice ==========

    async rollDice(sessionId, request) {
      const response = await httpClient.post<DiceRollResultDto>(
        `${BASE}/${encodeURIComponent(sessionId)}/dice`,
        request
      );
      return DiceRollResultDtoSchema.parse(response);
    },

    async getDiceHistory(sessionId) {
      const response = await httpClient.get<DiceRollHistoryDto[]>(
        `${BASE}/${encodeURIComponent(sessionId)}/dice`
      );
      return z.array(DiceRollHistoryDtoSchema).parse(response ?? []);
    },

    // ========== Card Decks ==========

    async createDeck(sessionId, request) {
      const response = await httpClient.post<DeckDto>(
        `${BASE}/${encodeURIComponent(sessionId)}/decks`,
        request
      );
      return DeckDtoSchema.parse(response);
    },

    async getDecks(sessionId) {
      const response = await httpClient.get<DeckDto[]>(
        `${BASE}/${encodeURIComponent(sessionId)}/decks`
      );
      return z.array(DeckDtoSchema).parse(response ?? []);
    },

    async shuffleDeck(sessionId, deckId) {
      await httpClient.post(
        `${BASE}/${encodeURIComponent(sessionId)}/decks/${encodeURIComponent(deckId)}/shuffle`
      );
    },

    async drawCards(sessionId, deckId, request) {
      const response = await httpClient.post<DrawnCardsDto>(
        `${BASE}/${encodeURIComponent(sessionId)}/decks/${encodeURIComponent(deckId)}/draw`,
        request
      );
      return DrawnCardsDtoSchema.parse(response);
    },

    async getDiscardPile(sessionId, deckId) {
      const response = await httpClient.get<CardDto[]>(
        `${BASE}/${encodeURIComponent(sessionId)}/decks/${encodeURIComponent(deckId)}/discard`
      );
      return z.array(CardDtoSchema).parse(response ?? []);
    },

    async discardCards(sessionId, deckId, cardIds) {
      await httpClient.post(
        `${BASE}/${encodeURIComponent(sessionId)}/decks/${encodeURIComponent(deckId)}/discard`,
        { cardIds }
      );
    },

    // ========== Notes ==========

    async saveNote(sessionId, request) {
      const response = await httpClient.post<PlayerNoteDto>(
        `${BASE}/${encodeURIComponent(sessionId)}/private-notes`,
        request
      );
      return PlayerNoteDtoSchema.parse(response);
    },

    async deleteNote(sessionId, noteId) {
      await httpClient.delete(
        `${BASE}/${encodeURIComponent(sessionId)}/private-notes/${encodeURIComponent(noteId)}`
      );
    },

    // ========== Chat ==========

    async getChatMessages(sessionId) {
      const response = await httpClient.get<GameSessionChatMessageDto[]>(
        `${BASE}/${encodeURIComponent(sessionId)}/chat`
      );
      return z.array(GameSessionChatMessageDtoSchema).parse(response ?? []);
    },

    async sendMessage(sessionId, request) {
      const response = await httpClient.post<GameSessionChatMessageDto>(
        `${BASE}/${encodeURIComponent(sessionId)}/chat`,
        request
      );
      return GameSessionChatMessageDtoSchema.parse(response);
    },

    async deleteMessage(sessionId, messageId) {
      await httpClient.delete(
        `${BASE}/${encodeURIComponent(sessionId)}/chat/${encodeURIComponent(messageId)}`
      );
    },

    // ========== Timer ==========

    async startTimer(sessionId) {
      await httpClient.post(`${BASE}/${encodeURIComponent(sessionId)}/timer/start`);
    },

    async pauseTimer(sessionId) {
      await httpClient.post(`${BASE}/${encodeURIComponent(sessionId)}/timer/pause`);
    },

    async resumeTimer(sessionId) {
      await httpClient.post(`${BASE}/${encodeURIComponent(sessionId)}/timer/resume`);
    },

    async resetTimer(sessionId) {
      await httpClient.post(`${BASE}/${encodeURIComponent(sessionId)}/timer/reset`);
    },

    // ========== Media ==========

    async getMedia(sessionId) {
      const response = await httpClient.get<MediaDto[]>(
        `${BASE}/${encodeURIComponent(sessionId)}/media`
      );
      return z.array(MediaDtoSchema).parse(response ?? []);
    },

    async deleteMedia(sessionId, mediaId) {
      await httpClient.delete(
        `${BASE}/${encodeURIComponent(sessionId)}/media/${encodeURIComponent(mediaId)}`
      );
    },

    async updateMediaCaption(sessionId, mediaId, caption) {
      await httpClient.put(
        `${BASE}/${encodeURIComponent(sessionId)}/media/${encodeURIComponent(mediaId)}/caption`,
        { caption }
      );
    },

    // ========== Session Checkpoints (Issue #278) ==========

    async createCheckpoint(sessionId, request) {
      const response = await httpClient.post<CreateCheckpointResult>(
        `${BASE}/${encodeURIComponent(sessionId)}/checkpoints`,
        request
      );
      return CreateCheckpointResultSchema.parse(response);
    },

    async listCheckpoints(sessionId) {
      const response = await httpClient.get<ListCheckpointsResult>(
        `${BASE}/${encodeURIComponent(sessionId)}/checkpoints`
      );
      return ListCheckpointsResultSchema.parse(response);
    },

    async restoreCheckpoint(sessionId, checkpointId) {
      const response = await httpClient.post<RestoreCheckpointResult>(
        `${BASE}/${encodeURIComponent(sessionId)}/checkpoints/${encodeURIComponent(checkpointId)}/restore`,
        {}
      );
      return RestoreCheckpointResultSchema.parse(response);
    },

    // ========== SSE Streams ==========

    getStreamUrl(sessionId) {
      return `${BASE}/${encodeURIComponent(sessionId)}/stream`;
    },

    getEnhancedStreamUrl(sessionId) {
      return `${BASE}/${encodeURIComponent(sessionId)}/stream-enhanced`;
    },
  };
}
