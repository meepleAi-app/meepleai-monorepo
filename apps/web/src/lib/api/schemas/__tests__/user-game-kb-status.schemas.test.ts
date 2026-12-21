import { describe, expect, it } from 'vitest';
import { UserGameKbStatusSchema } from '../knowledge-base.schemas';

/**
 * #5332: GET /games/{id}/knowledge-base says whether the requester may rebuild the KB (`canReindex`), and the hub shows
 * «Re-index all» only then. Zod drops a key the schema does not name: without it the hub would never see a yes.
 */
describe('UserGameKbStatusSchema (#5332)', () => {
  const base = {
    gameId: '6ba7b810-9dad-11d1-80b4-00c04fd430c8',
    isIndexed: true,
    documentCount: 2,
    coverageScore: 60,
    coverageLevel: 'Standard',
    suggestedQuestions: [],
  };

  it('keeps canReindex from the server', () => {
    expect(UserGameKbStatusSchema.parse({ ...base, canReindex: true }).canReindex).toBe(true);
    expect(UserGameKbStatusSchema.parse({ ...base, canReindex: false }).canReindex).toBe(false);
  });

  it('reads a payload without canReindex as no answer, not as a yes', () => {
    expect(UserGameKbStatusSchema.parse(base).canReindex).toBeUndefined();
  });
});
