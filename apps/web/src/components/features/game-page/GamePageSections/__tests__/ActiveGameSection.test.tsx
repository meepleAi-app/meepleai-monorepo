/**
 * @vitest-environment jsdom
 *
 * ActiveGameSection — «Partita in corso» della pagina del gioco (#5315): c'è solo se c'è una partita non completata, e
 * «Riprendi» porta alla sua pagina live. Mockup: page-game-and-who-plays.html, state-01-default.
 *
 * Il tempo «fa» è relativo all'orologio: lo fissa `vi.setSystemTime`, solo per `Date`. Nessuna data assoluta, quindi
 * nessun fuso in gioco.
 */

import { render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { GamePlayActiveSessionDto } from '@/lib/api/schemas/live-sessions.schemas';

import { ActiveGameSection } from '../ActiveGameSection';

const NOW = new Date('2026-12-12T18:25:00Z');
const SESSION_ID = '55555555-5555-4555-8555-555555555555';

function active(overrides: Partial<GamePlayActiveSessionDto> = {}): GamePlayActiveSessionDto {
  return {
    id: SESSION_ID,
    status: 'InProgress',
    startedAt: '2026-12-12T18:00:00Z',
    playerCount: 3,
    ...overrides,
  };
}

function section(): HTMLElement {
  return screen.getByRole('region', { name: 'Partita in corso' });
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
});

afterEach(() => {
  vi.useRealTimers();
});

describe('ActiveGameSection', () => {
  it('dice da quanto è iniziata e quanti sono al tavolo', () => {
    render(<ActiveGameSection active={active()} />);
    expect(within(section()).getByText('Iniziata 25 minuti fa · 3 giocatori')).toBeInTheDocument();
  });

  it('«Riprendi» porta alla pagina live della partita', () => {
    render(<ActiveGameSection active={active()} />);
    expect(within(section()).getByRole('link', { name: /Riprendi/ })).toHaveAttribute(
      'href',
      `/sessions/${SESSION_ID}/live`
    );
  });

  it('una partita in pausa lo dice, un giocatore solo al singolare', () => {
    render(<ActiveGameSection active={active({ status: 'Paused', playerCount: 1 })} />);
    expect(within(section()).getByText('In pausa · 1 giocatore')).toBeInTheDocument();
  });

  it('una partita creata e non ancora avviata non ha un’ora d’inizio', () => {
    render(<ActiveGameSection active={active({ status: 'Created', startedAt: null })} />);
    expect(within(section()).getByText('Non ancora iniziata · 3 giocatori')).toBeInTheDocument();
  });

  it('senza una partita in corso la sezione non c’è', () => {
    const { container } = render(<ActiveGameSection active={null} />);
    expect(screen.queryByRole('region', { name: 'Partita in corso' })).not.toBeInTheDocument();
    expect(container).toBeEmptyDOMElement();
  });

  it('mentre la lettura non è arrivata la sezione non c’è', () => {
    const { container } = render(<ActiveGameSection active={undefined} />);
    expect(container).toBeEmptyDOMElement();
  });
});
