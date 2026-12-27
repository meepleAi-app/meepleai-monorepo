/**
 * #4755 (8a) — the play-record cards write the duration in hours and minutes, also for a play recorded from a live
 * session, whose `TimeSpan` carries the fraction of a second (`00:14:36.2750260`). Both cards showed that string as
 * it was: «⏱ 00:14:36.2750260».
 */
import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import type { PlayRecordSummary } from '@/lib/api/schemas/play-records.schemas';
import { ItalianIntl } from '@/test-utils/intl-wrapper';

import { RecordCardGrid } from '../RecordCardGrid';
import { RecordCardList } from '../RecordCardList';

vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: vi.fn() }),
}));

// The cover lookup is not under test: no game, no request.
vi.mock('@/lib/play-records/useSharedGames', () => ({
  useSharedGames: () => ({ data: undefined }),
}));

const RECORD: PlayRecordSummary = {
  id: '550e8400-e29b-41d4-a716-446655440000',
  gameName: 'Catan',
  sessionDate: '2026-12-20T20:00:00Z',
  duration: '00:14:36.2750260',
  status: 'Completed',
  playerCount: 4,
  gameId: null,
  winnerPlayerIds: [],
  outcomeType: 'competitive',
};

describe.each([
  ['RecordCardGrid', RecordCardGrid],
  ['RecordCardList', RecordCardList],
])('%s', (_name, Card) => {
  it('writes the duration of a live play in minutes, without the raw TimeSpan', () => {
    render(
      <ItalianIntl>
        <Card record={RECORD} />
      </ItalianIntl>
    );

    const card = screen.getByRole('button');
    expect(card).toHaveTextContent('⏱ 14min');
    expect(card).not.toHaveTextContent('00:14:36');
  });
});
