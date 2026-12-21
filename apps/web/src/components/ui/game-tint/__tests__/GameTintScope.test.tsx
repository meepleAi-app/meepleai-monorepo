import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { GameTintScope } from '../GameTintScope';

describe('GameTintScope (#5305)', () => {
  it('mette il nome della tinta in data-tint, dove il CSS lo legge', () => {
    render(
      <GameTintScope tint="Bosco" data-testid="scope">
        x
      </GameTintScope>
    );
    expect(screen.getByTestId('scope')).toHaveAttribute('data-tint', 'Bosco');
  });

  it('senza tinta usa la tinta della casa', () => {
    render(
      <GameTintScope tint={undefined} data-testid="scope">
        x
      </GameTintScope>
    );
    expect(screen.getByTestId('scope')).toHaveAttribute('data-tint', 'Terracotta');
  });

  it('rende l’elemento richiesto, con le sue classi', () => {
    render(
      <GameTintScope tint="Notte" as="section" className="px-4" data-testid="scope">
        x
      </GameTintScope>
    );
    const scope = screen.getByTestId('scope');
    expect(scope.tagName).toBe('SECTION');
    expect(scope).toHaveClass('px-4');
  });
});
