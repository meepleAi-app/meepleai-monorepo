/**
 * @vitest-environment jsdom
 *
 * ToolsSection — «Strumenti» della pagina del gioco (#5315): per un gioco del catalogo la vista toolkit della partita in
 * corso (decisione 13 del piano), per un gioco privato la configurazione del suo toolkit. Mockup:
 * page-game-and-who-plays.html, state-01-default e state-04-private.
 */

import { render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import type { GamePlayActiveSessionDto } from '@/lib/api/schemas/live-sessions.schemas';

import { ToolsSection, type ToolsSectionProps } from '../ToolsSection';

const GAME_ID = '22222222-2222-4222-8222-222222222222';
const PRIVATE_ID = '33333333-3333-4333-8333-333333333333';
const SESSION_ID = '55555555-5555-4555-8555-555555555555';

const CATALOG: ToolsSectionProps['game'] = {
  kind: 'catalog',
  id: GAME_ID,
  links: { toolkitSetup: null },
};
const PRIVATE: ToolsSectionProps['game'] = {
  kind: 'private',
  id: PRIVATE_ID,
  links: { toolkitSetup: `/library/private/${PRIVATE_ID}/toolkit/configure` },
};

const ACTIVE: GamePlayActiveSessionDto = {
  id: SESSION_ID,
  status: 'InProgress',
  startedAt: '2026-12-12T18:00:00Z',
  playerCount: 3,
};

function section(): HTMLElement {
  return screen.getByRole('region', { name: 'Strumenti' });
}

describe('ToolsSection — gioco del catalogo', () => {
  it('con una partita in corso porta al suo segnapunti', () => {
    render(<ToolsSection game={CATALOG} active={{ status: 'ready', data: ACTIVE }} />);
    expect(
      within(section()).getByRole('link', { name: /Segnapunti della partita in corso/ })
    ).toHaveAttribute('href', `/library/${GAME_ID}/toolkit/${SESSION_ID}`);
  });

  // The subtitle is `muted-foreground`: on the dark `bg-muted` it was 4.43:1, under AA, until #5396 (5.01:1 now).
  // Hovered, the row turns to the page background, where it is 6.90:1 dark and 6.4:1 light.
  it('passandoci sopra il sottotitolo resta leggibile (AA) anche nel tema scuro', () => {
    render(<ToolsSection game={CATALOG} active={{ status: 'ready', data: ACTIVE }} />);
    const link = within(section()).getByRole('link', { name: /Segnapunti della partita in corso/ });
    expect(within(link).getByText('Punteggi e giocatori della partita')).toHaveClass(
      'text-muted-foreground'
    );
    expect(link).toHaveClass('hover:bg-background');
    expect(link).not.toHaveClass('hover:bg-muted');
  });

  it('senza partita in corso dice quando si usano, senza link', () => {
    render(<ToolsSection game={CATALOG} active={{ status: 'ready', data: null }} />);
    expect(
      within(section()).getByText(
        'Gli strumenti si usano durante una partita: iniziala con «Gioca adesso».'
      )
    ).toBeInTheDocument();
    expect(within(section()).queryByRole('link')).not.toBeInTheDocument();
  });

  it('mentre legge la partita in corso non dice che non c’è', () => {
    render(<ToolsSection game={CATALOG} active={{ status: 'loading' }} />);
    expect(section()).toHaveAttribute('aria-busy', 'true');
    expect(within(section()).queryByText(/si usano durante una partita/)).not.toBeInTheDocument();
  });

  it('se la lettura fallisce lo dice', () => {
    render(<ToolsSection game={CATALOG} active={{ status: 'error' }} />);
    expect(
      within(section()).getByText('Non è stato possibile leggere la partita in corso.')
    ).toBeInTheDocument();
  });
});

describe('ToolsSection — gioco privato', () => {
  it('porta alla configurazione del toolkit, con o senza partita in corso', () => {
    render(<ToolsSection game={PRIVATE} active={{ status: 'ready', data: ACTIVE }} />);
    expect(within(section()).getByRole('link', { name: /Configura il toolkit/ })).toHaveAttribute(
      'href',
      `/library/private/${PRIVATE_ID}/toolkit/configure`
    );
    expect(within(section()).getAllByRole('link')).toHaveLength(1);
  });

  it('non aspetta la lettura della partita in corso', () => {
    render(<ToolsSection game={PRIVATE} active={{ status: 'loading' }} />);
    expect(within(section()).getByRole('link', { name: /Configura il toolkit/ })).toBeVisible();
    expect(section()).not.toHaveAttribute('aria-busy');
  });
});
