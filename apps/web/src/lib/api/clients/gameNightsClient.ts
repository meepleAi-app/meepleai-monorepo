/**
 * Game Nights API Client
 * Issue #33 — P3 Game Night Frontend
 */

import { z } from 'zod';

import { UnauthorizedError } from '../core/errors';
import {
  ConflictCheckDtoSchema,
  GameNightDtoSchema,
  GameNightLiveDtoSchema,
  GameNightGuestInvitationDtoSchema,
  GameNightRsvpDtoSchema,
  GameNightPhotoDtoSchema,
  GameNightPhotoUploadResultSchema,
  GameNightShareLinkDtoSchema,
  GameNightSummaryDtoSchema,
  GameNightVoteTallyDtoSchema,
  RegularDtoSchema,
  StartGameNightSessionResultSchema,
  type ConflictCheckDto,
  type CreateGameNightInput,
  type GameNightDto,
  type GameNightLiveDto,
  type GameNightPhotoDto,
  type GameNightPhotoUploadResult,
  type GameNightGuestInvitationDto,
  type GameNightRsvpDto,
  type GameNightShareLinkDto,
  type GameNightSummaryDto,
  type GameNightVoteTallyDto,
  type RegularDto,
  type RsvpStatus,
  type StartGameNightSessionResult,
  type UpdateGameNightInput,
} from '../schemas/game-nights.schemas';

import type { HttpClient } from '../core/httpClient';

/** The 409 code of a night that cannot be cancelled while one of its games is being played (#4780). */
export const GAME_NIGHT_HAS_LIVE_GAME_CODE = 'game_night_has_live_game';

export interface GameNightsClient {
  getUpcoming(): Promise<GameNightDto[]>;
  // F20 #1974: dashboard "Recenti" slot — recently completed game nights.
  getCompleted(limit?: number): Promise<GameNightDto[]>;
  getMine(): Promise<GameNightDto[]>;
  getById(id: string): Promise<GameNightDto>;
  // #2633 Slice B: night-live read model (header + session progression).
  getLive(id: string): Promise<GameNightLiveDto>;
  // #2633 WS1 DEC-10: start the next planned game (throws ConflictError on 409 max-live).
  // #4780 PR 4: guestInvitationIds — the email invitations accepted without an account the organizer seats as guests.
  startNextGame(
    gameNightId: string,
    gameId: string,
    gameTitle: string,
    guestInvitationIds?: readonly string[]
  ): Promise<StartGameNightSessionResult>;
  getRsvps(id: string): Promise<GameNightRsvpDto[]>;
  // #4706: guests invited by email, organizer only (403 for anyone else).
  getGuestInvitations(id: string): Promise<GameNightGuestInvitationDto[]>;
  // #4721: the organizer withdraws a pending or accepted emailed invitation (409 for a declined or expired one).
  cancelGuestInvitation(id: string, invitationId: string): Promise<void>;
  /** #4706: sends a pending invitation by email again, with the same link. At most once an hour (429). */
  resendGuestInvitation(id: string, invitationId: string): Promise<void>;
  create(data: CreateGameNightInput): Promise<string>;
  update(id: string, data: UpdateGameNightInput): Promise<void>;
  publish(id: string): Promise<void>;
  // #4780: 409 `GAME_NIGHT_HAS_LIVE_GAME_CODE` while a game of the night is being played.
  cancel(id: string): Promise<void>;
  invite(id: string, userIds: string[]): Promise<void>;
  rsvp(id: string, response: RsvpStatus): Promise<void>;
  // Issue #950 W1-PR2 wizard hooks
  getRegulars(limit?: number): Promise<RegularDto[]>;
  checkConflict(at: string): Promise<ConflictCheckDto>;
  // Issue #2700 — candidate voting (approval model)
  getVoteTally(gameNightId: string): Promise<GameNightVoteTallyDto>;
  castVote(gameNightId: string, candidateGameId: string): Promise<void>;
  retractVote(gameNightId: string, candidateGameId: string): Promise<void>;
  resolveVotingTie(gameNightId: string, winningCandidateGameId: string): Promise<void>;
  // Issue #2702 — summary + share-token + archive
  getSummary(gameNightId: string): Promise<GameNightSummaryDto>;
  getSharedSummary(token: string): Promise<GameNightSummaryDto>;
  generateShareToken(gameNightId: string): Promise<GameNightShareLinkDto>;
  revokeShareToken(gameNightId: string): Promise<void>;
  setArchived(gameNightId: string, archived: boolean): Promise<void>;
  // Issue #2724 — recap photo gallery
  getPhotos(gameNightId: string): Promise<GameNightPhotoDto[]>;
  getSharedPhotos(token: string): Promise<GameNightPhotoDto[]>;
  uploadPhoto(
    gameNightId: string,
    file: Blob,
    opts?: { caption?: string; extractScoreFromPhoto?: boolean }
  ): Promise<GameNightPhotoUploadResult>;
  deletePhoto(gameNightId: string, photoId: string): Promise<void>;
}

export function createGameNightsClient({
  httpClient,
}: {
  httpClient: HttpClient;
}): GameNightsClient {
  return {
    async getUpcoming() {
      const data = await httpClient.get<GameNightDto[]>('/api/v1/game-nights');
      return z.array(GameNightDtoSchema).parse(data ?? []);
    },

    async getCompleted(limit) {
      // F20 #1974: dashboard "Recenti" slot. `limit` is forwarded as a
      // query param; the BE clamps to [1, 50] and defaults to 5 when
      // omitted.
      const url =
        limit != null
          ? `/api/v1/game-nights/completed?limit=${limit}`
          : '/api/v1/game-nights/completed';
      const data = await httpClient.get<GameNightDto[]>(url);
      return z.array(GameNightDtoSchema).parse(data ?? []);
    },

    async getMine() {
      const data = await httpClient.get<GameNightDto[]>('/api/v1/game-nights/mine');
      return z.array(GameNightDtoSchema).parse(data ?? []);
    },

    async getById(id) {
      const data = await httpClient.get<GameNightDto>(`/api/v1/game-nights/${id}`);
      return GameNightDtoSchema.parse(data);
    },

    async getLive(id) {
      // #2633 Slice B (LD-10): httpClient.get returns null on a 401 (optional-auth
      // path). Detect it BEFORE parsing so a lapsed session surfaces as a typed
      // UnauthorizedError, not a SchemaValidationError masquerading as a 500.
      const data = await httpClient.get<GameNightLiveDto>(`/api/v1/game-nights/${id}/live`);
      if (data === null) {
        throw new UnauthorizedError({
          message: 'Authentication required to view the night-live state.',
        });
      }
      return GameNightLiveDtoSchema.parse(data);
    },

    async startNextGame(gameNightId, gameId, gameTitle, guestInvitationIds) {
      // POST throws ConflictError (statusCode 409, code MAX_LIVE_SESSIONS_EXCEEDED) when a
      // session is already live — the caller discriminates on that to mount the blocked modal.
      const data = await httpClient.post<StartGameNightSessionResult>(
        `/api/v1/game-nights/${gameNightId}/sessions`,
        guestInvitationIds && guestInvitationIds.length > 0
          ? { gameId, gameTitle, guestInvitationIds }
          : { gameId, gameTitle }
      );
      if (data === null) {
        throw new UnauthorizedError({ message: 'Authentication required to start a game.' });
      }
      return StartGameNightSessionResultSchema.parse(data);
    },

    async getRsvps(id) {
      const data = await httpClient.get<GameNightRsvpDto[]>(`/api/v1/game-nights/${id}/rsvps`);
      return z.array(GameNightRsvpDtoSchema).parse(data ?? []);
    },

    async getGuestInvitations(id) {
      const data = await httpClient.get<GameNightGuestInvitationDto[]>(
        `/api/v1/game-nights/${id}/guest-invitations`
      );
      return z.array(GameNightGuestInvitationDtoSchema).parse(data ?? []);
    },

    async cancelGuestInvitation(id, invitationId) {
      await httpClient.delete(`/api/v1/game-nights/${id}/guest-invitations/${invitationId}`);
    },

    async resendGuestInvitation(id, invitationId) {
      await httpClient.post(`/api/v1/game-nights/${id}/guest-invitations/${invitationId}/resend`);
    },

    async create(input) {
      return await httpClient.post<string>('/api/v1/game-nights', input);
    },

    async update(id, input) {
      await httpClient.put(`/api/v1/game-nights/${id}`, input);
    },

    async publish(id) {
      await httpClient.post(`/api/v1/game-nights/${id}/publish`, {});
    },

    async cancel(id) {
      await httpClient.post(`/api/v1/game-nights/${id}/cancel`, {});
    },

    async invite(id, userIds) {
      await httpClient.post(`/api/v1/game-nights/${id}/invite`, { invitedUserIds: userIds });
    },

    async rsvp(id, response) {
      await httpClient.post(`/api/v1/game-nights/${id}/rsvp`, { response });
    },

    async getRegulars(limit) {
      const query = limit !== undefined ? `?limit=${limit}` : '';
      const data = await httpClient.get<RegularDto[]>(`/api/v1/game-nights/regulars${query}`);
      return z.array(RegularDtoSchema).parse(data ?? []);
    },

    async checkConflict(at) {
      const data = await httpClient.get<ConflictCheckDto>(
        `/api/v1/game-nights/check-conflict?at=${encodeURIComponent(at)}`
      );
      return ConflictCheckDtoSchema.parse(data);
    },

    async getVoteTally(gameNightId) {
      const data = await httpClient.get<GameNightVoteTallyDto>(
        `/api/v1/game-nights/${gameNightId}/votes/tally`
      );
      return GameNightVoteTallyDtoSchema.parse(data);
    },

    async castVote(gameNightId, candidateGameId) {
      await httpClient.post(`/api/v1/game-nights/${gameNightId}/votes`, { candidateGameId });
    },

    async retractVote(gameNightId, candidateGameId) {
      await httpClient.delete(`/api/v1/game-nights/${gameNightId}/votes/${candidateGameId}`);
    },

    async resolveVotingTie(gameNightId, winningCandidateGameId) {
      await httpClient.post(`/api/v1/game-nights/${gameNightId}/votes/resolve-tie`, {
        winningCandidateGameId,
      });
    },

    async getSummary(gameNightId) {
      const data = await httpClient.get<GameNightSummaryDto>(
        `/api/v1/game-nights/${gameNightId}/summary`
      );
      return GameNightSummaryDtoSchema.parse(data);
    },

    async getSharedSummary(token) {
      const data = await httpClient.get<GameNightSummaryDto>(
        `/api/v1/game-nights/shared/${token}/summary`
      );
      return GameNightSummaryDtoSchema.parse(data);
    },

    async generateShareToken(gameNightId) {
      const data = await httpClient.post<GameNightShareLinkDto>(
        `/api/v1/game-nights/${gameNightId}/share-token`,
        {}
      );
      return GameNightShareLinkDtoSchema.parse(data);
    },

    async revokeShareToken(gameNightId) {
      await httpClient.delete(`/api/v1/game-nights/${gameNightId}/share-token`);
    },

    async setArchived(gameNightId, archived) {
      await httpClient.post(`/api/v1/game-nights/${gameNightId}/archive`, { archived });
    },

    async getPhotos(gameNightId) {
      const data = await httpClient.get<GameNightPhotoDto[]>(
        `/api/v1/game-nights/${gameNightId}/photos`
      );
      return GameNightPhotoDtoSchema.array().parse(data);
    },

    async getSharedPhotos(token) {
      const data = await httpClient.get<GameNightPhotoDto[]>(
        `/api/v1/game-nights/shared/${token}/photos`
      );
      return GameNightPhotoDtoSchema.array().parse(data);
    },

    // Multipart upload — raw fetch (httpClient does not support FormData). Relative URL
    // through the Next.js proxy avoids CORS; credentials carry the session cookie.
    async uploadPhoto(gameNightId, file, opts = {}) {
      const form = new FormData();
      form.append('file', file, file instanceof File ? file.name : 'photo.jpg');
      if (opts.extractScoreFromPhoto) form.append('extractScoreFromPhoto', 'true');
      if (opts.caption) form.append('caption', opts.caption);

      const res = await fetch(`/api/v1/game-nights/${gameNightId}/photos`, {
        method: 'POST',
        body: form,
        credentials: 'include',
      });
      if (!res.ok) {
        const error = await res.json().catch(() => ({ message: 'Failed to upload photo' }));
        throw new Error(error.error || error.message || 'Failed to upload photo');
      }
      return GameNightPhotoUploadResultSchema.parse(await res.json());
    },

    async deletePhoto(gameNightId, photoId) {
      await httpClient.delete(`/api/v1/game-nights/${gameNightId}/photos/${photoId}`);
    },
  };
}
