/**
 * Play Records API Schemas
 *
 * Zod schemas for validating Play Records API responses and requests.
 * Issue #3892: Frontend UI + Statistics Dashboard
 *
 * Backend: GameManagement bounded context (Issues #3888-3891)
 */

import { z } from 'zod';

import { GameIdString } from './common.schemas';

// ========== Enums ==========

export const PlayRecordStatusSchema = z.enum(['Planned', 'InProgress', 'Completed', 'Archived']);
export type PlayRecordStatus = z.infer<typeof PlayRecordStatusSchema>;

export const PlayRecordVisibilitySchema = z.enum(['Private', 'Group']);
export type PlayRecordVisibility = z.infer<typeof PlayRecordVisibilitySchema>;

// ========== Value Objects ==========

export const SessionScoreSchema = z.object({
  dimension: z.string().min(1),
  value: z.number().int(),
  unit: z.string().nullable(),
});
export type SessionScore = z.infer<typeof SessionScoreSchema>;

export const SessionScoringConfigSchema = z.object({
  enabledDimensions: z.array(z.string()),
  dimensionUnits: z.record(z.string(), z.string()),
});
export type SessionScoringConfig = z.infer<typeof SessionScoringConfigSchema>;

export const SessionPlayerSchema = z.object({
  id: z.string().uuid(),
  userId: z.string().uuid().nullable(),
  displayName: z.string(),
  scores: z.array(SessionScoreSchema),
  // #1663 Phase 1: derived from the "points" dimension (null if absent).
  // Optional during BE rollout; tighten once the BE ships the field.
  totalScore: z.number().int().nullable().optional(),
});
export type SessionPlayer = z.infer<typeof SessionPlayerSchema>;

// #1663: outcome classification for a record. "competitive" when any player
// carries a "wins" dimension or, without it, someone won on the totals (#4755);
// "none" when nobody won: cooperative, solo, unscored, everyone on the same total.
export const PlayRecordOutcomeTypeSchema = z.enum(['competitive', 'none']);
export type PlayRecordOutcomeType = z.infer<typeof PlayRecordOutcomeTypeSchema>;

// #2436 PR-C: photo attached to a play record (read path). url/thumbnailUrl are
// presigned download URLs (or raw paths on local storage).
export const PlayRecordPhotoSchema = z.object({
  id: z.string().uuid(),
  url: z.string(),
  thumbnailUrl: z.string().nullable(),
  ocrText: z.string().nullable(),
  caption: z.string().nullable(),
  // #5515: null when the uploader deleted the account; the photo stays with the record.
  uploadedByUserId: z.string().uuid().nullable(),
  uploadedAt: z.string(),
});
export type PlayRecordPhoto = z.infer<typeof PlayRecordPhotoSchema>;

// ========== Version History ==========

// #2437-3: a single audit snapshot returned by GET /play-records/{id}/versions
export const PlayRecordVersionSchema = z.object({
  versionNumber: z.number().int(),
  sessionDate: z.string(),
  notes: z.string().nullable(),
  location: z.string().nullable(),
  createdAt: z.string(),
  // #5515: null when the account of who made the change is gone; the version stays in the history.
  createdByUserId: z.string().uuid().nullable(),
});
export type PlayRecordVersion = z.infer<typeof PlayRecordVersionSchema>;

// ========== Share Link ==========

// #2437-2: response from POST /play-records/{id}/share
export const ShareLinkResponseSchema = z.object({
  shareToken: z.string(),
  shareUrl: z.string(),
});
export type ShareLinkResponse = z.infer<typeof ShareLinkResponseSchema>;

// ========== DTOs ==========

export const PlayRecordDtoSchema = z.object({
  id: z.string().uuid(),
  gameId: GameIdString.nullable(),
  gameName: z.string(),
  sessionDate: z.string(),
  duration: z.string().nullable(), // .NET TimeSpan (e.g., "02:30:00") or ISO 8601 (e.g., "PT2H30M")
  status: PlayRecordStatusSchema,
  players: z.array(SessionPlayerSchema),
  scoringConfig: SessionScoringConfigSchema,
  createdByUserId: z.string().uuid().nullable(), // #5369: null when the creator's account was deleted
  visibility: PlayRecordVisibilitySchema,
  startTime: z.string().nullable(),
  endTime: z.string().nullable(),
  notes: z.string().nullable(),
  location: z.string().nullable(),
  createdAt: z.string(),
  updatedAt: z.string(),
  // #1663 Phase 1: derived on-read (winner = players with "wins" dimension > 0;
  // #4755: without "wins", the players on the highest total, when someone is below it).
  // BE always emits these (PlayRecordDtoMapper -> PlayRecordOutcomeCalculator); required (#3087).
  winnerPlayerIds: z.array(z.string().uuid()),
  outcomeType: PlayRecordOutcomeTypeSchema,
  // #2436 PR-C: photos exposed on read. Optional during BE rollout; tighten later.
  photos: z.array(PlayRecordPhotoSchema).optional(),
  // #2437-1: Postgres xmin optimistic-concurrency token (uint). Optional during rollout.
  xmin: z.number().int().nonnegative().optional(),
  // #2437-2: current share token (null when not shared). Creator-only meaningful.
  shareToken: z.string().nullable().optional(),
});
export type PlayRecordDto = z.infer<typeof PlayRecordDtoSchema>;

export const PlayRecordSummarySchema = z.object({
  id: z.string().uuid(),
  gameName: z.string(),
  sessionDate: z.string(),
  duration: z.string().nullable(),
  status: PlayRecordStatusSchema,
  playerCount: z.number().int().nonnegative(),
  // #1663 Phase 1: enable cover/deep-link + outcome badge in the list view.
  // BE always emits these (PlayRecordSummaryDto non-nullable); required (#3087).
  // gameId stays nullable (freeform records) but is always present, matching the detail schema.
  gameId: GameIdString.nullable(),
  winnerPlayerIds: z.array(z.string().uuid()),
  outcomeType: PlayRecordOutcomeTypeSchema,
});
export type PlayRecordSummary = z.infer<typeof PlayRecordSummarySchema>;

// #1663 Phase 2: per-game win/play stats keyed by gameId (gameName fallback).
export const GameWinStatsSchema = z.object({
  gameId: GameIdString.nullable(),
  gameName: z.string(),
  played: z.number().int().nonnegative(),
  won: z.number().int().nonnegative(),
});
export type GameWinStats = z.infer<typeof GameWinStatsSchema>;

export const GamePlayCountSchema = z.object({
  gameId: GameIdString.nullable(),
  gameName: z.string(),
  plays: z.number().int().nonnegative(),
});
export type GamePlayCount = z.infer<typeof GamePlayCountSchema>;

// #1550 Phase 2: monthly win-rate trend bucket (ISO YYYY-MM key, rate in [0, 1]).
export const MonthlyWinRateSchema = z.object({
  month: z.string().regex(/^\d{4}-\d{2}$/),
  winRate: z.number().min(0).max(1),
});
export type MonthlyWinRate = z.infer<typeof MonthlyWinRateSchema>;

export const PlayerStatisticsSchema = z.object({
  totalSessions: z.number().int().nonnegative(),
  totalWins: z.number().int().nonnegative(),
  gamePlayCounts: z.record(z.string(), z.number().int()),
  averageScoresByGame: z.record(z.string(), z.number()),
  // #1663 Phase 2: new fields, optional during BE rollout.
  totalDurationMinutes: z.number().int().nonnegative().optional(),
  winByGame: z.array(GameWinStatsSchema).optional(),
  mostPlayedGames: z.array(GamePlayCountSchema).optional(),
  // #1540 / #1541 / #1550: extended for /players/[id] v2 surface, optional during
  // BE rollout. `leaderboardRank` is `null` for unranked users (0 sessions);
  // `favoriteAgentName` is `null` when the user has 0 chat threads with an agent;
  // `winRateTrend` is empty when there are no completed sessions in the last 6 months.
  leaderboardRank: z.number().int().nullable().optional(),
  favoriteAgentName: z.string().nullable().optional(),
  winRateTrend: z.array(MonthlyWinRateSchema).optional(),
});
export type PlayerStatistics = z.infer<typeof PlayerStatisticsSchema>;

// ========== Request DTOs ==========

export const CreatePlayRecordRequestSchema = z.object({
  gameId: GameIdString.optional(),
  gameName: z.string().min(1).max(255),
  sessionDate: z.string(),
  visibility: PlayRecordVisibilitySchema,
  groupId: z.string().uuid().optional(),
  scoringDimensions: z.array(z.string()).optional(),
  dimensionUnits: z.record(z.string(), z.string()).optional(),
});
export type CreatePlayRecordRequest = z.infer<typeof CreatePlayRecordRequestSchema>;

export const AddPlayerRequestSchema = z.object({
  userId: z.string().uuid().optional(),
  displayName: z.string().min(1).max(50),
});
export type AddPlayerRequest = z.infer<typeof AddPlayerRequestSchema>;

export const RecordScoreRequestSchema = z.object({
  playerId: z.string().uuid(),
  dimension: z.string().min(1),
  value: z.number().int(),
  unit: z.string().optional(),
});
export type RecordScoreRequest = z.infer<typeof RecordScoreRequestSchema>;

export const UpdatePlayRecordRequestSchema = z.object({
  sessionDate: z.string().optional(),
  notes: z.string().max(2000).optional(),
  location: z.string().max(255).optional(),
  // #2437-1: Postgres xmin optimistic-concurrency token (uint). Optional during rollout.
  xmin: z.number().int().nonnegative().optional(),
});
export type UpdatePlayRecordRequest = z.infer<typeof UpdatePlayRecordRequestSchema>;

// ========== Response DTOs ==========

export const PlayHistoryResponseSchema = z.object({
  records: z.array(PlayRecordSummarySchema),
  totalCount: z.number().int().nonnegative(),
  page: z.number().int().positive(),
  pageSize: z.number().int().positive(),
  totalPages: z.number().int().nonnegative(),
});
export type PlayHistoryResponse = z.infer<typeof PlayHistoryResponseSchema>;

// ========== Form Schemas (Client-side validation) ==========

export const SessionCreateFormSchema = z.object({
  gameType: z.enum(['catalog', 'freeform']),
  gameId: GameIdString.optional(),
  // Allow empty string during multi-step navigation; per-step validation enforces non-empty.
  gameName: z.string().max(255),
  // #4788: the date field can be emptied, which leaves `null` here at runtime (the type says `Date`: read it
  // with `instanceof Date`, as the form does) and asks for a date. The message is Italian and does not go
  // through `t()`, like the one for an empty game name in `SessionCreateForm`.
  sessionDate: z.date({ error: 'Scegli la data della partita' }),
  visibility: PlayRecordVisibilitySchema,
  groupId: z.string().uuid().optional(),
  enableScoring: z.boolean().optional(),
  scoringDimensions: z.array(z.string()).optional(),
  dimensionUnits: z.record(z.string(), z.string()).optional(),
  notes: z.string().max(2000).optional(),
  location: z.string().max(255).optional(),
});
export type SessionCreateForm = z.infer<typeof SessionCreateFormSchema>;

export const PlayerAddFormSchema = z
  .object({
    playerType: z.enum(['user', 'guest']),
    userId: z.string().uuid().optional(),
    displayName: z.string().min(1, 'Name is required').max(50),
  })
  .refine(
    data => {
      // If user type, userId must be provided
      if (data.playerType === 'user' && !data.userId) return false;
      return true;
    },
    {
      message: 'User selection required for registered players',
    }
  );
export type PlayerAddForm = z.infer<typeof PlayerAddFormSchema>;

export const ScoreInputFormSchema = z.object({
  scores: z.array(
    z.object({
      playerId: z.string().uuid(),
      dimension: z.string(),
      value: z.number().int().nonnegative('Score must be non-negative'),
      unit: z.string().optional(),
    })
  ),
});
export type ScoreInputForm = z.infer<typeof ScoreInputFormSchema>;
