/**
 * Games & Sessions API Schemas (FE-IMP-005)
 *
 * Zod schemas for validating GameManagement bounded context responses.
 * Covers: Games CRUD, Sessions, BoardGameGeek integration
 */

import { z } from 'zod';

import { GameIdString } from './common.schemas';

// ========== Game Entity ==========

export const GameSchema = z.object({
  id: GameIdString,
  title: z.string().min(1),
  publisher: z.string().nullable(),
  yearPublished: z.number().int().nullable(),
  // #4158: the shared catalog stores players and play time as non-nullable ints
  // (SharedGameEntity) and uses 0 for "unknown" — Chess in the local catalog has
  // play time 0. With .positive() one such game made the whole page fail.
  minPlayers: z.number().int().nonnegative().nullable(),
  maxPlayers: z.number().int().nonnegative().nullable(),
  minPlayTimeMinutes: z.number().int().nonnegative().nullable(),
  maxPlayTimeMinutes: z.number().int().nonnegative().nullable(),
  // API returns 0 for unknown/unsynced bgg ids (not nullable on the wire);
  // accept 0 as a sentinel rather than rejecting it via .positive().
  bggId: z.number().int().nonnegative().nullable(),
  createdAt: z.string().datetime({ offset: true }),
  // Issue #1830: UI-003 GameCard enhancements
  // Accept empty string as a sentinel for "no image" — the BE returns "" rather
  // than null for some catalogue rows (#2247 follow-up: schema validation
  // failed and broke the /library page badge wiring downstream).
  imageUrl: z.string().nullable().optional(),
  // Admin Wizard: Game icon URL
  iconUrl: z.string().nullable().optional(),
  description: z.string().nullable().optional(),
  faqCount: z.number().int().nonnegative().nullable().optional(),
  averageRating: z.number().nullable().optional(),
  // Issue #2373: SharedGameCatalog integration
  sharedGameId: GameIdString.nullable().optional(),
  // Issue #3481: Publication workflow fields
  isPublished: z.boolean().optional(),
  approvalStatus: z.string().nullable().optional(),
  publishedAt: z.string().nullable().optional(),
  // S2 — true when game has indexed KB (AI-ready); mirrors SharedGameSchema field
  hasKnowledgeBase: z.boolean().optional(),
});

export type Game = z.infer<typeof GameSchema>;

export const PaginatedGamesResponseSchema = z.object({
  games: z.array(GameSchema),
  total: z.number().int().nonnegative(),
  page: z.number().int().positive(),
  pageSize: z.number().int().positive(),
  totalPages: z.number().int().nonnegative(),
});

export type PaginatedGamesResponse = z.infer<typeof PaginatedGamesResponseSchema>;

// Simple array response (used by getAll())
export const GamesArrayResponseSchema = z.array(GameSchema);
export type GamesArrayResponse = z.infer<typeof GamesArrayResponseSchema>;

// ========== Game Leaderboard (Issue #1467) ==========

export const GameLeaderboardEntrySchema = z.object({
  playerId: z.string().uuid(),
  displayName: z.string(),
  initials: z.string(),
  wins: z.number().int().nonnegative(),
  plays: z.number().int().nonnegative(),
  avgScore: z.number().nullable(),
  lastPlayedAt: z.string().datetime({ offset: true }),
});

export type GameLeaderboardEntry = z.infer<typeof GameLeaderboardEntrySchema>;

export const GameLeaderboardResponseSchema = z.object({
  gameId: GameIdString,
  entries: z.array(GameLeaderboardEntrySchema),
  returnedCount: z.number().int().nonnegative(),
  since: z.string().datetime({ offset: true }).nullable(),
});

export type GameLeaderboardResponse = z.infer<typeof GameLeaderboardResponseSchema>;

// ========== Game Sessions ==========

export const SessionPlayerDtoSchema = z.object({
  // Gate B (Wave D.2): id field present when backend SessionTracking returns
  // participant IDs alongside player display info. Optional for backward compat
  // with older responses that omit the field.
  id: z.string().optional(),
  playerName: z.string().min(1),
  playerOrder: z.number().int().nonnegative(),
  color: z.string().nullable(),
});

export type SessionPlayerDto = z.infer<typeof SessionPlayerDtoSchema>;

// #3022: player aligned to scoreData.playerId (LiveGameSession player), carrying the
// display name + color needed to render per-player scores in the summary flavor.
export const ScorePlayerDtoSchema = z.object({
  id: z.string(),
  displayName: z.string(),
  color: z.string().nullable(),
});

export type ScorePlayerDto = z.infer<typeof ScorePlayerDtoSchema>;

export const GameSessionDtoSchema = z.object({
  id: z.string().uuid(),
  // #5315: null when the session is played on a private game (GameSession.PrivateGameId), and in
  // history when that private game was deleted. One non-nullable row rejected the whole response.
  gameId: GameIdString.nullable(),
  status: z.string().min(1),
  startedAt: z.string().datetime({ offset: true }),
  completedAt: z.string().datetime({ offset: true }).nullable(),
  playerCount: z.number().int().positive(),
  players: z.array(SessionPlayerDtoSchema),
  winnerName: z.string().nullable(),
  notes: z.string().nullable(),
  durationMinutes: z.number().int().nonnegative(),
  // #2389 Block B: polymorphic scoring config exposed by Block A BE evolution.
  // Both fields are nullable strings (scoreData is a JSON-encoded payload).
  scoringType: z.string().nullable().optional(),
  scoreData: z.string().nullable().optional(),
  // #2483 Task 1 BE: turnOrderType derived from the game's toolkit (static for the session).
  // Null when the game has no toolkit wired. Path B: no SignalR event, populated from DTO.
  turnOrderType: z.string().nullable().optional(),
  // #3022: summary flavor identity + score-aligned players (single-session GET only).
  gameSlug: z.string().nullable().optional(),
  gameName: z.string().nullable().optional(),
  scorePlayers: z.array(ScorePlayerDtoSchema).nullable().optional(),
  // #4156: the id of the live session this GameSession is the companion of. The pages under
  // /sessions/[id] read a LiveGameSession, so links built from a GameSession use this id.
  // Null when no live session correlates (legacy or non-live sessions): then there is no link.
  liveSessionId: z.string().uuid().nullable().optional(),
});

export type GameSessionDto = z.infer<typeof GameSessionDtoSchema>;

export const PaginatedSessionsResponseSchema = z.object({
  sessions: z.array(GameSessionDtoSchema),
  total: z.number().int().nonnegative(),
  page: z.number().int().positive(),
  pageSize: z.number().int().positive(),
});

export type PaginatedSessionsResponse = z.infer<typeof PaginatedSessionsResponseSchema>;

// ========== Game FAQs (Issue #2028) ==========

export const GameFAQSchema = z.object({
  id: z.string().uuid(),
  gameId: GameIdString,
  question: z.string().min(1).max(500),
  answer: z.string().min(1).max(5000),
  upvotes: z.number().int().nonnegative(),
  createdAt: z.string().datetime({ offset: true }),
  updatedAt: z.string().datetime({ offset: true }).nullable(),
});

export type GameFAQ = z.infer<typeof GameFAQSchema>;

export const GetGameFAQsResultSchema = z.object({
  faqs: z.array(GameFAQSchema),
  totalCount: z.number().int().nonnegative(),
});

export type GetGameFAQsResult = z.infer<typeof GetGameFAQsResultSchema>;

// ========== BoardGameGeek API ==========

export const BggSearchResultSchema = z.object({
  bggId: z.number().int().positive(),
  name: z.string().min(1),
  yearPublished: z.number().int().nullable(),
  thumbnailUrl: z.string().nullable(),
  type: z.string().min(1),
});

export type BggSearchResult = z.infer<typeof BggSearchResultSchema>;

export const BggSearchResponseSchema = z.object({
  results: z.array(BggSearchResultSchema),
  total: z.number().int().nonnegative(),
  page: z.number().int().positive(),
  pageSize: z.number().int().positive(),
  totalPages: z.number().int().nonnegative(),
});

export type BggSearchResponse = z.infer<typeof BggSearchResponseSchema>;

export const BatchThumbnailsResponseSchema = z.record(z.string(), z.string().url().nullable());

export type BatchThumbnailsResponse = z.infer<typeof BatchThumbnailsResponseSchema>;

export const BggGameDetailsSchema = z.object({
  bggId: z.number().int().positive(),
  name: z.string().min(1),
  description: z.string().nullable(),
  yearPublished: z.number().int().nullable(),
  minPlayers: z.number().int().positive().nullable(),
  maxPlayers: z.number().int().positive().nullable(),
  playingTime: z.number().int().nonnegative().nullable(),
  minPlayTime: z.number().int().nonnegative().nullable(),
  maxPlayTime: z.number().int().nonnegative().nullable(),
  minAge: z.number().int().nonnegative().nullable(),
  averageRating: z.number().nullable(),
  bayesAverageRating: z.number().nullable(),
  usersRated: z.number().int().nonnegative().nullable(),
  averageWeight: z.number().nullable(),
  thumbnailUrl: z.string().nullable(),
  imageUrl: z.string().nullable(),
  categories: z.array(z.string()).default([]),
  mechanics: z.array(z.string()).default([]),
  designers: z.array(z.string()).default([]),
  publishers: z.array(z.string()).default([]),
});

export type BggGameDetails = z.infer<typeof BggGameDetailsSchema>;

// ========== RuleSpec Management ==========

/**
 * Rule Atom DTO Schema (Issue #1977)
 * Matches RuleAtomDto from backend GameManagement context
 */
export const RuleAtomSchema = z.object({
  id: z.string(),
  text: z.string(),
  section: z
    .string()
    .nullish()
    .transform(val => val ?? null),
  page: z
    .string()
    .nullish()
    .transform(val => val ?? null),
  line: z
    .string()
    .nullish()
    .transform(val => val ?? null),
});

export type RuleAtom = z.infer<typeof RuleAtomSchema>;

/**
 * RuleSpec DTO Schema (Issue #1977)
 * Matches RuleSpecDto from backend GameManagement context
 */
export const RuleSpecSchema = z.object({
  id: z.string().uuid(),
  gameId: GameIdString,
  version: z.string(),
  createdAt: z.string().datetime({ offset: true }),
  createdByUserId: z.string().uuid().nullable(),
  parentVersionId: z.string().uuid().nullable(),
  atoms: z.array(RuleAtomSchema),
});

export type RuleSpec = z.infer<typeof RuleSpecSchema>;

/**
 * RuleSpec Version DTO Schema (Issue #1977)
 * Matches RuleSpecVersionDto from backend GetVersionHistoryQuery
 */
export const RuleSpecVersionSchema = z.object({
  version: z.string(),
  createdAt: z.string().datetime({ offset: true }),
  atomCount: z.number().int().nonnegative(),
  createdByUserName: z.string().nullable(),
});

export type RuleSpecVersion = z.infer<typeof RuleSpecVersionSchema>;

/**
 * RuleSpec History DTO Schema (Issue #1977)
 * Matches RuleSpecHistoryDto from backend GetVersionHistoryQuery
 */
export const RuleSpecHistorySchema = z.object({
  gameId: GameIdString,
  versions: z.array(RuleSpecVersionSchema),
  totalVersions: z.number().int().nonnegative(),
});

export type RuleSpecHistory = z.infer<typeof RuleSpecHistorySchema>;

/**
 * Version Node DTO Schema (Issue #1977)
 * Matches VersionNodeDto from backend GetVersionTimelineQuery
 */
export const VersionNodeSchema = z.object({
  version: z.string(),
  createdAt: z.string().datetime({ offset: true }),
  parentVersion: z.string().nullable(),
  createdByUserName: z.string().nullable(),
  atomCount: z.number().int().nonnegative(),
  isActive: z.boolean(),
});

export type VersionNode = z.infer<typeof VersionNodeSchema>;

/**
 * Version Timeline DTO Schema (Issue #1977)
 * Matches VersionTimelineDto from backend GetVersionTimelineQuery
 */
export const VersionTimelineSchema = z.object({
  gameId: GameIdString,
  versions: z.array(VersionNodeSchema),
  totalVersions: z.number().int().nonnegative(),
  authors: z.array(z.string()).optional(),
});

export type VersionTimeline = z.infer<typeof VersionTimelineSchema>;

/**
 * Field Change DTO Schema (Issue #1977)
 * Represents a field-level change in rule atom
 */
export const FieldChangeSchema = z.object({
  fieldName: z.string(),
  oldValue: z.string().nullable(),
  newValue: z.string().nullable(),
});

export type FieldChange = z.infer<typeof FieldChangeSchema>;

/**
 * Change Type Enum (Issue #1977)
 * Matches ChangeType from backend
 */
export const ChangeTypeSchema = z.enum(['Added', 'Modified', 'Deleted', 'Unchanged']);
export type ChangeType = z.infer<typeof ChangeTypeSchema>;

/**
 * Rule Atom Change DTO Schema (Issue #1977)
 * Represents a single atom change in diff
 */
export const RuleAtomChangeSchema = z.object({
  type: ChangeTypeSchema,
  oldAtom: z.string().nullable(),
  newAtom: z.string().nullable(),
  oldValue: RuleAtomSchema.nullable(),
  newValue: RuleAtomSchema.nullable(),
  fieldChanges: z.array(FieldChangeSchema).nullable(),
});

export type RuleAtomChange = z.infer<typeof RuleAtomChangeSchema>;

/**
 * Diff Summary DTO Schema (Issue #1977)
 * Summary statistics for diff operation
 */
export const DiffSummarySchema = z.object({
  totalChanges: z.number().int().nonnegative(),
  added: z.number().int().nonnegative(),
  modified: z.number().int().nonnegative(),
  deleted: z.number().int().nonnegative(),
  unchanged: z.number().int().nonnegative(),
});

export type DiffSummary = z.infer<typeof DiffSummarySchema>;

/**
 * RuleSpec Diff DTO Schema (Issue #1977)
 * Matches RuleSpecDiff from backend Models
 */
export const RuleSpecDiffSchema = z.object({
  gameId: GameIdString,
  fromVersion: z.string(),
  toVersion: z.string(),
  fromCreatedAt: z.string().datetime({ offset: true }),
  toCreatedAt: z.string().datetime({ offset: true }),
  summary: DiffSummarySchema,
  changes: z.array(RuleAtomChangeSchema),
});

export type RuleSpecDiff = z.infer<typeof RuleSpecDiffSchema>;

// ========== Quick Questions (Issue #2401) ==========

/**
 * Quick Question Schema (Issue #2401)
 * AI-generated quick question suggestions for games
 * Matches QuickQuestionDto from backend SharedGameCatalog context
 */
export const QuickQuestionSchema = z.object({
  id: z.string().uuid(),
  sharedGameId: GameIdString,
  text: z.string().min(1).max(500),
  emoji: z.string(),
  category: z.number().int().min(0).max(5),
  displayOrder: z.number().int().nonnegative(),
  isGenerated: z.boolean(),
  createdAt: z.string().datetime({ offset: true }),
  isActive: z.boolean(),
});

export type QuickQuestion = z.infer<typeof QuickQuestionSchema>;

export const GetQuickQuestionsResultSchema = z.object({
  questions: z.array(QuickQuestionSchema),
  totalCount: z.number().int().nonnegative(),
});

export type GetQuickQuestionsResult = z.infer<typeof GetQuickQuestionsResultSchema>;

// ========== Editor Locks (Issue #2055) ==========

/**
 * Editor Lock DTO Schema (Issue #2055)
 * Collaborative editing lock information for conflict prevention
 */
export const EditorLockSchema = z.object({
  gameId: GameIdString,
  lockedByUserId: z.string().uuid().nullable(),
  lockedByUserEmail: z.string().nullable(),
  lockedAt: z.string().datetime({ offset: true }).nullable(),
  expiresAt: z.string().datetime({ offset: true }).nullable(),
  isLocked: z.boolean(),
  isCurrentUserLock: z.boolean(),
});

export type EditorLock = z.infer<typeof EditorLockSchema>;

/**
 * Acquire Lock Result Schema (Issue #2055)
 * Response from lock acquisition attempt
 */
export const AcquireLockResultSchema = z.object({
  success: z.boolean(),
  lock: EditorLockSchema.nullable(),
  message: z.string().nullable().optional(),
});

export type AcquireLockResult = z.infer<typeof AcquireLockResultSchema>;

/**
 * RuleSpec Conflict DTO Schema (Issue #2055)
 * Conflict information when concurrent modifications detected
 */
export const RuleSpecConflictSchema = z.object({
  localVersion: RuleSpecSchema,
  remoteVersion: RuleSpecSchema,
  conflictReason: z.string(),
});

export type RuleSpecConflict = z.infer<typeof RuleSpecConflictSchema>;

/**
 * Extended RuleSpec with ETag (Issue #2055)
 * RuleSpec with optimistic concurrency control ETag
 */
export const RuleSpecWithETagSchema = RuleSpecSchema.extend({
  etag: z.string().nullable().optional(),
});

export type RuleSpecWithETag = z.infer<typeof RuleSpecWithETagSchema>;

// ========== Similar Games (Issue #3353) ==========

/**
 * Similar Game DTO Schema
 * Game with similarity score and reason
 */
export const SimilarGameDtoSchema = z.object({
  id: GameIdString,
  title: z.string(),
  thumbnailUrl: z.string().nullable(),
  minPlayers: z.number().int().nullable(),
  maxPlayers: z.number().int().nullable(),
  playingTimeMinutes: z.number().int().nullable(),
  complexityRating: z.number().nullable(),
  averageRating: z.number().nullable(),
  similarityScore: z.number(),
  similarityReason: z.string(),
});

export type SimilarGameDto = z.infer<typeof SimilarGameDtoSchema>;

/**
 * Similar Games Result Schema
 * Response containing similar games for a source game
 */
export const GetSimilarGamesResultSchema = z.object({
  games: z.array(SimilarGameDtoSchema),
  sourceGameId: GameIdString,
  sourceGameTitle: z.string(),
});

export type GetSimilarGamesResult = z.infer<typeof GetSimilarGamesResultSchema>;

// ========== Game Strategies (Issue #4903) ==========

export const GameStrategyDtoSchema = z.object({
  id: z.string().uuid(),
  gameId: GameIdString,
  title: z.string(),
  content: z.string(),
  author: z.string(),
  upvotes: z.number().int().nonnegative(),
  tags: z.array(z.string()),
  createdAt: z.string().datetime({ offset: true }),
});

export type GameStrategyDto = z.infer<typeof GameStrategyDtoSchema>;

export const PagedStrategiesResultSchema = z.object({
  items: z.array(GameStrategyDtoSchema),
  total: z.number().int().nonnegative(),
  page: z.number().int().positive(),
  pageSize: z.number().int().positive(),
});

export type PagedStrategiesResult = z.infer<typeof PagedStrategiesResultSchema>;

// ========== Game Reviews (Issue #4904) ==========

export const GameReviewDtoSchema = z.object({
  id: z.string().uuid(),
  gameId: GameIdString,
  authorName: z.string(),
  rating: z.number().int().min(1).max(10),
  content: z.string(),
  createdAt: z.string().datetime({ offset: true }),
  updatedAt: z.string().datetime({ offset: true }).nullable(),
});

export type GameReviewDto = z.infer<typeof GameReviewDtoSchema>;

export const PagedReviewsResultSchema = z.object({
  items: z.array(GameReviewDtoSchema),
  total: z.number().int().nonnegative(),
  page: z.number().int().positive(),
  pageSize: z.number().int().positive(),
});

export type PagedReviewsResult = z.infer<typeof PagedReviewsResultSchema>;

// ========== Contributors (#2036) ==========

/**
 * Issue #2036 — Contributor strip avatar entry.
 * BE handler: <c>GetGameContributorsQueryHandler</c>.
 * The endpoint returns up to N registered users with at least one finalized
 * session for the game, ordered by descending session count.
 */
export const SessionContributorDtoSchema = z.object({
  userId: z.string().uuid(),
  displayName: z.string(),
  initials: z.string().min(1).max(2),
  sessionCount: z.number().int().nonnegative(),
});

export type SessionContributorDto = z.infer<typeof SessionContributorDtoSchema>;
