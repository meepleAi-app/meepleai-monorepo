/**
 * Mechanic Analyses (M1.2 async pipeline) schemas.
 *
 * Backend endpoints (ISSUE-524 / ADR-051):
 *   POST /api/v1/admin/mechanic-analyses                   -> 202 Accepted
 *   GET  /api/v1/admin/mechanic-analyses/{id}/status       -> MechanicAnalysisStatusDto
 *   POST /api/v1/admin/mechanic-analyses/{id}/submit-review
 *   POST /api/v1/admin/mechanic-analyses/{id}/approve
 *   POST /api/v1/admin/mechanic-analyses/{id}/suppress
 *
 * Enum values mirror the C# domain enums (see
 * apps/api/src/Api/BoundedContexts/SharedGameCatalog/Domain/Enums).
 */
import { z } from 'zod';

import { GameIdString } from './common.schemas';

// ========== Enums ==========

export const MechanicAnalysisStatus = {
  Draft: 0,
  InReview: 1,
  Published: 2,
  Rejected: 3,
  PartiallyExtracted: 4,
} as const;
export type MechanicAnalysisStatusValue =
  (typeof MechanicAnalysisStatus)[keyof typeof MechanicAnalysisStatus];

/**
 * Backend JSON serializer (`JsonStringEnumConverter`) emits enum members as
 * PascalCase strings (e.g. `"Draft"`), while the C# domain enum is numeric.
 * Accept both forms here so callers can keep using numeric comparisons against
 * `MechanicAnalysisStatus.Draft`.
 */
const MECHANIC_ANALYSIS_STATUS_NAME_TO_NUM: Record<string, MechanicAnalysisStatusValue> = {
  Draft: MechanicAnalysisStatus.Draft,
  InReview: MechanicAnalysisStatus.InReview,
  Published: MechanicAnalysisStatus.Published,
  Rejected: MechanicAnalysisStatus.Rejected,
  PartiallyExtracted: MechanicAnalysisStatus.PartiallyExtracted,
};

export const MechanicAnalysisStatusSchema = z.preprocess(v => {
  if (typeof v === 'string' && v in MECHANIC_ANALYSIS_STATUS_NAME_TO_NUM) {
    return MECHANIC_ANALYSIS_STATUS_NAME_TO_NUM[v];
  }
  return v;
}, z.nativeEnum(MechanicAnalysisStatus));

export const SuppressionRequestSource = {
  Email: 1,
  Legal: 2,
  Other: 3,
} as const;
export type SuppressionRequestSourceValue =
  (typeof SuppressionRequestSource)[keyof typeof SuppressionRequestSource];

export const SuppressionRequestSourceSchema = z.nativeEnum(SuppressionRequestSource);

/**
 * Section id values for `MechanicSectionRunSummaryDto.section`.
 * Kept as an enum-like map so the UI can label section runs.
 */
export const MechanicSection = {
  Summary: 0,
  Mechanics: 1,
  Victory: 2,
  Resources: 3,
  Phases: 4,
  Faq: 5,
  // v1.1.0 (#2930): Setup / Components / EndgameScoring appended to the C# enum.
  Setup: 6,
  Components: 7,
  EndgameScoring: 8,
} as const;
export type MechanicSectionValue = (typeof MechanicSection)[keyof typeof MechanicSection];

export const MECHANIC_SECTION_LABELS: Record<number, string> = {
  0: 'Summary',
  1: 'Mechanics',
  2: 'Victory',
  3: 'Resources',
  4: 'Phases',
  5: 'FAQ',
  // v1.1.0 (#539 follow-up): Setup / Components / EndgameScoring.
  6: 'Preparazione',
  7: 'Componenti',
  8: 'Fine partita',
};

/**
 * Logical display order for the section groups (card + admin review). The enum values are
 * append-only (6/7/8), so Setup/Components would otherwise render after FAQ; this map floats
 * them to their natural reading position. Sections absent here fall back to their numeric value.
 */
export const MECHANIC_SECTION_DISPLAY_ORDER: Record<number, number> = {
  0: 0, // Summary
  6: 1, // Preparazione (Setup)
  7: 2, // Componenti (Components)
  1: 3, // Mechanics
  3: 4, // Resources
  4: 5, // Phases
  2: 6, // Victory
  8: 7, // Fine partita (EndgameScoring)
  5: 8, // FAQ
};

/**
 * Per-claim review status (ISSUE-584). Numeric mirror of the C# enum.
 * Backend serializer emits PascalCase strings, so the schema accepts both.
 */
export const MechanicClaimStatus = {
  Pending: 0,
  Approved: 1,
  Rejected: 2,
} as const;
export type MechanicClaimStatusValue =
  (typeof MechanicClaimStatus)[keyof typeof MechanicClaimStatus];

const MECHANIC_CLAIM_STATUS_NAME_TO_NUM: Record<string, MechanicClaimStatusValue> = {
  Pending: MechanicClaimStatus.Pending,
  Approved: MechanicClaimStatus.Approved,
  Rejected: MechanicClaimStatus.Rejected,
};

export const MechanicClaimStatusSchema = z.preprocess(v => {
  if (typeof v === 'string' && v in MECHANIC_CLAIM_STATUS_NAME_TO_NUM) {
    return MECHANIC_CLAIM_STATUS_NAME_TO_NUM[v];
  }
  return v;
}, z.nativeEnum(MechanicClaimStatus));

export const MECHANIC_CLAIM_STATUS_LABELS: Record<number, string> = {
  0: 'Pending',
  1: 'Approved',
  2: 'Rejected',
};

/**
 * `MechanicSection` may also arrive as a PascalCase string. Mirrors handling
 * elsewhere so claim payloads can use either form.
 */
const MECHANIC_SECTION_NAME_TO_NUM: Record<string, MechanicSectionValue> = {
  Summary: MechanicSection.Summary,
  Mechanics: MechanicSection.Mechanics,
  Victory: MechanicSection.Victory,
  Resources: MechanicSection.Resources,
  Phases: MechanicSection.Phases,
  Faq: MechanicSection.Faq,
  FAQ: MechanicSection.Faq,
  // Some older C# emit aliases used "Questions" — keep tolerant.
  Questions: MechanicSection.Faq,
  // v1.1.0 (#2930): Setup / Components / EndgameScoring.
  Setup: MechanicSection.Setup,
  Components: MechanicSection.Components,
  EndgameScoring: MechanicSection.EndgameScoring,
};

export const MechanicSectionSchema = z.preprocess(v => {
  if (typeof v === 'string' && v in MECHANIC_SECTION_NAME_TO_NUM) {
    return MECHANIC_SECTION_NAME_TO_NUM[v];
  }
  return v;
}, z.nativeEnum(MechanicSection));

/** Section run status: 0=Succeeded, 1=Failed, 2=SkippedDueToCostCap. */
export const MechanicSectionRunStatus = {
  Succeeded: 0,
  Failed: 1,
  SkippedDueToCostCap: 2,
} as const;
export const MECHANIC_SECTION_RUN_STATUS_LABELS: Record<number, string> = {
  0: 'Succeeded',
  1: 'Failed',
  2: 'Skipped (cost cap)',
};

// ========== DTOs ==========

export const MechanicSectionRunSummaryDtoSchema = z.object({
  section: z.number().int(),
  runOrder: z.number().int(),
  provider: z.string(),
  modelUsed: z.string(),
  promptTokens: z.number().int(),
  completionTokens: z.number().int(),
  totalTokens: z.number().int(),
  estimatedCostUsd: z.number(),
  latencyMs: z.number().int(),
  status: z.number().int(),
  errorMessage: z.string().nullable(),
  startedAt: z.string(),
  completedAt: z.string(),
});
export type MechanicSectionRunSummaryDto = z.infer<typeof MechanicSectionRunSummaryDtoSchema>;

export const MechanicAnalysisStatusDtoSchema = z.object({
  id: z.string().uuid(),
  sharedGameId: GameIdString,
  pdfDocumentId: z.string().uuid(),
  promptVersion: z.string(),
  status: MechanicAnalysisStatusSchema,
  rejectionReason: z.string().nullable(),
  // #5515: null quando il creatore ha cancellato l'account (chiave SET NULL verso users).
  createdBy: z.string().uuid().nullable(),
  createdAt: z.string(),
  reviewedBy: z.string().uuid().nullable(),
  reviewedAt: z.string().nullable(),
  provider: z.string(),
  modelUsed: z.string(),
  totalTokensUsed: z.number().int(),
  estimatedCostUsd: z.number(),
  costCapUsd: z.number(),
  costCapOverrideApplied: z.boolean(),
  costCapOverrideAt: z.string().nullable(),
  costCapOverrideBy: z.string().uuid().nullable(),
  costCapOverrideReason: z.string().nullable(),
  isSuppressed: z.boolean(),
  suppressedAt: z.string().nullable(),
  suppressedBy: z.string().uuid().nullable(),
  suppressionReason: z.string().nullable(),
  claimsCount: z.number().int(),
  sectionRuns: z.array(MechanicSectionRunSummaryDtoSchema),
});
export type MechanicAnalysisStatusDto = z.infer<typeof MechanicAnalysisStatusDtoSchema>;

export const MechanicAnalysisGenerationResponseDtoSchema = z.object({
  id: z.string().uuid(),
  status: MechanicAnalysisStatusSchema,
  promptVersion: z.string(),
  costCapUsd: z.number(),
  estimatedCostUsd: z.number(),
  projectedTotalTokens: z.number().int(),
  costCapOverrideApplied: z.boolean(),
  statusUrl: z.string(),
  isExistingAnalysis: z.boolean(),
});
export type MechanicAnalysisGenerationResponseDto = z.infer<
  typeof MechanicAnalysisGenerationResponseDtoSchema
>;

export const MechanicAnalysisLifecycleResponseDtoSchema = z.object({
  id: z.string().uuid(),
  status: MechanicAnalysisStatusSchema,
  reviewedBy: z.string().uuid().nullable(),
  reviewedAt: z.string().nullable(),
  isSuppressed: z.boolean(),
  suppressedAt: z.string().nullable(),
  suppressedBy: z.string().uuid().nullable(),
  suppressionReason: z.string().nullable(),
  suppressionRequestSource: SuppressionRequestSourceSchema.nullable(),
});
export type MechanicAnalysisLifecycleResponseDto = z.infer<
  typeof MechanicAnalysisLifecycleResponseDtoSchema
>;

// ========== Claim DTOs (ISSUE-584) ==========

export const MechanicCitationDtoSchema = z.object({
  id: z.string().uuid(),
  pdfPage: z.number().int(),
  quote: z.string(),
  displayOrder: z.number().int(),
});
export type MechanicCitationDto = z.infer<typeof MechanicCitationDtoSchema>;

/**
 * Per-rule guardrail validation outcome. As of #2782 FU-1 these are REAL per-claim outcomes
 * (taxonomy T1/T2/T3a/T3b/T4, 3-state pass/fail/notRun), persisted server-side — no longer a
 * derived all-pass stub. `score` carries the T3b grounding cosine (null for the other rules).
 */
export const MechanicClaimValidationDtoSchema = z.object({
  rule: z.string(),
  outcome: z.enum(['pass', 'fail', 'notRun']),
  message: z.string().nullable().optional(),
  score: z.number().nullable().optional(),
});
export type MechanicClaimValidationDto = z.infer<typeof MechanicClaimValidationDtoSchema>;

export const MechanicClaimKindSchema = z.enum(['Rule', 'Exception', 'Clarification', 'Example']);
export type MechanicClaimKind = z.infer<typeof MechanicClaimKindSchema>;
export const MechanicRulePrioritySchema = z.enum(['Base', 'Expansion', 'Card', 'Scenario']);
export type MechanicRulePriority = z.infer<typeof MechanicRulePrioritySchema>;
export const MechanicTriggerDtoSchema = z.object({
  phase: z.string().nullable(),
  action: z.string().nullable(),
  component: z.string().nullable(),
});
export type MechanicTriggerDto = z.infer<typeof MechanicTriggerDtoSchema>;
export const MechanicClaimStructureDtoSchema = z.object({
  kind: MechanicClaimKindSchema,
  priority: MechanicRulePrioritySchema,
  overrides: z.array(z.string().uuid()),
  trigger: MechanicTriggerDtoSchema.nullable(),
});
export type MechanicClaimStructureDto = z.infer<typeof MechanicClaimStructureDtoSchema>;

export const MechanicClaimDtoSchema = z.object({
  id: z.string().uuid(),
  analysisId: z.string().uuid(),
  section: MechanicSectionSchema,
  text: z.string(),
  displayOrder: z.number().int(),
  status: MechanicClaimStatusSchema,
  reviewedBy: z.string().uuid().nullable(),
  reviewedAt: z.string().nullable(),
  rejectionNote: z.string().nullable(),
  citations: z.array(MechanicCitationDtoSchema),
  reviewNote: z.string().nullable(),
  validations: z.array(MechanicClaimValidationDtoSchema),
  kind: MechanicClaimKindSchema.default('Rule'),
  priority: MechanicRulePrioritySchema.default('Base'),
  overrides: z.array(z.string().uuid()).default([]),
  trigger: MechanicTriggerDtoSchema.nullable().default(null),
});
export type MechanicClaimDto = z.infer<typeof MechanicClaimDtoSchema>;

export const MechanicClaimsListSchema = z.array(MechanicClaimDtoSchema);

// ========== Discovery list (spec-panel gap #2) ==========

/**
 * Lightweight row returned by the index endpoint
 * `GET /api/v1/admin/mechanic-analyses?page=&pageSize=`. Mirrors the C# DTO
 * `MechanicAnalysisListItemDto`.
 */
export const MechanicAnalysisListItemDtoSchema = z.object({
  id: z.string().uuid(),
  sharedGameId: GameIdString,
  gameTitle: z.string(),
  pdfDocumentId: z.string().uuid(),
  promptVersion: z.string(),
  status: MechanicAnalysisStatusSchema,
  claimsCount: z.number().int(),
  totalTokensUsed: z.number().int(),
  estimatedCostUsd: z.number(),
  certificationStatus: z.number().int(),
  isSuppressed: z.boolean(),
  createdAt: z.string(),
});
export type MechanicAnalysisListItemDto = z.infer<typeof MechanicAnalysisListItemDtoSchema>;

export const MechanicAnalysisListPageDtoSchema = z.object({
  items: z.array(MechanicAnalysisListItemDtoSchema),
  page: z.number().int(),
  pageSize: z.number().int(),
  totalCount: z.number().int(),
});
export type MechanicAnalysisListPageDto = z.infer<typeof MechanicAnalysisListPageDtoSchema>;

export const BulkApproveMechanicClaimsResponseDtoSchema = z.object({
  approvedCount: z.number().int(),
  skippedRejectedCount: z.number().int(),
  claims: MechanicClaimsListSchema,
});
export type BulkApproveMechanicClaimsResponseDto = z.infer<
  typeof BulkApproveMechanicClaimsResponseDtoSchema
>;

export const BulkRejectMechanicClaimsResponseDtoSchema = z.object({
  rejectedCount: z.number().int(),
  skippedAlreadyRejectedCount: z.number().int(),
  claims: MechanicClaimsListSchema,
});
export type BulkRejectMechanicClaimsResponseDto = z.infer<
  typeof BulkRejectMechanicClaimsResponseDtoSchema
>;

/** Body for `POST .../claims/bulk-reject` (#526). Reviewer id comes from the session. */
export interface BulkRejectMechanicClaimsRequest {
  claimIds: string[];
  reason: string;
}

// ========== Request types ==========

export interface CostCapOverrideRequest {
  newCapUsd: number;
  reason: string;
}

export interface GenerateMechanicAnalysisRequest {
  sharedGameId: string;
  pdfDocumentId: string;
  costCapUsd: number;
  costCapOverride?: CostCapOverrideRequest;
  /** #539: LLM model override (routes provider by name, e.g. "meta-llama/llama-3.3-70b-instruct" → OpenRouter, "qwen2.5:3b" → Ollama). Null → DeepSeek default. */
  model?: string;
  /** #539: provider label for telemetry (e.g. "OpenRouter", "Ollama"). */
  provider?: string;
  /** #539: skip the idempotency short-circuit so a re-run with a different model creates a new analysis. */
  forceRegenerate?: boolean;
}

export interface SuppressMechanicAnalysisRequest {
  reason: string;
  requestSource: SuppressionRequestSourceValue;
  requestedAt?: string;
}

/** Body for `POST .../claims/{claimId}/reject` (ISSUE-584). */
export interface RejectMechanicClaimRequest {
  note: string;
}

/** Local validation bounds for the rejection note (mirror backend validator). */
export const REJECT_CLAIM_NOTE_MIN_LENGTH = 1;
export const REJECT_CLAIM_NOTE_MAX_LENGTH = 500;

/**
 * Local validation bound for the (optional) approve reviewer note. Mirrors
 * `ApproveMechanicClaimCommandValidator.MaximumLength(2000)` and the
 * `review_note` column (`varchar(2000)`).
 */
export const APPROVE_CLAIM_NOTE_MAX_LENGTH = 2000;

// ========== Labels ==========

export const MECHANIC_ANALYSIS_STATUS_LABELS: Record<number, string> = {
  0: 'Draft',
  1: 'In Review',
  2: 'Published',
  3: 'Rejected',
  4: 'Partially Extracted',
};

export const SUPPRESSION_REQUEST_SOURCE_LABELS: Record<number, string> = {
  1: 'Email',
  2: 'Legal',
  3: 'Other',
};

// ========== Routes ==========

/** #539 follow-up: read-only view of the current Mechanic Extractor prompt (system + per-section). */
export const MechanicPromptDtoSchema = z.object({
  promptVersion: z.string(),
  systemPrompt: z.string(),
  sections: z.array(
    z.object({
      section: z.number(),
      sectionName: z.string(),
      prompt: z.string(),
    })
  ),
});
export type MechanicPromptDto = z.infer<typeof MechanicPromptDtoSchema>;

export const MECHANIC_ANALYSES_ROUTES = {
  list: '/api/v1/admin/mechanic-analyses',
  create: '/api/v1/admin/mechanic-analyses',
  // #539 follow-up: read-only prompt inspection (system + per-section).
  prompt: '/api/v1/admin/mechanic-analyses/prompt',
  status: (id: string) => `/api/v1/admin/mechanic-analyses/${id}/status`,
  submitReview: (id: string) => `/api/v1/admin/mechanic-analyses/${id}/submit-review`,
  approve: (id: string) => `/api/v1/admin/mechanic-analyses/${id}/approve`,
  suppress: (id: string) => `/api/v1/admin/mechanic-analyses/${id}/suppress`,
  // ISSUE-584 — claims viewer endpoints
  claims: (id: string) => `/api/v1/admin/mechanic-analyses/${id}/claims`,
  approveClaim: (id: string, claimId: string) =>
    `/api/v1/admin/mechanic-analyses/${id}/claims/${claimId}/approve`,
  claimStructure: (id: string, claimId: string) =>
    `/api/v1/admin/mechanic-analyses/${id}/claims/${claimId}/structure`,
  rejectClaim: (id: string, claimId: string) =>
    `/api/v1/admin/mechanic-analyses/${id}/claims/${claimId}/reject`,
  bulkApproveClaims: (id: string) => `/api/v1/admin/mechanic-analyses/${id}/claims/bulk-approve`,
  bulkRejectClaims: (id: string) => `/api/v1/admin/mechanic-analyses/${id}/claims/bulk-reject`,
} as const;

export const MECHANIC_ANALYSES_PAGES = {
  analyses: '/admin/knowledge-base/mechanic-extractor/analyses',
} as const;
