/**
 * ScoreTabContent — the one notice with «Annulla», on screen (#4728 fetta 3b).
 *
 * `ScoreTabContent.test.tsx` asserts what the tab asks of sonner. This file mounts the real `Toaster`
 * and asserts what the host sees: one notice at a time, for the last write, whose «Annulla» undoes
 * that write and gives way to the answer.
 */

import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { IntlProvider } from 'react-intl';
import { toast } from 'sonner';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { Toaster } from '@/components/ui/feedback/sonner';
import type { LiveSessionDto } from '@/lib/api/schemas/live-sessions.schemas';

import { ScoreTabContent } from '../ScoreTabContent';

const recordMock = vi.hoisted(() => vi.fn());
vi.mock('@/hooks/queries/useRecordRoundScore', () => ({
  useRecordRoundScore: () => ({ mutateAsync: recordMock, isPending: false }),
}));

const undoMock = vi.hoisted(() => vi.fn());
vi.mock('@/hooks/queries/useUndoRoundScore', () => ({
  useUndoRoundScore: () => ({ mutateAsync: undoMock, isPending: false }),
}));

const MESSAGES: Record<string, string> = {
  'pages.sessionLive.scoring.rounds.roundLabel': 'Round {round}',
  'pages.sessionLive.scoring.rounds.previousRound': 'Round precedente',
  'pages.sessionLive.scoring.rounds.nextRound': 'Round successivo',
  'pages.sessionLive.scoring.rounds.currentRound': 'Torna al round in corso',
  'pages.sessionLive.scoring.rounds.player': 'Giocatore',
  'pages.sessionLive.scoring.rounds.total': 'Totale',
  'pages.sessionLive.scoring.rounds.cellAriaTemplate': '{dimension} di {player}, round {round}',
  'pages.sessionLive.scoring.rounds.replaced': '{cell}: scritto {after} al posto di {before}',
  'pages.sessionLive.scoring.rounds.written': '{cell}: scritto {after}',
  'pages.sessionLive.scoring.rounds.undo': 'Annulla',
  'pages.sessionLive.scoring.rounds.undoneRestored': '{cell}: tornato a {before}',
  'pages.sessionLive.scoring.rounds.undoneCleared': '{cell}: punteggio tolto',
};

function player(id: string, name: string, totalScore: number) {
  return {
    id,
    userId: null,
    displayName: name,
    avatarUrl: null,
    color: 'Red',
    role: 'Player',
    teamId: null,
    totalScore,
    currentRank: 1,
    joinedAt: '2026-10-14T10:00:00Z',
    isActive: true,
  };
}

const SESSION = {
  id: 'live-1',
  status: 'InProgress',
  // 2 players, turn 3 → derived round 2.
  currentTurnIndex: 3,
  players: [player('marco', 'Marco', 10), player('giulia', 'Giulia', 0)],
  roundScores: [
    { playerId: 'marco', round: 2, dimension: 'punti', value: 10, unit: null, recordedAt: '' },
  ],
  scoringConfig: { enabledDimensions: ['punti'], dimensionUnits: {} },
} as unknown as LiveSessionDto;

function renderTabWithToaster() {
  return render(
    <IntlProvider locale="it" messages={MESSAGES}>
      <Toaster />
      <ScoreTabContent sessionId="live-1" session={SESSION} viewerRole="Host" />
    </IntlProvider>
  );
}

function write(label: string, value: string) {
  const cell = screen.getByLabelText(label);
  fireEvent.change(cell, { target: { value } });
  fireEvent.blur(cell);
}

describe('ScoreTabContent — the notice with «Annulla», on screen (#4728)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    undoMock.mockResolvedValue(undefined);
  });

  afterEach(() => {
    act(() => {
      toast.dismiss();
    });
  });

  it('shows one notice, for the last write: the second write takes the place of the first', async () => {
    recordMock
      .mockResolvedValueOnce({ value: 25, previousValue: 10 })
      .mockResolvedValueOnce({ value: 3, previousValue: null });
    renderTabWithToaster();

    write('punti di Marco, round 2', '25');
    expect(
      await screen.findByText('punti di Marco, round 2: scritto 25 al posto di 10')
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Annulla' })).toBeInTheDocument();

    write('punti di Giulia, round 2', '3');
    expect(await screen.findByText('punti di Giulia, round 2: scritto 3')).toBeInTheDocument();
    await waitFor(() =>
      expect(
        screen.queryByText('punti di Marco, round 2: scritto 25 al posto di 10')
      ).not.toBeInTheDocument()
    );
    expect(screen.getAllByRole('button', { name: 'Annulla' })).toHaveLength(1);
  });

  it('«Annulla» undoes the write the notice names, and the notice gives way to the answer', async () => {
    const user = userEvent.setup();
    recordMock.mockResolvedValueOnce({ value: 25, previousValue: 10 });
    renderTabWithToaster();

    write('punti di Marco, round 2', '25');
    await user.click(await screen.findByRole('button', { name: 'Annulla' }));

    expect(await screen.findByText('punti di Marco, round 2: tornato a 10')).toBeInTheDocument();
    expect(undoMock).toHaveBeenCalledWith({
      playerId: 'marco',
      round: 2,
      dimension: 'punti',
      writtenValue: 25,
      previousValue: 10,
    });
    await waitFor(() =>
      expect(screen.queryByRole('button', { name: 'Annulla' })).not.toBeInTheDocument()
    );
  });
});
