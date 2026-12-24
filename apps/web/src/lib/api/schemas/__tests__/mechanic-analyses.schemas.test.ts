import { describe, expect, it } from 'vitest';
import {
  MechanicClaimDtoSchema,
  BulkRejectMechanicClaimsResponseDtoSchema,
  MechanicClaimValidationDtoSchema,
  MechanicAnalysisStatusDtoSchema,
} from '../mechanic-analyses.schemas';

describe('mechanic-analyses schemas #526', () => {
  it('parses validations[] + reviewNote on a claim', () => {
    const parsed = MechanicClaimDtoSchema.parse({
      id: '11111111-1111-4111-8111-111111111111',
      analysisId: '22222222-2222-4222-8222-222222222222',
      section: 1,
      text: 't',
      displayOrder: 0,
      status: 0,
      reviewedBy: null,
      reviewedAt: null,
      rejectionNote: null,
      reviewNote: null,
      citations: [],
      validations: [{ rule: 'T1', outcome: 'pass', message: null }],
    });
    expect(parsed.validations[0].rule).toBe('T1');
  });

  it('parses bulk-reject response', () => {
    const r = BulkRejectMechanicClaimsResponseDtoSchema.parse({
      rejectedCount: 2,
      skippedAlreadyRejectedCount: 0,
      claims: [],
    });
    expect(r.rejectedCount).toBe(2);
  });
});

describe('MechanicAnalysisStatusDtoSchema #5515', () => {
  const status = {
    id: '11111111-1111-4111-8111-111111111111',
    sharedGameId: '22222222-2222-4222-8222-222222222222',
    pdfDocumentId: '33333333-3333-4333-8333-333333333333',
    promptVersion: 'v1',
    status: 1,
    rejectionReason: null,
    createdBy: '44444444-4444-4444-8444-444444444444',
    createdAt: '2026-12-24T10:00:00Z',
    reviewedBy: null,
    reviewedAt: null,
    provider: 'deepseek',
    modelUsed: 'deepseek-chat',
    totalTokensUsed: 0,
    estimatedCostUsd: 0,
    costCapUsd: 1,
    costCapOverrideApplied: false,
    costCapOverrideAt: null,
    costCapOverrideBy: null,
    costCapOverrideReason: null,
    isSuppressed: false,
    suppressedAt: null,
    suppressedBy: null,
    suppressionReason: null,
    claimsCount: 0,
    sectionRuns: [],
  };

  it('accepts an analysis whose creator deleted the account (createdBy null)', () => {
    // Il backend scrive null quando il creatore se ne va: senza .nullable() la pagina di revisione non si apre più.
    const parsed = MechanicAnalysisStatusDtoSchema.parse({ ...status, createdBy: null });
    expect(parsed.createdBy).toBeNull();
  });

  it('still requires createdBy to be a uuid when it is there', () => {
    expect(MechanicAnalysisStatusDtoSchema.parse(status).createdBy).toBe(status.createdBy);
    expect(() =>
      MechanicAnalysisStatusDtoSchema.parse({ ...status, createdBy: 'not-a-uuid' })
    ).toThrow();
  });
});

describe('MechanicClaimValidationDtoSchema #2782', () => {
  it('preserves the T3b score field (guards against Zod silent-drop)', () => {
    const parsed = MechanicClaimValidationDtoSchema.parse({
      rule: 'T3b',
      outcome: 'pass',
      message: null,
      score: 0.87,
    });
    expect(parsed.score).toBe(0.87);
  });

  it('allows a null/absent score for non-T3b rules', () => {
    const parsed = MechanicClaimValidationDtoSchema.parse({
      rule: 'T1',
      outcome: 'fail',
      message: 'too long',
    });
    expect(parsed.score ?? null).toBeNull();
  });
});
