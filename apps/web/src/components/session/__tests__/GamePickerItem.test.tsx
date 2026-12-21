/**
 * @vitest-environment jsdom
 */

/**
 * La riga di «Aggiungi partita»: un gioco la cui KB non è pronta non si può scegliere.
 *
 * Questa copertura stava in `e2e/session-flow-v2.1.spec.ts` (Scenario 2), che la provava
 * attraverso il vecchio picker della dashboard. La tappa 4 (#5464) ha tolto quel picker, ma
 * `GamePickerItem` è vivo — lo monta `GamePickerDialog`, aperto da «Aggiungi partita» nel
 * dettaglio di una serata — e nessun altro test lo esercita: `GamePickerDialog.*.test.tsx` lo
 * sostituiscono con un finto. Qui gira quello vero; si finge solo la lettura della prontezza.
 */

import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { TooltipProvider } from '@/components/ui/overlays/tooltip';
import type { KbReadinessDto } from '@/lib/api/session-flow/types';

import { GamePickerItem, type GamePickerGame } from '../GamePickerItem';

const mockUseKbReadinessQuery = vi.hoisted(() => vi.fn());
vi.mock('@/hooks/queries/useSessionFlow', () => ({
  useKbReadinessQuery: mockUseKbReadinessQuery,
}));

const GAME: GamePickerGame = {
  id: 'entry-catan',
  gameId: 'game-catan',
  gameTitle: 'Catan',
  gamePublisher: 'Kosmos',
  minPlayers: 3,
  maxPlayers: 4,
};

const TESTID = `game-picker-item-${GAME.gameId}`;

function readiness(overrides: Partial<KbReadinessDto>): { data: KbReadinessDto; isLoading: false } {
  return {
    isLoading: false,
    data: {
      isReady: true,
      state: 'Ready',
      readyPdfCount: 1,
      failedPdfCount: 0,
      warnings: [],
      ...overrides,
    },
  };
}

function renderItem(props: { isSelecting?: boolean; onSelect?: (gameId: string) => void } = {}) {
  const onSelect = props.onSelect ?? vi.fn();
  render(
    <TooltipProvider>
      <GamePickerItem game={GAME} onSelect={onSelect} isSelecting={props.isSelecting ?? false} />
    </TooltipProvider>
  );
  return { onSelect };
}

describe('GamePickerItem — il gioco con la KB non pronta non si sceglie', () => {
  beforeEach(() => {
    mockUseKbReadinessQuery.mockReset();
  });

  it('KB non pronta: la riga è disabilitata e il clic non sceglie il gioco', async () => {
    mockUseKbReadinessQuery.mockReturnValue(
      readiness({ isReady: false, state: 'Indexing', readyPdfCount: 0 })
    );
    const { onSelect } = renderItem();

    const row = screen.getByTestId(TESTID);
    expect(row).toBeDisabled();

    await userEvent.setup().click(row);
    expect(onSelect).not.toHaveBeenCalled();
  });

  it('KB pronta: la riga è abilitata e il clic passa l’id del gioco', async () => {
    mockUseKbReadinessQuery.mockReturnValue(readiness({ isReady: true }));
    const { onSelect } = renderItem();

    const row = screen.getByTestId(TESTID);
    expect(row).toBeEnabled();

    await userEvent.setup().click(row);
    expect(onSelect).toHaveBeenCalledTimes(1);
    expect(onSelect).toHaveBeenCalledWith(GAME.gameId);
  });

  it('KB pronta ma una scelta è già in corso: la riga resta disabilitata', async () => {
    mockUseKbReadinessQuery.mockReturnValue(readiness({ isReady: true }));
    const { onSelect } = renderItem({ isSelecting: true });

    const row = screen.getByTestId(TESTID);
    expect(row).toBeDisabled();

    await userEvent.setup().click(row);
    expect(onSelect).not.toHaveBeenCalled();
  });

  it('KB pronta con avvisi: si può ancora scegliere', async () => {
    mockUseKbReadinessQuery.mockReturnValue(
      readiness({ isReady: true, state: 'PartiallyReady', warnings: ['Un PDF non è leggibile'] })
    );
    const { onSelect } = renderItem();

    const row = screen.getByTestId(TESTID);
    expect(row).toBeEnabled();

    await userEvent.setup().click(row);
    expect(onSelect).toHaveBeenCalledWith(GAME.gameId);
  });

  it('KB non ancora letta: nessuna scelta, ma la riga non è marcata come disabilitata', async () => {
    mockUseKbReadinessQuery.mockReturnValue({ data: undefined, isLoading: true });
    const { onSelect } = renderItem();

    // Mentre la prontezza si carica la riga non si può scegliere (`isDisabled`), ma non
    // mostra ancora lo stato «disabilitato»: il clic non deve comunque partire.
    await userEvent.setup().click(screen.getByTestId(TESTID));
    expect(onSelect).not.toHaveBeenCalled();
  });
});
