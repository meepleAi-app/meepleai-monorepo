/**
 * ScoreTabContent — the Score tab on `RoundScores` (#4156 fetta 2, ADR-089).
 *
 * Executable examples of the issue: a score on the current round, a correction, a score on a
 * future round. Plus the derived round (D6), who may write, and what is never written.
 */

import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { IntlProvider } from 'react-intl';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { ReactElement } from 'react';

import { ConflictError } from '@/lib/api/core/errors';
import type { LiveSessionDto } from '@/lib/api/schemas/live-sessions.schemas';

import { ScoreTabContent } from '../ScoreTabContent';

const toastErrorMock = vi.hoisted(() => vi.fn());
const toastSuccessMock = vi.hoisted(() => vi.fn());
vi.mock('sonner', () => ({ toast: { error: toastErrorMock, success: toastSuccessMock } }));

const recordMock = vi.hoisted(() => vi.fn());
vi.mock('@/hooks/queries/useRecordRoundScore', () => ({
  useRecordRoundScore: () => ({ mutateAsync: recordMock, isPending: false }),
}));

const undoMock = vi.hoisted(() => vi.fn());
vi.mock('@/hooks/queries/useUndoRoundScore', () => ({
  useUndoRoundScore: () => ({ mutateAsync: undoMock, isPending: false }),
}));

const MESSAGES: Record<string, string> = {
  'pages.sessionLive.scoring.loadingLabel': 'Caricamento punteggi…',
  'pages.sessionLive.scoring.rounds.roundLabel': 'Round {round}',
  'pages.sessionLive.scoring.rounds.previousRound': 'Round precedente',
  'pages.sessionLive.scoring.rounds.nextRound': 'Round successivo',
  'pages.sessionLive.scoring.rounds.currentRound': 'Torna al round in corso',
  'pages.sessionLive.scoring.rounds.player': 'Giocatore',
  'pages.sessionLive.scoring.rounds.total': 'Totale',
  'pages.sessionLive.scoring.rounds.noDimensions': 'Nessuna dimensione',
  'pages.sessionLive.scoring.rounds.noPlayers': 'Nessun giocatore',
  'pages.sessionLive.scoring.rounds.cellAriaTemplate': '{dimension} di {player}, round {round}',
  'pages.sessionLive.scoring.rounds.saveError': 'Punteggio non salvato',
  'pages.sessionLive.scoring.rounds.notAnInteger': 'Numero intero',
  // #4728
  'pages.sessionLive.scoring.rounds.replaced': '{cell}: scritto {after} al posto di {before}',
  'pages.sessionLive.scoring.rounds.written': '{cell}: scritto {after}',
  'pages.sessionLive.scoring.rounds.undo': 'Annulla',
  'pages.sessionLive.scoring.rounds.undoneRestored': '{cell}: tornato a {before}',
  'pages.sessionLive.scoring.rounds.undoneCleared': '{cell}: punteggio tolto',
  'pages.sessionLive.scoring.rounds.undoChanged': '{cell}: non annullato, nel frattempo è cambiato',
  'pages.sessionLive.scoring.rounds.undoError': '{cell}: non annullato, riprova',
  // #4844
  'pages.sessionLive.conflicts.notStarted': 'La partita non è ancora avviata',
  'pages.sessionLive.conflicts.completed': 'La partita è già conclusa.',
  'pages.sessionLive.conflicts.concurrentEdit':
    'Qualcun altro ha appena modificato la partita: riprova.',
  'pages.sessionLive.conflicts.generic': 'Operazione non consentita',
};

function player(id: string, name: string, totalScore = 0, overrides: Record<string, unknown> = {}) {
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
    ...overrides,
  };
}

function session(overrides: Record<string, unknown> = {}): LiveSessionDto {
  return {
    id: 'live-1',
    status: 'InProgress',
    // 2 players, turn 3 → derived round 2.
    currentTurnIndex: 3,
    players: [player('marco', 'Marco', 10), player('giulia', 'Giulia', 0)],
    roundScores: [
      { playerId: 'marco', round: 2, dimension: 'punti', value: 10, unit: null, recordedAt: '' },
    ],
    scoringConfig: { enabledDimensions: ['punti'], dimensionUnits: {} },
    ...overrides,
  } as unknown as LiveSessionDto;
}

function renderTab(
  live: LiveSessionDto | null | undefined,
  viewerRole: 'Host' | 'Player' | 'Spectator' = 'Host'
): ReturnType<typeof render> {
  const ui: ReactElement = (
    <IntlProvider locale="it" messages={MESSAGES}>
      <ScoreTabContent sessionId="live-1" session={live} viewerRole={viewerRole} />
    </IntlProvider>
  );
  return render(ui);
}

function write(label: string, value: string) {
  const cell = screen.getByLabelText(label);
  fireEvent.change(cell, { target: { value } });
  fireEvent.blur(cell);
}

/** The cell is back to what the session holds: the write has been handled, message included. */
async function writeHandled(label: string, shown: string) {
  await waitFor(() => expect(screen.getByLabelText(label)).toHaveDisplayValue(shown));
}

describe('ScoreTabContent — #4156 fetta 2', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    recordMock.mockResolvedValue(null);
    undoMock.mockResolvedValue(undefined);
  });

  describe('what the tab shows', () => {
    it('waits for the live session', () => {
      renderTab(undefined);
      expect(screen.getByRole('status')).toHaveTextContent('Caricamento punteggi…');
    });

    it('says so when the game has no scoring dimension, or nobody scores', () => {
      const { unmount } = renderTab(
        session({ scoringConfig: { enabledDimensions: [], dimensionUnits: {} } })
      );
      expect(screen.getByRole('status')).toHaveTextContent('Nessuna dimensione');
      unmount();
      renderTab(session({ players: [player('ospite', 'Ospite', 0, { role: 'Spectator' })] }));
      expect(screen.getByRole('status')).toHaveTextContent('Nessun giocatore');
    });

    it('lists the scoring players with the cells of the round and the backend totals', () => {
      renderTab(
        session({
          players: [
            player('marco', 'Marco', 10),
            player('giulia', 'Giulia', 0),
            player('ospite', 'Ospite', 0, { role: 'Spectator' }),
          ],
        }),
        'Player'
      );
      const rows = screen.getAllByRole('row').slice(1);
      expect(rows.map(row => row.querySelector('th')?.textContent)).toEqual(['Marco', 'Giulia']);
      expect(rows[0]).toHaveTextContent('10');
      expect(rows[1]).toHaveTextContent('—');
    });

    it('shows the dimension unit in the column header', () => {
      renderTab(
        session({
          scoringConfig: { enabledDimensions: ['oro'], dimensionUnits: { oro: 'monete' } },
        })
      );
      expect(screen.getByRole('columnheader', { name: 'oro (monete)' })).toBeInTheDocument();
    });
  });

  describe('the round — derived (D6), changeable', () => {
    it('opens on the derived round of the game', () => {
      renderTab(session({ currentTurnIndex: 5 })); // 2 players → (5 − 1) / 2 + 1 = 3
      expect(screen.getByText('Round 3')).toBeInTheDocument();
    });

    it('is round 1 before the start', () => {
      renderTab(session({ currentTurnIndex: 0 }));
      expect(screen.getByText('Round 1')).toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Round precedente' })).toBeDisabled();
    });

    it('moves to another round and back to the current one', () => {
      renderTab(session());
      fireEvent.click(screen.getByRole('button', { name: 'Round successivo' }));
      expect(screen.getByText('Round 3')).toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: 'Torna al round in corso' }));
      expect(screen.getByText('Round 2')).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Torna al round in corso' })).toBeNull();
    });
  });

  describe('who writes', () => {
    it('the other players read, without inputs', () => {
      renderTab(session(), 'Player');
      expect(screen.queryByRole('spinbutton')).toBeNull();
    });

    it('nobody writes before the start or after the end', () => {
      const { unmount } = renderTab(session({ status: 'Created' }));
      expect(screen.queryByRole('spinbutton')).toBeNull();
      unmount();
      renderTab(session({ status: 'Completed' }));
      expect(screen.queryByRole('spinbutton')).toBeNull();
    });

    it('the host writes while the game is paused too', () => {
      renderTab(session({ status: 'Paused' }));
      expect(screen.getAllByRole('spinbutton').length).toBeGreaterThan(0);
    });
  });

  describe('executable examples', () => {
    it('a score on the current round is a new cell (POST)', async () => {
      renderTab(session());
      write('punti di Giulia, round 2', '30');
      await waitFor(() =>
        expect(recordMock).toHaveBeenCalledWith({
          request: { playerId: 'giulia', round: 2, dimension: 'punti', value: 30 },
          correction: false,
        })
      );
    });

    it('a correction rewrites a cell that has a value (PUT)', async () => {
      renderTab(session());
      write('punti di Marco, round 2', '12');
      await waitFor(() =>
        expect(recordMock).toHaveBeenCalledWith({
          request: { playerId: 'marco', round: 2, dimension: 'punti', value: 12 },
          correction: true,
        })
      );
    });

    it('a score on a future round is a new cell of that round', async () => {
      renderTab(session());
      fireEvent.click(screen.getByRole('button', { name: 'Round successivo' }));
      write('punti di Marco, round 3', '5');
      await waitFor(() =>
        expect(recordMock).toHaveBeenCalledWith({
          request: { playerId: 'marco', round: 3, dimension: 'punti', value: 5 },
          correction: false,
        })
      );
    });

    it('sends the unit of the dimension', async () => {
      renderTab(
        session({
          scoringConfig: { enabledDimensions: ['oro'], dimensionUnits: { oro: 'monete' } },
        })
      );
      write('oro di Giulia, round 2', '7');
      await waitFor(() =>
        expect(recordMock).toHaveBeenCalledWith({
          request: { playerId: 'giulia', round: 2, dimension: 'oro', value: 7, unit: 'monete' },
          correction: false,
        })
      );
    });

    it('Enter writes the cell', async () => {
      renderTab(session());
      const cell = screen.getByLabelText('punti di Giulia, round 2');
      cell.focus();
      fireEvent.change(cell, { target: { value: '4' } });
      fireEvent.keyDown(cell, { key: 'Enter' });
      await waitFor(() => expect(recordMock).toHaveBeenCalledTimes(1));
    });
  });

  describe('what is never written', () => {
    it('an unchanged or emptied cell', async () => {
      renderTab(session());
      write('punti di Marco, round 2', '10');
      write('punti di Giulia, round 2', '');
      // Give the write queue a turn: nothing must have been sent.
      await Promise.resolve();
      expect(recordMock).not.toHaveBeenCalled();
    });

    it('a value that is not a whole number, with a message', async () => {
      renderTab(session());
      write('punti di Giulia, round 2', '2.5');
      await Promise.resolve();
      expect(recordMock).not.toHaveBeenCalled();
      expect(toastErrorMock).toHaveBeenCalledWith('Numero intero', expect.anything());
    });
  });

  describe('writes', () => {
    it('go one at a time: the second starts when the first is done', async () => {
      let finishFirst: () => void = () => undefined;
      recordMock.mockImplementationOnce(
        () => new Promise<void>(resolve => (finishFirst = resolve))
      );
      renderTab(session());
      write('punti di Giulia, round 2', '30');
      write('punti di Marco, round 2', '12');
      await waitFor(() => expect(recordMock).toHaveBeenCalledTimes(1));
      finishFirst();
      await waitFor(() => expect(recordMock).toHaveBeenCalledTimes(2));
    });

    it('a failed write says so', async () => {
      recordMock.mockRejectedValueOnce(new Error('409'));
      renderTab(session());
      write('punti di Giulia, round 2', '30');
      await waitFor(() =>
        expect(toastErrorMock).toHaveBeenCalledWith('Punteggio non salvato', expect.anything())
      );
    });

    // #4844: a 409 says why, and «riprova» would be a lie there — trying again cannot succeed. The
    // one exception is the xmin concurrent edit (ADR-060), where trying again is exactly the advice.
    it.each([
      ['session_completed', 'La partita è già conclusa.'],
      ['session_not_started', 'La partita non è ancora avviata'],
      ['session_frozen', 'Operazione non consentita'],
      ['concurrent_edit', 'Qualcun altro ha appena modificato la partita: riprova.'],
    ])(
      'a 409 with code %s reads by code, not as «riprova» nor as the server text',
      async (code, expected) => {
        recordMock.mockRejectedValueOnce(
          new ConflictError({ message: 'Cannot record scores in Completed status.', code })
        );
        renderTab(session());
        write('punti di Giulia, round 2', '30');
        await waitFor(() =>
          expect(toastErrorMock).toHaveBeenCalledWith(expected, expect.anything())
        );
        expect(toastErrorMock).not.toHaveBeenCalledWith('Punteggio non salvato', expect.anything());
      }
    );
  });

  // #4728: writing replaces the cell, and the backend answers with the value it replaced. The host
  // sees it, because the cell on screen can be stale: someone else may have written it meanwhile.
  // One notice for the last write (decided on 2026-12-24): a new write takes the place of the one
  // before, and «Annulla» undoes the write it names.
  describe('#4728: one notice for the last write', () => {
    it('a correction says what it replaced', async () => {
      recordMock.mockResolvedValueOnce({ value: 25, previousValue: 10 });
      renderTab(session());
      write('punti di Marco, round 2', '25');
      await waitFor(() =>
        expect(toastSuccessMock).toHaveBeenCalledWith(
          'punti di Marco, round 2: scritto 25 al posto di 10',
          expect.anything()
        )
      );
    });

    it('the value it replaced is the backend one, not the one on screen', async () => {
      // On screen Marco has 10; meanwhile someone else wrote 7, and that is what 25 replaced.
      recordMock.mockResolvedValueOnce({ value: 25, previousValue: 7 });
      renderTab(session());
      write('punti di Marco, round 2', '25');
      await waitFor(() =>
        expect(toastSuccessMock).toHaveBeenCalledWith(
          'punti di Marco, round 2: scritto 25 al posto di 7',
          expect.anything()
        )
      );
    });

    it('replacing a 0 says so: a 0 was written', async () => {
      recordMock.mockResolvedValueOnce({ value: 4, previousValue: 0 });
      renderTab(
        session({
          roundScores: [
            {
              playerId: 'marco',
              round: 2,
              dimension: 'punti',
              value: 0,
              unit: null,
              recordedAt: '',
            },
          ],
        })
      );
      write('punti di Marco, round 2', '4');
      await waitFor(() =>
        expect(toastSuccessMock).toHaveBeenCalledWith(
          'punti di Marco, round 2: scritto 4 al posto di 0',
          expect.anything()
        )
      );
    });

    it('a first score on an empty cell says it was written: it can be undone too', async () => {
      recordMock.mockResolvedValueOnce({ value: 30, previousValue: null });
      renderTab(session());
      write('punti di Giulia, round 2', '30');
      await waitFor(() =>
        expect(toastSuccessMock).toHaveBeenCalledWith(
          'punti di Giulia, round 2: scritto 30',
          expect.objectContaining({ action: expect.objectContaining({ label: 'Annulla' }) })
        )
      );
    });

    it('the notice offers «Annulla»', async () => {
      recordMock.mockResolvedValueOnce({ value: 25, previousValue: 10 });
      renderTab(session());
      write('punti di Marco, round 2', '25');
      await waitFor(() => expect(toastSuccessMock).toHaveBeenCalledTimes(1));
      expect(lastNotice().options.action.label).toBe('Annulla');
    });

    it('a second write takes the place of the first notice, and «Annulla» undoes the second', async () => {
      recordMock
        .mockResolvedValueOnce({ value: 25, previousValue: 10 })
        .mockResolvedValueOnce({ value: 3, previousValue: null });
      renderTab(session());
      write('punti di Marco, round 2', '25');
      write('punti di Giulia, round 2', '3');
      await waitFor(() => expect(toastSuccessMock).toHaveBeenCalledTimes(2));
      const [first, second] = toastSuccessMock.mock.calls.map(
        call => (call[1] as { id: string }).id
      );
      expect(second).toBe(first);

      lastNotice().options.action.onClick();

      await waitFor(() => expect(undoMock).toHaveBeenCalledTimes(1));
      expect(undoMock).toHaveBeenCalledWith(
        expect.objectContaining({ playerId: 'giulia', writtenValue: 3, previousValue: null })
      );
    });

    it('the message arrives even if the tab closed meanwhile: it is still true', async () => {
      let answer: (written: unknown) => void = () => undefined;
      recordMock.mockImplementationOnce(() => new Promise(resolve => (answer = resolve)));
      const { unmount } = renderTab(session());
      write('punti di Marco, round 2', '25');
      await waitFor(() => expect(recordMock).toHaveBeenCalledTimes(1));
      unmount();
      answer({ value: 25, previousValue: 10 });
      await waitFor(() =>
        expect(toastSuccessMock).toHaveBeenCalledWith(
          'punti di Marco, round 2: scritto 25 al posto di 10',
          expect.anything()
        )
      );
    });

    it('a backend from before #5590, which answers 204, says nothing: there is nothing to undo with', async () => {
      recordMock.mockResolvedValueOnce(null);
      renderTab(session());
      write('punti di Giulia, round 2', '30');
      await writeHandled('punti di Giulia, round 2', '');
      expect(recordMock).toHaveBeenCalledTimes(1);
      expect(toastSuccessMock).not.toHaveBeenCalled();
      // The score is saved: «non salvato» would be a lie.
      expect(toastErrorMock).not.toHaveBeenCalled();
    });

    it('rewriting the value the cell already held says nothing', async () => {
      // On screen 10, but someone else already wrote 25: writing 25 changed nothing.
      recordMock.mockResolvedValueOnce({ value: 25, previousValue: 25 });
      renderTab(session());
      write('punti di Marco, round 2', '25');
      await writeHandled('punti di Marco, round 2', '10');
      expect(recordMock).toHaveBeenCalledTimes(1);
      expect(toastSuccessMock).not.toHaveBeenCalled();
      expect(toastErrorMock).not.toHaveBeenCalled();
    });

    it('a failed write says only that it failed', async () => {
      recordMock.mockRejectedValueOnce(new Error('500'));
      renderTab(session());
      write('punti di Marco, round 2', '25');
      await waitFor(() =>
        expect(toastErrorMock).toHaveBeenCalledWith('Punteggio non salvato', expect.anything())
      );
      expect(toastSuccessMock).not.toHaveBeenCalled();
    });
  });

  // #4728 fetta 3b: «Annulla» sends the cell with the value written and the one it replaced, as the
  // write answered them. The backend restores the previous value, or empties the cell for `null`,
  // and refuses with `score_changed` if the cell no longer holds what was written.
  describe('#4728: «Annulla»', () => {
    async function noticeAfterWriting(
      label: string,
      value: string,
      written: { value: number; previousValue: number | null }
    ) {
      recordMock.mockResolvedValueOnce(written);
      write(label, value);
      await waitFor(() => expect(toastSuccessMock).toHaveBeenCalledTimes(1));
      return lastNotice();
    }

    it('undoing a correction sends what the write answered, and says the cell is back', async () => {
      renderTab(session());
      const notice = await noticeAfterWriting('punti di Marco, round 2', '25', {
        value: 25,
        previousValue: 10,
      });

      notice.options.action.onClick();

      await waitFor(() =>
        expect(toastSuccessMock).toHaveBeenCalledWith(
          'punti di Marco, round 2: tornato a 10',
          expect.anything()
        )
      );
      expect(undoMock).toHaveBeenCalledWith({
        playerId: 'marco',
        round: 2,
        dimension: 'punti',
        writtenValue: 25,
        previousValue: 10,
      });
    });

    it('undoing a first score empties the cell, and says so', async () => {
      renderTab(session());
      const notice = await noticeAfterWriting('punti di Giulia, round 2', '30', {
        value: 30,
        previousValue: null,
      });

      notice.options.action.onClick();

      await waitFor(() =>
        expect(toastSuccessMock).toHaveBeenCalledWith(
          'punti di Giulia, round 2: punteggio tolto',
          expect.anything()
        )
      );
      expect(undoMock).toHaveBeenCalledWith(
        expect.objectContaining({ playerId: 'giulia', writtenValue: 30, previousValue: null })
      );
    });

    it('the answer to an undo never takes the place of a notice: a later write keeps its «Annulla»', async () => {
      renderTab(session());
      const notice = await noticeAfterWriting('punti di Marco, round 2', '25', {
        value: 25,
        previousValue: 10,
      });

      notice.options.action.onClick();

      await waitFor(() => expect(toastSuccessMock).toHaveBeenCalledTimes(2));
      const answerId = (toastSuccessMock.mock.calls[1]?.[1] as { id: string }).id;
      expect(answerId).not.toBe(notice.options.id);
    });

    it('a cell changed meanwhile is not undone, and says so', async () => {
      undoMock.mockRejectedValueOnce(
        new ConflictError({ message: 'The score changed', code: 'score_changed' })
      );
      renderTab(session());
      const notice = await noticeAfterWriting('punti di Marco, round 2', '25', {
        value: 25,
        previousValue: 10,
      });

      notice.options.action.onClick();

      await waitFor(() =>
        expect(toastErrorMock).toHaveBeenCalledWith(
          'punti di Marco, round 2: non annullato, nel frattempo è cambiato',
          expect.anything()
        )
      );
      expect(toastSuccessMock).toHaveBeenCalledTimes(1);
    });

    it.each([
      [
        'a game already over',
        new ConflictError({ message: 'x', code: 'session_completed' }),
        'La partita è già conclusa.',
      ],
      ['a failed request', new Error('500'), 'punti di Marco, round 2: non annullato, riprova'],
    ])('%s says why the undo did not happen', async (_case, failure, expected) => {
      undoMock.mockRejectedValueOnce(failure);
      renderTab(session());
      const notice = await noticeAfterWriting('punti di Marco, round 2', '25', {
        value: 25,
        previousValue: 10,
      });

      notice.options.action.onClick();

      await waitFor(() => expect(toastErrorMock).toHaveBeenCalledWith(expected, expect.anything()));
    });

    it('an undo waits for a write in flight: writes go one at a time', async () => {
      let answerSecond: (written: unknown) => void = () => undefined;
      renderTab(session());
      const notice = await noticeAfterWriting('punti di Marco, round 2', '25', {
        value: 25,
        previousValue: 10,
      });
      recordMock.mockImplementationOnce(() => new Promise(resolve => (answerSecond = resolve)));
      write('punti di Giulia, round 2', '3');
      await waitFor(() => expect(recordMock).toHaveBeenCalledTimes(2));

      notice.options.action.onClick();
      await Promise.resolve();
      expect(undoMock).not.toHaveBeenCalled();

      answerSecond({ value: 3, previousValue: null });
      await waitFor(() => expect(undoMock).toHaveBeenCalledTimes(1));
    });

    it('an undo from a notice still open after the tab closed goes, and says how it went', async () => {
      undoMock.mockRejectedValueOnce(
        new ConflictError({ message: 'The score changed', code: 'score_changed' })
      );
      const { unmount } = renderTab(session());
      const notice = await noticeAfterWriting('punti di Marco, round 2', '25', {
        value: 25,
        previousValue: 10,
      });
      unmount();

      notice.options.action.onClick();

      await waitFor(() => expect(undoMock).toHaveBeenCalledTimes(1));
      // A failure must reach the host even then: otherwise they believe the score was undone.
      await waitFor(() =>
        expect(toastErrorMock).toHaveBeenCalledWith(
          'punti di Marco, round 2: non annullato, nel frattempo è cambiato',
          expect.anything()
        )
      );
    });
  });
});

/** The last notice the tab opened: its text and its options, «Annulla» included. */
function lastNotice(): {
  text: string;
  options: { id: string; action: { label: string; onClick: () => void } };
} {
  const call = toastSuccessMock.mock.calls.at(-1);
  if (!call) throw new Error('no notice was opened');
  return {
    text: call[0] as string,
    options: call[1] as { id: string; action: { label: string; onClick: () => void } },
  };
}
