/**
 * AssistantProposalCard — what a score card says about the cell it writes (#4728).
 *
 * `RecordScore` replaces the cell (player, dimension, round): the card is where the host sees what it was and what it
 * becomes, before and after confirming. The value is the cell's, not the player's total: a card that said «Totale» for
 * the value of one round sent the host to check the wrong number.
 */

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

function card(overrides: Partial<AssistantProposalDto> = {}) {
  return (
    <AssistantProposalCard
      proposal={proposal(overrides)}
      confirmBlocked={false}
      confirming={false}
      rejecting={false}
      errorCode={null}
      onConfirm={vi.fn()}
      onReject={vi.fn()}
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

    expect(screen.queryByText(/totale/i)).toBeNull();
  });

  it('while the confirmation is applied it still says what is about to change', () => {
    renderCard({ status: 'Applying' });

    expect(cellLine()).toHaveTextContent('Da 5 a 8 alla conferma');
  });

  it('once confirmed, it says what the cell was and what it is', () => {
    renderCard({ status: 'Accepted' });

    expect(cellLine()).toHaveTextContent('Era 5, ora 8');
  });

  it('confirmed with a correction, the value is the corrected one', () => {
    renderCard({ status: 'Edited', confirmedPoints: 4, resultingValue: 9 });

    expect(cellLine()).toHaveTextContent('Era 5, ora 9');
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

    it('confirmed meanwhile (another device), the value is the written one, not the draft', () => {
      const { rerender } = renderCard();
      fireEvent.change(startCorrecting(), { target: { value: '30' } });

      rerender(card({ status: 'Accepted' }));

      expect(cellLine()).toHaveTextContent('Era 5, ora 8');
    });

    it('a correction that is not a whole number shows no value', () => {
      renderCard();
      const input = startCorrecting();

      fireEvent.change(input, { target: { value: '' } });

      expect(cellLine()).toBeNull();
    });
  });

  it('in English too', () => {
    const { unmount } = renderCard({}, EnglishIntl);
    expect(cellLine()).toHaveTextContent('From 5 to 8 on confirming');
    unmount();

    renderCard({ status: 'Accepted' }, EnglishIntl);
    expect(cellLine()).toHaveTextContent('Was 5, now 8');
  });
});
