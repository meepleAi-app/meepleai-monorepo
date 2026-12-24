/**
 * useUndoRoundScore — #4728 fetta 3b: undoes a score write through
 * `POST /api/v1/live-sessions/{id}/scores/undo`, and the live session is refetched afterwards,
 * whether the undo went through or the cell had changed meanwhile.
 */

import { QueryClientProvider } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { ReactNode } from 'react';

import { createTestQueryClient } from '@/__tests__/utils/query-test-utils';
import { ConflictError } from '@/lib/api/core/errors';

import { liveSessionKeys } from '../useLiveSession';
import { useUndoRoundScore } from '../useUndoRoundScore';

const undoScore = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { liveSessions: { undoScore } } }));

const REQUEST = {
  playerId: 'giulia',
  round: 2,
  dimension: 'punti',
  writtenValue: 30,
  previousValue: 12,
};

function setup() {
  const queryClient = createTestQueryClient();
  const invalidate = vi.spyOn(queryClient, 'invalidateQueries');
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
  );
  const { result } = renderHook(() => useUndoRoundScore('live-1'), { wrapper });
  return { result, invalidate };
}

describe('useUndoRoundScore', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    undoScore.mockResolvedValue(undefined);
  });

  it('undoes the write and refetches the live session', async () => {
    const { result, invalidate } = setup();

    await result.current.mutateAsync(REQUEST);

    expect(undoScore).toHaveBeenCalledWith('live-1', REQUEST);
    await waitFor(() =>
      expect(invalidate).toHaveBeenCalledWith({ queryKey: liveSessionKeys.detail('live-1') })
    );
  });

  it('a cell changed meanwhile rejects, and the session is refetched: the sheet shows what it holds now', async () => {
    const conflict = new ConflictError({ message: 'The score changed', code: 'score_changed' });
    undoScore.mockRejectedValueOnce(conflict);
    const { result, invalidate } = setup();

    await expect(result.current.mutateAsync(REQUEST)).rejects.toBe(conflict);

    await waitFor(() =>
      expect(invalidate).toHaveBeenCalledWith({ queryKey: liveSessionKeys.detail('live-1') })
    );
  });
});
