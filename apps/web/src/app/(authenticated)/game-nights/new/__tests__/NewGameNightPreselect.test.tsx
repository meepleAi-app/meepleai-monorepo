/**
 * #5315 (tappa 2 di #5297, decisione 8 del piano) — il wizard delle serate aperto con `?gameId`.
 *
 * «Programma per un altro giorno» del foglio «Chi gioca?» porta a `/game-nights/new?gameId=<id>`. Quando la libreria
 * dice che il gioco è fra quelli che il wizard offre (`usePreselectedGame`, che ha i suoi test), il gioco è scelto.
 * Una bozza ripresa resta com'è, con il gioco in più; un gioco che non è offerto non sceglie niente.
 *
 * Il wizard e gli hook di contorno sono sostituiti: qui si prova la pagina, non il wizard.
 */

import { fireEvent, render, screen } from '@testing-library/react';
import type { ReactNode } from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { initialWizardState } from '@/lib/game-nights/wizard-reducer';
import type { PersistedDraft, WizardAction, WizardState } from '@/lib/game-nights/wizard-types';

import { NewGameNightContent } from '../_content';

const h = vi.hoisted(() => ({
  router: { push: vi.fn(), replace: vi.fn() },
  params: new URLSearchParams(),
  preselected: null as string | null,
  usePreselectedGame: vi.fn(),
  initialDraft: null as unknown,
}));

vi.mock('next/navigation', () => ({
  useRouter: () => h.router,
  useSearchParams: () => h.params,
}));
vi.mock('@/hooks/useTranslation', () => ({ useTranslation: () => ({ t: (k: string) => k }) }));
vi.mock('@/hooks/useToast', () => ({ useToast: () => ({ toast: vi.fn() }) }));
vi.mock('@/hooks/queries/useCurrentUser', () => ({
  useCurrentUser: () => ({ data: { id: 'organizer-1', displayName: 'Organizzatore' } }),
}));
vi.mock('@/hooks/queries/useGameNights', () => ({
  useCreateGameNight: () => ({ mutateAsync: vi.fn(), isPending: false }),
}));
vi.mock('@/lib/game-nights/hooks/useGameNightDraftPersist', () => ({
  useGameNightDraftPersist: () => ({
    initialDraft: h.initialDraft,
    isPending: false,
    clear: vi.fn(),
  }),
}));
vi.mock('@/lib/game-nights/hooks/usePlayerSearch', () => ({
  usePlayerSearch: () => ({ data: [], isFetching: false }),
}));
vi.mock('@/lib/game-nights/hooks/useRegularsForUser', () => ({
  useRegularsForUser: () => ({ data: [] }),
}));
vi.mock('@/lib/game-nights/hooks/useGameNightConflictCheck', () => ({
  useGameNightConflictCheck: () => ({ data: undefined, isFetching: false }),
}));
vi.mock('../_lib/useGameNightCandidates', () => ({
  useGameNightCandidates: () => ({ games: [] }),
}));
vi.mock('../_lib/usePreselectedGame', () => ({
  usePreselectedGame: (gameId: string | null) => {
    h.usePreselectedGame(gameId);
    return h.preselected;
  },
}));
vi.mock('@/components/layout/PageContainer', () => ({
  HubPageContainer: ({ children }: { children: ReactNode }) => <div>{children}</div>,
}));
vi.mock('@/components/features/game-night-create', () => ({
  GameNightCreateWizard: ({
    state,
    dispatch,
  }: {
    state: WizardState;
    dispatch: (action: WizardAction) => void;
  }) => (
    <>
      <output data-testid="wizard-games">
        {JSON.stringify({
          selected: state.games.selected,
          decideAtGroup: state.games.decideAtGroup,
        })}
      </output>
      {/* The tap on a game of step 4. */}
      <button type="button" onClick={() => dispatch({ type: 'toggleGame', gameId: 'g1' })}>
        g1
      </button>
    </>
  ),
}));

function chosenGames(): { selected: string[]; decideAtGroup: boolean } {
  return JSON.parse(screen.getByTestId('wizard-games').textContent ?? '{}');
}

function draftWith(games: WizardState['games']): PersistedDraft {
  const { draft: _draft, ...rest } = initialWizardState;
  return { ...rest, step: 2, games, schemaVersion: 1 };
}

describe('NewGameNightContent — ?gameId (#5315)', () => {
  beforeEach(() => {
    h.params = new URLSearchParams();
    h.preselected = null;
    h.initialDraft = null;
    h.usePreselectedGame.mockReset();
    h.router.replace.mockReset();
  });

  it('asks whether the game of ?gameId is offered', () => {
    h.params = new URLSearchParams('gameId=g1');
    render(<NewGameNightContent />);

    expect(h.usePreselectedGame).toHaveBeenCalledWith('g1');
  });

  it('a game the wizard offers is chosen', () => {
    h.params = new URLSearchParams('gameId=g1');
    h.preselected = 'g1';
    render(<NewGameNightContent />);

    expect(chosenGames()).toEqual({ selected: ['g1'], decideAtGroup: false });
  });

  it('a game the wizard does not offer chooses nothing', () => {
    h.params = new URLSearchParams('gameId=g9');
    render(<NewGameNightContent />);

    expect(chosenGames().selected).toEqual([]);
  });

  it('a game known only later is chosen when it is known', () => {
    h.params = new URLSearchParams('gameId=g1');
    const { rerender } = render(<NewGameNightContent />);
    expect(chosenGames().selected).toEqual([]);

    h.preselected = 'g1';
    rerender(<NewGameNightContent />);

    expect(chosenGames().selected).toEqual(['g1']);
  });

  it('a draft taken up keeps its games, and the game is added after them', () => {
    h.params = new URLSearchParams('gameId=g1');
    h.preselected = 'g1';
    h.initialDraft = draftWith({ decideAtGroup: false, selected: ['g2'] });
    render(<NewGameNightContent />);

    expect(chosenGames().selected).toEqual(['g2', 'g1']);
  });

  it('a draft that had the game already keeps it chosen, once', () => {
    h.params = new URLSearchParams('gameId=g1');
    h.preselected = 'g1';
    h.initialDraft = draftWith({ decideAtGroup: false, selected: ['g1', 'g2'] });
    render(<NewGameNightContent />);

    expect(chosenGames().selected).toEqual(['g1', 'g2']);
  });

  it('chooses the game once: a game the user takes away stays away', () => {
    h.params = new URLSearchParams('gameId=g1');
    h.preselected = 'g1';
    const { rerender } = render(<NewGameNightContent />);
    expect(chosenGames().selected).toEqual(['g1']);

    fireEvent.click(screen.getByRole('button', { name: 'g1' }));
    expect(chosenGames().selected).toEqual([]);

    // Another answer about the same game (a reading done again) does not choose it again.
    h.preselected = null;
    rerender(<NewGameNightContent />);
    h.preselected = 'g1';
    rerender(<NewGameNightContent />);

    expect(chosenGames().selected).toEqual([]);
  });

  it('once chosen, the game leaves the address: a reload does not choose it again over the draft', () => {
    h.params = new URLSearchParams('gameId=g1');
    h.preselected = 'g1';
    render(<NewGameNightContent />);

    expect(chosenGames().selected).toEqual(['g1']);
    expect(h.router.replace).toHaveBeenLastCalledWith('?step=1', { scroll: false });
  });

  it('a game known only later leaves the address when it is chosen', () => {
    h.params = new URLSearchParams('gameId=g1');
    const { rerender } = render(<NewGameNightContent />);
    expect(h.router.replace).toHaveBeenLastCalledWith('?gameId=g1&step=1', { scroll: false });

    // Where `router.replace` took the address: nothing more to write.
    h.params = new URLSearchParams('gameId=g1&step=1');
    rerender(<NewGameNightContent />);
    expect(h.router.replace).toHaveBeenCalledTimes(1);

    // Then the library answers, and nothing else changes: the address is the same one.
    h.preselected = 'g1';
    rerender(<NewGameNightContent />);

    expect(chosenGames().selected).toEqual(['g1']);
    expect(h.router.replace).toHaveBeenLastCalledWith('?step=1', { scroll: false });
  });

  it('a game the wizard does not offer stays in the address: nothing was chosen', () => {
    h.params = new URLSearchParams('gameId=g9');
    render(<NewGameNightContent />);

    expect(h.router.replace).toHaveBeenLastCalledWith('?gameId=g9&step=1', { scroll: false });
  });

  it('without ?gameId nothing is chosen', () => {
    render(<NewGameNightContent />);

    expect(h.usePreselectedGame).toHaveBeenCalledWith(null);
    expect(chosenGames().selected).toEqual([]);
  });
});
