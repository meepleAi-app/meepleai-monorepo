import { describe, it, expect } from 'vitest';

import { ListCheckpointsResultSchema } from '../session-tracking.schemas';

// #5515: session_checkpoints.CreatedBy has a SET NULL key to users. A checkpoint saved by a player who then deleted
// the account stays with the session, without its author: the list comes back with createdBy null, and must still
// parse, or the whole checkpoint panel fails.
const checkpoint = (createdBy: string | null) => ({
  id: '11111111-1111-4111-8111-111111111111',
  name: 'Before the last round',
  createdAt: '2026-12-22T20:15:00Z',
  createdBy,
  diaryEventCount: 12,
});

describe('ListCheckpointsResultSchema', () => {
  it('reads a checkpoint whose author deleted the account', () => {
    const parsed = ListCheckpointsResultSchema.parse({ checkpoints: [checkpoint(null)] });

    expect(parsed.checkpoints[0].createdBy).toBeNull();
  });

  it('still reads the author when there is one', () => {
    const parsed = ListCheckpointsResultSchema.parse({
      checkpoints: [checkpoint('22222222-2222-4222-8222-222222222222')],
    });

    expect(parsed.checkpoints[0].createdBy).toBe('22222222-2222-4222-8222-222222222222');
  });
});
