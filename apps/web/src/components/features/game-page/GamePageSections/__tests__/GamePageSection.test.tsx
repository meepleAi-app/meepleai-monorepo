/**
 * #5409: l'azione piccola accanto al titolo di una sezione è un bersaglio da 44 px (WCAG 2.5.5), senza far crescere
 * la riga del titolo: i margini negativi riprendono l'altezza in più. La misura vera è nello spec
 * `e2e/flows/game-page-section-actions.spec.ts`; qui si fissa il contratto delle classi.
 */
import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { GamePageSection, SECTION_ACTION_CLASS } from '../GamePageSection';

describe('GamePageSection action (#5409)', () => {
  it('the action is at least 44 × 44 px, and the row does not grow', () => {
    render(
      <GamePageSection
        title="T"
        action={
          <a className={SECTION_ACTION_CLASS} href="#x">
            Gestisci
          </a>
        }
      >
        <p>scheda</p>
      </GamePageSection>
    );

    const link = screen.getByRole('link', { name: 'Gestisci' });
    expect(link).toHaveClass('min-h-11', 'min-w-11', 'inline-flex', 'items-center');
    // I margini negativi riprendono i 20 px in più: 12 sopra e 8 sotto, quanto il `gap-2` che separa la riga dalla
    // prima scheda. Simmetrici (10 + 10), il bersaglio coprirebbe la scheda per 2 px.
    expect(link).toHaveClass('-mt-3', '-mb-2');
    // In un `inline-flex` lo spazio fra l'etichetta e «›» cade: lo rimette il gap.
    expect(link).toHaveClass('gap-1');
    // Con i margini asimmetrici l'etichetta salirebbe di 2 px sul titolo: `pt-1` la rimette al centro della riga.
    expect(link).toHaveClass('pt-1');
    // L'azione si allinea a destra e regge un figlio flex.
    expect(link.parentElement).toHaveClass('ml-auto', 'flex');
  });

  it('a section without an action has no action container', () => {
    const { container } = render(
      <GamePageSection title="T">
        <p>scheda</p>
      </GamePageSection>
    );
    expect(container.querySelector('.ml-auto')).toBeNull();
    expect(screen.getByRole('region', { name: 'T' })).toBeInTheDocument();
  });
});
