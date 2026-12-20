/**
 * @vitest-environment jsdom
 *
 * ManualReferenceButton — il riferimento al manuale sotto una risposta (#5367, tappa 3 di #5297, compito C16). Mockup
 * approvato: admin-mockups/design_files/page-game-chat.html (state-01 «Regolamento (IT) · p. 9»; state-09 il
 * riferimento senza pagina, «carte-vento.pdf»).
 *
 * Il nome accessibile è il testo che si legge (K8): nessuna etichetta diversa da ciò che si vede.
 */

import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';

import { ManualReferenceButton, manualReferenceLabel } from '../ManualReferenceButton';

const PDF_A = '3f2b8c1e-5a4d-4e6f-8a9b-0c1d2e3f4a5b';

describe('ManualReferenceButton', () => {
  it('«Regolamento (IT) · p. 9» è anche il nome del pulsante', () => {
    render(
      <ManualReferenceButton
        reference={{ pdfId: PDF_A, page: 9 }}
        name="Regolamento (IT)"
        pressed={false}
        onOpen={vi.fn()}
      />
    );

    expect(manualReferenceLabel('Regolamento (IT)', 9)).toBe('Regolamento (IT) · p. 9');
    const button = screen.getByRole('button', { name: 'Regolamento (IT) · p. 9' });
    expect(button).toHaveTextContent('Regolamento (IT) · p. 9');
  });

  it('un id che non si risolve dice «Manuale»; senza pagina solo il nome', async () => {
    expect(manualReferenceLabel(null, 12)).toBe('Manuale · p. 12');
    expect(manualReferenceLabel('carte-vento.pdf', null)).toBe('carte-vento.pdf');
    expect(manualReferenceLabel(null, null)).toBe('Manuale');

    const onOpen = vi.fn();
    const { rerender } = render(
      <ManualReferenceButton
        reference={{ pdfId: PDF_A, page: 12 }}
        name={null}
        pressed={false}
        onOpen={onOpen}
      />
    );
    await userEvent.click(screen.getByRole('button', { name: 'Manuale · p. 12' }));
    // Il visore dice lo stesso nome del riferimento (D7).
    expect(onOpen).toHaveBeenCalledWith(
      { pdfId: PDF_A, page: 12, name: 'Manuale' },
      expect.any(HTMLButtonElement)
    );

    rerender(
      <ManualReferenceButton
        reference={{ pdfId: PDF_A, page: null }}
        name="carte-vento.pdf"
        pressed={false}
        onOpen={onOpen}
      />
    );
    const withoutPage = screen.getByRole('button', { name: 'carte-vento.pdf' });
    expect(withoutPage).not.toHaveTextContent('p.');
  });

  it('il tocco apre la pagina con l’id e la pagina del riferimento', async () => {
    const onOpen = vi.fn();
    render(
      <ManualReferenceButton
        reference={{ pdfId: PDF_A, page: 9 }}
        name="Regolamento (IT)"
        pressed={false}
        onOpen={onOpen}
      />
    );
    const button = screen.getByRole('button', { name: 'Regolamento (IT) · p. 9' });

    await userEvent.click(button);

    expect(onOpen).toHaveBeenCalledTimes(1);
    expect(onOpen).toHaveBeenCalledWith(
      { pdfId: PDF_A, page: 9, name: 'Regolamento (IT)' },
      button
    );
  });

  it('premuto finché la sua pagina è aperta', () => {
    const { rerender } = render(
      <ManualReferenceButton
        reference={{ pdfId: PDF_A, page: 9 }}
        name="Regolamento (IT)"
        pressed={false}
        onOpen={vi.fn()}
      />
    );
    const button = screen.getByRole('button', { name: 'Regolamento (IT) · p. 9' });
    expect(button).toHaveAttribute('aria-pressed', 'false');

    rerender(
      <ManualReferenceButton
        reference={{ pdfId: PDF_A, page: 9 }}
        name="Regolamento (IT)"
        pressed
        onOpen={vi.fn()}
      />
    );
    expect(button).toHaveAttribute('aria-pressed', 'true');
  });

  // Axe, tema scuro: `text-muted-foreground` su `bg-muted` (#333333) era 4,43:1 (#999999), sotto il 4,5:1 di WCAG 1.4.3
  // a 14 px; da #5396 è 5,01:1 (#a3a3a3). jsdom non calcola i contrasti, quindi si fissa la coppia: premuto, il fondo
  // è `bg-muted` e la pagina prende il colore del testo; a riposo il fondo è `bg-background` e la pagina resta
  // attenuata.
  it('premuto, la pagina non è attenuata sul fondo muted; a riposo sì', () => {
    const { rerender } = render(
      <ManualReferenceButton
        reference={{ pdfId: PDF_A, page: 9 }}
        name="Regolamento (IT)"
        pressed={false}
        onOpen={vi.fn()}
      />
    );
    const button = screen.getByRole('button', { name: 'Regolamento (IT) · p. 9' });
    const pageOf = (): HTMLElement => screen.getByText('· p. 9');
    expect(button).toHaveClass('bg-background');
    expect(pageOf()).toHaveClass('text-muted-foreground');

    rerender(
      <ManualReferenceButton
        reference={{ pdfId: PDF_A, page: 9 }}
        name="Regolamento (IT)"
        pressed
        onOpen={vi.fn()}
      />
    );
    expect(button).toHaveClass('bg-muted');
    expect(pageOf()).toHaveClass('text-foreground');
    expect(pageOf()).not.toHaveClass('text-muted-foreground');
  });
});
