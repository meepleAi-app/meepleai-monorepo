/**
 * Private Games API Schemas
 *
 * Zod schemas for private game management.
 * Issue #3669: Phase 8 - Frontend Integration
 */

import { z } from 'zod';

import { DEFAULT_GAME_TINT, GameTintSchema } from '@/lib/games/game-tint';

import { GameIdString } from './common.schemas';

// Private game source enum
export const PrivateGameSourceSchema = z.enum(['Manual', 'BoardGameGeek']);
export type PrivateGameSource = z.infer<typeof PrivateGameSourceSchema>;

// Private game DTO from backend
export const PrivateGameDtoSchema = z.object({
  id: GameIdString,
  ownerId: z.string().uuid(),
  source: PrivateGameSourceSchema,
  bggId: z.number().int().positive().nullable().optional(),
  title: z.string(),
  minPlayers: z.number().int().positive(),
  maxPlayers: z.number().int().positive(),
  yearPublished: z.number().int().nullable().optional(),
  description: z.string().nullable().optional(),
  playingTimeMinutes: z.number().int().positive().nullable().optional(),
  minAge: z.number().int().positive().nullable().optional(),
  complexityRating: z.number().min(0).max(5).nullable().optional(),
  imageUrl: z.string().url().nullable().optional(),
  thumbnailUrl: z.string().url().nullable().optional(),
  createdAt: z.string().datetime({ offset: true }),
  updatedAt: z.string().datetime({ offset: true }).nullable().optional(),
  bggSyncedAt: z.string().datetime({ offset: true }).nullable().optional(),
  canProposeToCatalog: z.boolean().optional(),
  // #5305 — la tinta del gioco: per un gioco privato, senza copertina, Terracotta.
  tint: GameTintSchema.catch(DEFAULT_GAME_TINT),
  agentDefinitionId: z.string().uuid().nullable().optional(),
});

export type PrivateGameDto = z.infer<typeof PrivateGameDtoSchema>;

// Add private game request (matches backend AddPrivateGameRequest)
export const AddPrivateGameRequestSchema = z
  .object({
    source: PrivateGameSourceSchema,
    bggId: z.number().int().positive().nullable().optional(),
    title: z.string().min(1).max(200),
    minPlayers: z.number().int().min(1).max(99),
    maxPlayers: z.number().int().min(1).max(99),
    yearPublished: z.number().int().min(1900).max(2100).nullable().optional(),
    description: z.string().max(5000).nullable().optional(),
    playingTimeMinutes: z.number().int().min(1).max(10000).nullable().optional(),
    minAge: z.number().int().min(0).max(99).nullable().optional(),
    complexityRating: z.number().min(0).max(5).nullable().optional(),
  })
  .refine(data => data.maxPlayers >= data.minPlayers, {
    message: 'Max players must be greater than or equal to min players',
    path: ['maxPlayers'],
  });

export type AddPrivateGameRequest = z.infer<typeof AddPrivateGameRequestSchema>;

// Update private game request (matches backend UpdatePrivateGameRequest)
export const UpdatePrivateGameRequestSchema = z
  .object({
    title: z.string().min(1).max(200),
    minPlayers: z.number().int().min(1).max(99),
    maxPlayers: z.number().int().min(1).max(99),
    yearPublished: z.number().int().min(1900).max(2100).nullable().optional(),
    description: z.string().max(5000).nullable().optional(),
    playingTimeMinutes: z.number().int().min(1).max(10000).nullable().optional(),
    minAge: z.number().int().min(0).max(99).nullable().optional(),
    complexityRating: z.number().min(0).max(5).nullable().optional(),
  })
  .refine(data => data.maxPlayers >= data.minPlayers, {
    message: 'Max players must be greater than or equal to min players',
    path: ['maxPlayers'],
  });

export type UpdatePrivateGameRequest = z.infer<typeof UpdatePrivateGameRequestSchema>;

// Paginated private games response
export const PaginatedPrivateGamesResponseSchema = z.object({
  items: z.array(PrivateGameDtoSchema),
  page: z.number().int().positive(),
  pageSize: z.number().int().positive(),
  totalCount: z.number().int().nonnegative(),
  totalPages: z.number().int().nonnegative(),
  hasNextPage: z.boolean(),
  hasPreviousPage: z.boolean(),
});

export type PaginatedPrivateGamesResponse = z.infer<typeof PaginatedPrivateGamesResponseSchema>;

// Get private games query params
export interface GetPrivateGamesParams {
  page?: number;
  pageSize?: number;
  search?: string;
  sortBy?: 'title' | 'createdAt' | 'updatedAt';
  sortDirection?: 'asc' | 'desc';
}

// PDF Indexing Status (Issue #4946 — depends on backend Issue #4943)
// Maps to PdfIndexingStatusDto from the backend
export const PdfIndexingStatusSchema = z.object({
  status: z.enum(['pending', 'processing', 'indexed', 'failed']),
  progress: z.number().int().min(0).max(100).nullable().optional(),
  chunkCount: z.number().int().nonnegative().nullable().optional(),
  errorMessage: z.string().nullable().optional(),
});

export type PdfIndexingStatus = z.infer<typeof PdfIndexingStatusSchema>;
