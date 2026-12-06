/**
 * Tier & Usage Schemas (Game Night Improvvisata - E2-4/E2-5)
 *
 * Zod schemas for user usage snapshot and tier definitions.
 * Matches backend TierDefinitionDto and TierLimitsDto.
 */

import { z } from 'zod';

// ========================================
// Usage Snapshot
// ========================================

export const UsageSnapshotSchema = z.object({
  privateGames: z.number(),
  privateGamesMax: z.number(),
  pdfThisMonth: z.number(),
  pdfThisMonthMax: z.number(),
  agentQueriesToday: z.number(),
  agentQueriesTodayMax: z.number(),
  sessionQueries: z.number(),
  sessionQueriesMax: z.number(),
  // Issue #4138: `agents`/`agentsMax` left with the per-user agent limit, which nothing
  // enforces (one system agent, ADR-094). The BE still sends them until its own slice drops
  // them; zod strips the extra keys.
  photosThisSession: z.number(),
  photosThisSessionMax: z.number(),
  sessionSaveEnabled: z.boolean(),
  catalogProposalsThisWeek: z.number(),
  catalogProposalsThisWeekMax: z.number(),
});

export type UsageSnapshot = z.infer<typeof UsageSnapshotSchema>;

// ========================================
// Tier Limits (matches backend TierLimitsDto)
// ========================================

export const TierLimitsSchema = z.object({
  maxPrivateGames: z.number().int(),
  maxPdfUploadsPerMonth: z.number().int(),
  maxPdfSizeBytes: z.number().int(),
  // Issue #4138: `maxAgents` left the tier contract (see UsageSnapshotSchema above).
  maxAgentQueriesPerDay: z.number().int(),
  maxSessionQueries: z.number().int(),
  maxSessionPlayers: z.number().int(),
  maxPhotosPerSession: z.number().int(),
  sessionSaveEnabled: z.boolean(),
  maxCatalogProposalsPerWeek: z.number().int(),
  // #4212: Zod strips what a schema does not name. Without this key the admin page never held
  // the gamebook quota and left it out of every save, and the backend rebuilt it as 0.
  maxGamebookTranslationsPerMonth: z.number().int(),
  // #4212: new in the payload. Optional, so this build still reads a backend that does not
  // send them yet.
  maxLibraryGames: z.number().int().optional(),
  raptorRebuildEnabled: z.boolean().optional(),
});

export type TierLimits = z.infer<typeof TierLimitsSchema>;

// ========================================
// Tier Limit (legacy array format — kept for UI compatibility)
// ========================================

export const TierLimitSchema = z.object({
  key: z.string(),
  value: z.number(),
});

export type TierLimit = z.infer<typeof TierLimitSchema>;

// ========================================
// Tier Definition (matches backend TierDefinitionDto)
// ========================================

export const TierDefinitionSchema = z.object({
  // #4212: not `.uuid()`. The seeder gives the plans deterministic ids
  // (`00000000-0000-0000-0000-00000000000N`) that are not RFC-4122 UUIDs; the strict check
  // refused every seeded plan and the admin page could not load. Same reason as GameIdString.
  id: z.string().min(1),
  name: z.string(),
  displayName: z.string(),
  limits: TierLimitsSchema,
  llmModelTier: z.string(),
  isDefault: z.boolean(),
  createdAt: z.string(),
  updatedAt: z.string(),
});

export type TierDefinition = z.infer<typeof TierDefinitionSchema>;

// ========================================
// Tier List Response
// ========================================

export const TierListResponseSchema = z.array(TierDefinitionSchema);

// ========================================
// Public Tier Limits (matches backend PublicTierLimitsDto — #4387)
// ========================================

/**
 * Un limite della rotta pubblica `GET /api/v1/tiers`. `null` è un limite illimitato
 * (`int.MaxValue` nel backend), e il backend lo scrive sempre: un campo che manca non vale come
 * illimitato, è una risposta che la pagina non sa leggere. Per questo `nullable` e non `optional`.
 */
const PublicTierLimitSchema = z.number().int().nonnegative().nullable();

/** I limiti di un piano che `/pricing` mostra. Solo free e premium escono dalla rotta (D1-a). */
export const PublicTierLimitsSchema = z.object({
  name: z.string().min(1),
  displayName: z.string().min(1),
  maxAgentQueriesPerDay: PublicTierLimitSchema,
  maxLibraryGames: PublicTierLimitSchema,
  maxPrivateGames: PublicTierLimitSchema,
});

export type PublicTierLimits = z.infer<typeof PublicTierLimitsSchema>;

export const PublicTierListResponseSchema = z.array(PublicTierLimitsSchema);
