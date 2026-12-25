/**
 * AssistantProposalCard — what a score card says about the cell it writes (#4728).
 *
 * `RecordScore` replaces the cell (player, dimension, round): the card is where the host sees what it was and what it
 * becomes, before and after confirming. The value is the cell's, not the player's total: a card that said «Totale» for
 * the value of one round sent the host to check the wrong number.
 */

import type { ComponentProps } from 'react';

import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import type { AssistantProposalDto } from '@/lib/api/schemas/live-sessions.schemas';
import { EnglishIntl, ItalianIntl } from '@/test-utils/intl-wrapper';

import { AssistantProposalCard } from '../assistant/AssistantProposalCard';

function proposal(overrides: Partial<AssistantProposalDto> = {}): AssistantProposalDto {
  return {
    id: 'p1',
    kind: 'Score',
    status: 'Pending',
    messageId: 'm2',
    playerId: 'marco',
    playerName: 'Marco',
    dimension: 'punti',
    round: 2,
    points: 3,
    cellValueBefore: 5,
    resultingValue: 8,
    expectedTurnIndex: null,
    confirmedPoints: null,
    failureCode: null,
    summary: '+3 punti a Marco, round 2',
    ...overrides,
  };
}

type CardProps = Partial<Omit<ComponentProps<typeof AssistantProposalCard>, 'proposal'>>;

function card(overrides: Partial<AssistantProposalDto> = {}, props: CardProps = {}) {
  return (
    <AssistantProposalCard
      proposal={proposal(overrides)}
      confirmBlocked={false}
      confirming={false}
      rejecting={false}
      errorCode={null}
      onConfirm={vi.fn()}
      onReject={vi.fn()}
      canUndo={false}
      undoing={false}
      undoOutcome={null}
      onUndo={vi.fn()}
      {...props}
    />
  );
}

function renderCard(overrides: Partial<AssistantProposalDto> = {}, wrapper = ItalianIntl) {
  return render(card(overrides), { wrapper });
}

const cellLine = () => document.querySelector('[data-slot="assistant-proposal-cell"]');

describe('AssistantProposalCard — the value of the cell (#4728)', () => {
  it('before confirming, it says what the cell is and what it becomes', () => {
    renderCard();

    expect(cellLine()).toHaveTextContent('Da 5 a 8 alla conferma');
  });

  it('it does not call the value of one round a total', () => {
    renderCard();

    expect(cellLine()).not.toBeNull();
    expect(screen.queryByText(/totale/i)).toBeNull();
  });

  it('applied from another device it shows no value: its points may be a correction', () => {
    renderCard({ status: 'Applying' });

    expect(cellLine()).toBeNull();
  });

  // The card stays in the history: «ora 8» would stop being true at the next edit of the cell.
  it('once confirmed, it says what was written in place of what', () => {
    renderCard({ status: 'Accepted' });

    expect(cellLine()).toHaveTextContent('Scritto 8 al posto di 5');
  });

  it('confirmed with a correction, the value is the corrected one', () => {
    renderCard({ status: 'Edited', confirmedPoints: 4, resultingValue: 9 });

    expect(cellLine()).toHaveTextContent('Scritto 9 al posto di 5');
  });

  it('an empty cell reads as 0, the value the totals give it', () => {
    renderCard({ cellValueBefore: 0, points: 3, resultingValue: 3 });

    expect(cellLine()).toHaveTextContent('Da 0 a 3 alla conferma');
  });

  it.each(['Rejected', 'Expired', 'Stale', 'Failed'])(
    'a card that wrote nothing (%s) shows no value: it would be a value that never was',
    status => {
      renderCard({ status });

      expect(cellLine()).toBeNull();
    }
  );

  it('without the value before, it says only what the cell becomes', () => {
    renderCard({ cellValueBefore: null });

    expect(cellLine()).toHaveTextContent('Dopo la conferma: 8');
  });

  it('a card that passes the turn has no cell, whatever values it carries', () => {
    renderCard({
      kind: 'AdvanceTurn',
      playerId: null,
      playerName: null,
      dimension: null,
      round: null,
      points: null,
      cellValueBefore: 1,
      resultingValue: 3,
    });

    expect(cellLine()).toBeNull();
  });

  describe('while correcting', () => {
    function startCorrecting(): HTMLInputElement {
      fireEvent.click(screen.getByRole('button', { name: 'Correggi' }));
      return screen.getByLabelText('Punti corretti') as HTMLInputElement;
    }

    it('it shows where the corrected points bring the cell', () => {
      renderCard();
      const input = startCorrecting();

      fireEvent.change(input, { target: { value: '30' } });

      expect(cellLine()).toHaveTextContent('Da 5 a 35 alla conferma');
    });

    it('a negative correction takes points away', () => {
      renderCard();

      fireEvent.change(startCorrecting(), { target: { value: '-30' } });

      expect(cellLine()).toHaveTextContent('Da 5 a -25 alla conferma');
    });

    // The answer of a confirmation comes after a round trip, with the card still pending: on slow Wi-Fi the
    // line must not go back to the proposed points, as if the correction had been dropped.
    it('while the correction is on its way, the line keeps the corrected points', () => {
      const onConfirm = vi.fn();
      const { rerender } = render(card({}, { onConfirm }), { wrapper: ItalianIntl });
      fireEvent.change(startCorrecting(), { target: { value: '30' } });
      fireEvent.click(screen.getByRole('button', { name: 'Conferma con correzione' }));
      expect(onConfirm).toHaveBeenCalledWith(30);

      rerender(card({}, { onConfirm, confirming: true }));
      expect(cellLine()).toHaveTextContent('Da 5 a 35 alla conferma');

      // Refused: the card is pending again, with the proposed points.
      rerender(card({}, { onConfirm, errorCode: 'other' }));
      expect(cellLine()).toHaveTextContent('Da 5 a 8 alla conferma');

      // A plain confirmation after it is the proposed points, not the correction sent before.
      fireEvent.click(screen.getByRole('button', { name: 'Conferma' }));
      rerender(card({}, { onConfirm, confirming: true }));
      expect(cellLine()).toHaveTextContent('Da 5 a 8 alla conferma');
    });

    it('confirmed meanwhile (another device), the value is the written one, not the draft', () => {
      const { rerender } = renderCard();
      fireEvent.change(startCorrecting(), { target: { value: '30' } });

      rerender(card({ status: 'Accepted' }));

      expect(cellLine()).toHaveTextContent('Scritto 8 al posto di 5');
    });

    // The line stays where it is, so the buttons under it do not move while the host types.
    it.each(['', '2.5', '100001'])(
      'a correction that is not a valid number (%j) keeps the line, with no value after',
      value => {
        renderCard();

        fireEvent.change(startCorrecting(), { target: { value } });

        expect(cellLine()).toHaveTextContent('Da 5 a … alla conferma');
      }
    );
  });

  it('in English too', () => {
    const { unmount } = renderCard({}, EnglishIntl);
    expect(cellLine()).toHaveTextContent('From 5 to 8 on confirming');
    unmount();

    renderCard({ status: 'Accepted' }, EnglishIntl);
    expect(cellLine()).toHaveTextContent('Set to 8, replacing 5');
  });
});

/**
 * #4728, fetta 3c-2: the last score card written offers «Annulla», as the score sheet does for its last write
 * (decision of 2026-12-24: only the last one). Which card that is, and what the undo answered, the panel says;
 * the card shows it.
 */
describe('AssistantProposalCard — «Annulla» on the last card written (#4728)', () => {
  const undoButton = () =>
    document.querySelector<HTMLButtonElement>('[data-slot="assistant-proposal-undo"]');
  const undoneLine = () => document.querySelector('[data-slot="assistant-proposal-undone"]');

  it.each(['Accepted', 'Edited'])(
    'the last card written (%s) offers to undo it, and the tap asks for it',
    status => {
      const onUndo = vi.fn();
      render(card({ status }, { canUndo: true, onUndo }), { wrapper: ItalianIntl });

      expect(undoButton()).toHaveTextContent('Annulla');
      fireEvent.click(undoButton()!);

      expect(onUndo).toHaveBeenCalledTimes(1);
    }
  );

  it('a card written before the last one does not offer it', () => {
    renderCard({ status: 'Accepted' });

    expect(cellLine()).toHaveTextContent('Scritto 8 al posto di 5');
    expect(undoButton()).toBeNull();
  });

  it.each(['Pending', 'Applying', 'Rejected', 'Expired', 'Stale', 'Failed'])(
    'a card that wrote nothing (%s) never offers to undo, even if told so',
    status => {
      render(card({ status }, { canUndo: true }), { wrapper: ItalianIntl });

      expect(undoButton()).toBeNull();
    }
  );

  it('a card that passed the turn never offers to undo: it wrote no cell', () => {
    render(
      card(
        { kind: 'AdvanceTurn', status: 'Accepted', playerId: null, dimension: null, round: null },
        { canUndo: true }
      ),
      { wrapper: ItalianIntl }
    );

    expect(undoButton()).toBeNull();
  });

  it('while the undo is on its way, the button cannot be tapped again', () => {
    render(card({ status: 'Accepted' }, { canUndo: true, undoing: true }), {
      wrapper: ItalianIntl,
    });

    expect(undoButton()).toBeDisabled();
  });

  it('undone, it says the cell is back to the value before', () => {
    render(card({ status: 'Accepted' }, { undoOutcome: 'restored' }), { wrapper: ItalianIntl });

    expect(undoneLine()).toHaveTextContent('Annullato: tornato a 5');
    expect(undoButton()).toBeNull();
  });

  it('undone on a cell that was empty, it says the score is gone', () => {
    render(
      card(
        { status: 'Accepted', cellValueBefore: 0, cellWasEmpty: true, resultingValue: 3 },
        { undoOutcome: 'cleared' }
      ),
      { wrapper: ItalianIntl }
    );

    expect(undoneLine()).toHaveTextContent('Annullato: punteggio tolto');
  });

  it('not undone because the cell changed meanwhile, it says so', () => {
    render(card({ status: 'Accepted' }, { undoOutcome: 'changed' }), { wrapper: ItalianIntl });

    expect(screen.getByRole('alert')).toHaveTextContent(
      'Non annullato: nel frattempo il punteggio è cambiato'
    );
  });

  it('not undone for any other reason, it says to try again, and still offers it', () => {
    render(card({ status: 'Accepted' }, { undoOutcome: 'failed', canUndo: true }), {
      wrapper: ItalianIntl,
    });

    expect(screen.getByRole('alert')).toHaveTextContent('Non annullato, riprova');
    expect(undoButton()).toBeEnabled();
  });

  it('in English too', () => {
    const { unmount } = render(card({ status: 'Accepted' }, { canUndo: true }), {
      wrapper: EnglishIntl,
    });
    expect(undoButton()).toHaveTextContent('Undo');
    unmount();

    render(card({ status: 'Accepted' }, { undoOutcome: 'restored' }), { wrapper: EnglishIntl });
    expect(undoneLine()).toHaveTextContent('Undone: back to 5');
  });
});
