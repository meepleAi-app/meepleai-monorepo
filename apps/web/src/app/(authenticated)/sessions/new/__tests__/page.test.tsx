/**
 * /sessions/new — #5300: la pagina usa `?gameId`, su desktop e su mobile.
 *
 * Su desktop il wizard non riceveva niente, e il gioco scelto nella pagina del gioco si perdeva.
 * Su mobile, con `?gameId` senza `gameName` (il link di `GameDetailView`), il wizard saltava la
 * scelta del gioco e poi non creava niente. Qui si fissa il contratto della pagina: cosa passa ai
 * due wizard. Cosa ne fanno i wizard lo fissano i loro test.
 */
import { render, screen } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

const state = vi.hoisted(() => ({
  params: new URLSearchParams(),
  isDesktop: true,
}));

const useLibraryGameDetail = vi.hoisted(() => vi.fn());

vi.mock('next/navigation', () => ({
  useSearchParams: () => state.params,
  useRouter: () => ({ push: vi.fn(), back: vi.fn() }),
}));

vi.mock('@/hooks/useMediaQuery', () => ({ useMediaQuery: () => state.isDesktop }));

vi.mock('@/hooks/queries/useLibrary', () => ({ useLibraryGameDetail }));

type Prefill = { prefilledGameId?: string; prefilledGameName?: string };

// I finti fanno come i veri: leggono il gioco solo al montaggio (`data-mounted-game-id`).
vi.mock('@/components/session/SessionCreationWizard', async () => {
  const { useState } = await import('react');
  return {
    SessionCreationWizard: (p: Prefill) => {
      const [mountedGameId] = useState(p.prefilledGameId ?? '');
      return (
        <div
          data-testid="desktop-wizard"
          data-game-id={p.prefilledGameId ?? ''}
          data-game-name={p.prefilledGameName ?? ''}
          data-mounted-game-id={mountedGameId}
        />
      );
    },
  };
});

vi.mock('../session-wizard-mobile', async () => {
  const { useState } = await import('react');
  return {
    SessionWizardMobile: (p: Prefill) => {
      const [mountedGameId] = useState(p.prefilledGameId ?? '');
      return (
        <div
          data-testid="mobile-wizard"
          data-game-id={p.prefilledGameId ?? ''}
          data-game-name={p.prefilledGameName ?? ''}
          data-mounted-game-id={mountedGameId}
        />
      );
    },
  };
});

vi.mock('@/components/game-night/GameNightWizard', () => ({ GameNightWizard: () => null }));

import NewSessionPage from '../page';

function lookup(result: {
  data?: { gameTitle: string } | null;
  isLoading?: boolean;
  isError?: boolean;
}) {
  useLibraryGameDetail.mockReturnValue({
    data: result.data,
    isLoading: result.isLoading ?? false,
    isError: result.isError ?? false,
  });
}

describe('/sessions/new — il gioco di ?gameId (#5300)', () => {
  beforeEach(() => {
    useLibraryGameDetail.mockReset();
    lookup({ data: undefined });
    state.params = new URLSearchParams();
    state.isDesktop = true;
  });

  it('desktop, con id e nome: il wizard parte da quel gioco, senza chiedere il titolo al server', () => {
    state.params = new URLSearchParams('gameId=g1&gameName=Catan');
    render(<NewSessionPage />);
    const wizard = screen.getByTestId('desktop-wizard');
    expect(wizard).toHaveAttribute('data-game-id', 'g1');
    expect(wizard).toHaveAttribute('data-game-name', 'Catan');
    expect(useLibraryGameDetail).toHaveBeenCalled();
    for (const [, enabled] of useLibraryGameDetail.mock.calls) expect(enabled).toBe(false);
  });

  it('desktop, con il solo id: il titolo arriva dal server', () => {
    state.params = new URLSearchParams('gameId=g1');
    lookup({ data: { gameTitle: 'Catan' } });
    render(<NewSessionPage />);
    expect(useLibraryGameDetail).toHaveBeenCalledWith('g1', true);
    const wizard = screen.getByTestId('desktop-wizard');
    expect(wizard).toHaveAttribute('data-game-id', 'g1');
    expect(wizard).toHaveAttribute('data-game-name', 'Catan');
  });

  it('mentre il titolo arriva, dice che sta caricando e non monta il wizard', () => {
    state.params = new URLSearchParams('gameId=g1');
    lookup({ isLoading: true });
    render(<NewSessionPage />);
    expect(screen.getByRole('status')).toHaveTextContent('Caricamento del gioco…');
    expect(screen.queryByTestId('desktop-wizard')).not.toBeInTheDocument();
  });

  it('un id che il server non risolve: il wizard parte dalla scelta del gioco', () => {
    state.params = new URLSearchParams('gameId=sconosciuto');
    lookup({ data: null, isError: true });
    render(<NewSessionPage />);
    const wizard = screen.getByTestId('desktop-wizard');
    expect(wizard).toHaveAttribute('data-game-id', '');
    expect(wizard).toHaveAttribute('data-game-name', '');
  });

  it('mobile, con il solo id: il wizard mobile riceve anche il nome', () => {
    state.isDesktop = false;
    state.params = new URLSearchParams('gameId=g1');
    lookup({ data: { gameTitle: 'Catan' } });
    render(<NewSessionPage />);
    const wizard = screen.getByTestId('mobile-wizard');
    expect(wizard).toHaveAttribute('data-game-id', 'g1');
    expect(wizard).toHaveAttribute('data-game-name', 'Catan');
  });

  it('mobile, con il solo nome: passa il nome, come prima', () => {
    state.isDesktop = false;
    state.params = new URLSearchParams('gameName=Catan');
    render(<NewSessionPage />);
    const wizard = screen.getByTestId('mobile-wizard');
    expect(wizard).toHaveAttribute('data-game-id', '');
    expect(wizard).toHaveAttribute('data-game-name', 'Catan');
  });

  it('un nome fatto di spazi vale come nessun nome: il titolo arriva dal server', () => {
    state.params = new URLSearchParams('gameId=g1&gameName=%20%20');
    lookup({ data: { gameTitle: 'Catan' } });
    render(<NewSessionPage />);
    expect(useLibraryGameDetail).toHaveBeenCalledWith('g1', true);
    expect(screen.getByTestId('desktop-wizard')).toHaveAttribute('data-game-name', 'Catan');
  });

  it.each([
    ['desktop', true],
    ['mobile', false],
  ])('%s: un altro gioco nell’indirizzo è un wizard nuovo', (kind, isDesktop) => {
    state.isDesktop = isDesktop;
    state.params = new URLSearchParams('gameId=g1&gameName=Catan');
    const { rerender } = render(<NewSessionPage />);
    state.params = new URLSearchParams('gameId=g2&gameName=Carcassonne');
    rerender(<NewSessionPage />);
    expect(screen.getByTestId(`${kind}-wizard`)).toHaveAttribute('data-mounted-game-id', 'g2');
  });

  it('senza parametri: nessuna richiesta e nessun gioco scelto', () => {
    render(<NewSessionPage />);
    for (const [, enabled] of useLibraryGameDetail.mock.calls) expect(enabled).toBe(false);
    const wizard = screen.getByTestId('desktop-wizard');
    expect(wizard).toHaveAttribute('data-game-id', '');
    expect(wizard).toHaveAttribute('data-game-name', '');
  });
});
