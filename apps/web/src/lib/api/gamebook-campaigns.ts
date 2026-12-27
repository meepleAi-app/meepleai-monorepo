/**
 * Gamebook Campaigns API client — Iter 1.A.
 *
 * Endpoints exposed by `GamebookCampaignEndpoints`:
 *   - POST   /api/v1/gamebook/campaigns
 *   - GET    /api/v1/gamebook/campaigns?gameId=<guid>
 *   - GET    /api/v1/gamebook/campaigns/{id}
 *   - PUT    /api/v1/gamebook/campaigns/{id}/progress
 *   - PATCH  /api/v1/gamebook/campaigns/{id}        (rename — owner only)
 *   - DELETE /api/v1/gamebook/campaigns/{id}        (soft-delete — owner only)
 *
 * All endpoints require authentication via session cookie (`credentials: 'include'`).
 */

import { z } from 'zod';

import { createApiError } from '@/lib/api/core/errors';

const API_BASE = process.env.NEXT_PUBLIC_API_BASE || 'http://localhost:8080';

const CAMPAIGNS_PATH = '/api/v1/gamebook/campaigns';

export const GamebookCampaignSchema = z.object({
  id: z.string().uuid(),
  /** Issue #1392: discriminator-aware ref id (SharedGame or PrivateGame, see `gameRefKind`). */
  gameRefId: z.string().uuid(),
  /**
   * Issue #1392 + #1406: discriminator mirroring backend `GameRefKind`. Known
   * values are 0 = Shared, 1 = Private. The schema is intentionally widened to
   * accept any nonnegative integer so that a BE-side enum extension (e.g. a
   * future 2 = Hybrid) does not hard-break the play page with a generic Zod
   * error. Unknown values fall back to Shared (0) and emit a one-shot warning
   * so the schema drift surfaces in production logs — the FE then renders the
   * conservative shared-catalog flow rather than crashing.
   */
  gameRefKind: z
    .number()
    .int()
    .nonnegative()
    .transform(value => {
      if (value !== 0 && value !== 1) {
        if (typeof console !== 'undefined') {
          console.warn(
            `[gamebook-campaigns] unknown GameRefKind=${value}; falling back to Shared (0). FE schema may need updating.`
          );
        }
        return 0;
      }
      return value;
    }),
  ownerUserId: z.string().uuid(),
  title: z.string().min(1).max(200),
  currentParagraph: z.number().int().min(0),
  history: z
    .array(z.number().int())
    .nullable()
    .default([])
    .transform(v => v ?? []),
  lastReadAt: z.string().datetime({ offset: true }),
  createdAt: z.string().datetime({ offset: true }),
  updatedAt: z.string().datetime({ offset: true }),
  /**
   * SI-8 (#2639): terminal close outcome. Mirrors backend `GamebookCampaignOutcome`
   * (1 = Completed, 2 = Abandoned); `null` = still open/resumable ("Archivia").
   * Optional for backward-compat with fixtures predating the field.
   */
  outcome: z.number().int().nullable().optional().default(null),
  completedAt: z.string().datetime({ offset: true }).nullable().optional().default(null),
});

/**
 * SI-8 (#2639): terminal outcome mirroring backend `GamebookCampaignOutcome`.
 * "Archivia" (resumable) is NOT one of these — it never closes the campaign.
 */
export const GamebookCampaignOutcome = {
  Completed: 1,
  Abandoned: 2,
} as const;

export type GamebookCampaignOutcomeValue =
  (typeof GamebookCampaignOutcome)[keyof typeof GamebookCampaignOutcome];

export type GamebookCampaign = z.infer<typeof GamebookCampaignSchema>;

/**
 * #2632 (SI-1b Phase 4): the owning GameNight "Serata" spine for a campaign, returned by
 * `GET /gamebook/campaigns/{id}/spine`. The endpoint replies 204 (→ `null` here) when the
 * campaign has no GameNight-attached play (standalone), in which case the FE renders no strip.
 */
export const GamebookCampaignSpineSchema = z.object({
  gameNightId: z.string().uuid(),
  gameNightTitle: z.string(),
  /** #5515: null when the night's organizer deleted the account. */
  organizerId: z.string().uuid().nullable(),
  /** Backend `GameNightStatus.ToString()` — e.g. Published / InProgress / Completed. */
  gameNightStatus: z.string(),
  totalSessions: z.number().int().min(0),
  completedSessions: z.number().int().min(0),
  hasLiveSession: z.boolean(),
  /** Derived: "InProgress" (a live sitting exists) or "Resumable". */
  campaignStatus: z.string(),
});

export type GamebookCampaignSpine = z.infer<typeof GamebookCampaignSpineSchema>;

export interface CreateCampaignInput {
  gameId: string;
  title: string;
  /**
   * Issue #2917: standalone campaign roster (User-linked participants). The
   * OWNER (authenticated user) is auto-seeded server-side and MUST NOT be sent
   * here. Reserved for future use — the MVP FE leaves this empty/undefined and
   * sends every extra player as a free `guestName`. Omitted fields serialize to
   * `null` on the wire, which the backend treats as "no participants".
   */
  participants?: { userId: string | null; displayName: string }[];
  /**
   * Issue #2917: free-guest roster names (everyone but the owner). When both
   * `participants` and `guestNames` are absent the backend keeps the legacy
   * campaign-only behavior (backward-compatible).
   */
  guestNames?: string[];
}

/**
 * #5367: an answer that is not 2xx becomes an `ApiError` with the code of the body (`error`, such as `quota_exceeded`)
 * and the status, as the shared HTTP client does: the screen recognises the refusal from the code and says it in its
 * own words (`createCampaignErrorMessage`). The raw body never goes into the message: it is JSON, in English, and the
 * quota one offered a plan.
 */
async function throwIfNotOk(res: Response): Promise<void> {
  if (!res.ok) throw await createApiError(res.url || CAMPAIGNS_PATH, res);
}

async function parseJson<T>(res: Response, schema: z.ZodSchema<T>): Promise<T> {
  await throwIfNotOk(res);
  const raw = await res.json();
  return schema.parse(raw);
}

export async function createCampaign(input: CreateCampaignInput): Promise<GamebookCampaign> {
  const res = await fetch(`${API_BASE}/api/v1/gamebook/campaigns`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(input),
    credentials: 'include',
  });
  return parseJson(res, GamebookCampaignSchema);
}

export async function getCampaign(id: string): Promise<GamebookCampaign> {
  const res = await fetch(`${API_BASE}/api/v1/gamebook/campaigns/${encodeURIComponent(id)}`, {
    credentials: 'include',
  });
  return parseJson(res, GamebookCampaignSchema);
}

/**
 * #2632 (SI-1b Phase 4): fetch the owning GameNight spine for a campaign. Returns `null` when the
 * backend replies 204 (standalone campaign — no GameNight-attached play, so no strip is rendered).
 */
export async function getCampaignSpine(id: string): Promise<GamebookCampaignSpine | null> {
  const res = await fetch(`${API_BASE}/api/v1/gamebook/campaigns/${encodeURIComponent(id)}/spine`, {
    credentials: 'include',
  });
  if (res.status === 204) return null;
  return parseJson(res, GamebookCampaignSpineSchema);
}

export async function listMyCampaigns(gameId?: string): Promise<GamebookCampaign[]> {
  const url = gameId
    ? `${API_BASE}/api/v1/gamebook/campaigns?gameId=${encodeURIComponent(gameId)}`
    : `${API_BASE}/api/v1/gamebook/campaigns`;
  const res = await fetch(url, { credentials: 'include' });
  return parseJson(res, z.array(GamebookCampaignSchema));
}

/**
 * Update the current paragraph progress for a campaign, scoped to a specific
 * GameBook (multi-book generalization, C2).
 *
 * The backend persists progress in `SessionBookProgress` indexed by
 * `(campaignId, gameBookId)`, so the caller MUST identify which book this
 * update belongs to. When a campaign has only one book the FE can default
 * `gameBookId` to that single book id; the picker is only shown when 2+
 * books exist.
 */
export async function updateProgress(
  id: string,
  gameBookId: string,
  currentParagraph: number
): Promise<GamebookCampaign> {
  const res = await fetch(
    `${API_BASE}/api/v1/gamebook/campaigns/${encodeURIComponent(id)}/progress`,
    {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ gameBookId, currentParagraph }),
      credentials: 'include',
    }
  );
  return parseJson(res, GamebookCampaignSchema);
}

/**
 * Issue #1388: per-book progress rows for the ResumeBooksList on the play page.
 * Sorted server-side by most recent visit first. Orphan rows (book deleted)
 * are filtered out by the BE handler.
 */
export const SessionBookProgressSchema = z.object({
  bookId: z.string().uuid(),
  bookName: z.string(),
  lastLocation: z.string(),
  lastVisitedAt: z.string().datetime({ offset: true }),
});

export type SessionBookProgressRow = z.infer<typeof SessionBookProgressSchema>;

export async function getCampaignProgress(id: string): Promise<SessionBookProgressRow[]> {
  const res = await fetch(
    `${API_BASE}/api/v1/gamebook/campaigns/${encodeURIComponent(id)}/progress`,
    { credentials: 'include' }
  );
  return parseJson(res, z.array(SessionBookProgressSchema));
}

export async function renameCampaign(id: string, title: string): Promise<GamebookCampaign> {
  const res = await fetch(`${API_BASE}/api/v1/gamebook/campaigns/${encodeURIComponent(id)}`, {
    method: 'PATCH',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ title }),
    credentials: 'include',
  });
  return parseJson(res, GamebookCampaignSchema);
}

/**
 * SI-8 (#2639): terminally close a campaign with a manual outcome
 * (Completed / Abandoned). "Archivia" (resumable) does NOT call this — it just
 * finalizes the evening's Session (SI-3) and leaves the campaign open.
 * Owner-only (403 for others); a campaign already closed returns 409.
 */
export async function closeCampaign(
  id: string,
  outcome: GamebookCampaignOutcomeValue
): Promise<GamebookCampaign> {
  const outcomeName = outcome === GamebookCampaignOutcome.Completed ? 'Completed' : 'Abandoned';
  const res = await fetch(`${API_BASE}/api/v1/gamebook/campaigns/${encodeURIComponent(id)}/close`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ outcome: outcomeName }),
    credentials: 'include',
  });
  return parseJson(res, GamebookCampaignSchema);
}

export async function deleteCampaign(id: string): Promise<void> {
  const res = await fetch(`${API_BASE}/api/v1/gamebook/campaigns/${encodeURIComponent(id)}`, {
    method: 'DELETE',
    credentials: 'include',
  });
  await throwIfNotOk(res);
}
