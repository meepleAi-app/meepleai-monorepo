/**
 * @vitest-environment jsdom
 */

import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { GameCreationStep } from '../GameCreationStep';

// The action row was [← Indietro] [Salta PDF →] [Crea e Continua →]. On a 390px phone it measured 512px, and the page's
// main column clips sideways overflow, so the primary button ("Crea e Continua →") sat mostly off screen with no way
// to reach it. The measurement was taken in a browser (jsdom has no layout); what is pinned here is the class contract
// that lets the row wrap instead. «Salta PDF →» left the row in #5436; the wrap stays, for narrower phones and
// longer labels.

vi.mock('@/components/layout', () => ({ toast: { error: vi.fn(), success: vi.fn() } }));
vi.mock('@/components/loading', () => ({ Spinner: () => <span data-testid="spinner" /> }));
vi.mock('@/lib/api', () => ({ api: {} }));

function renderStep() {
  return render(<GameCreationStep onComplete={vi.fn()} onBack={vi.fn()} />);
}

describe('GameCreationStep — action row at phone width', () => {
  it('lets the row and the button group wrap so the primary button stays on screen', () => {
    renderStep();
    const primary = screen.getByRole('button', { name: /Crea e Continua/ });
    const group = primary.parentElement as HTMLElement;
    const row = group.parentElement as HTMLElement;

    expect(group).toHaveClass('flex', 'flex-wrap');
    expect(row).toHaveClass('flex', 'flex-wrap', 'justify-between');
    // Both the back button and the group live in that row.
    expect(row).toContainElement(screen.getByRole('button', { name: /Indietro/ }));
  });

  it('has no «Salta PDF →» (#5436): it closed the wizard without creating the game', () => {
    renderStep();
    expect(screen.queryByRole('button', { name: /Salta PDF/ })).not.toBeInTheDocument();
    expect(screen.getAllByRole('button').map(b => b.textContent)).toEqual([
      '← Indietro',
      'Crea e Continua →',
    ]);
  });
});
