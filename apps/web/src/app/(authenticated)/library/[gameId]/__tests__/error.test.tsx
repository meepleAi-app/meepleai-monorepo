/**
 * @vitest-environment jsdom
 *
 * L'error boundary di `/library/[gameId]` (#5315, revisione di C3). È l'unico sotto `/library/[gameId]`: lo vedono
 * anche la chat (`/agent`), la KB, il librogame in partita, gli strumenti. Si accende quando una pagina si rompe mentre
 * si disegna, anche con il gioco letto bene: non può dire che la lettura del gioco è fallita.
 */

import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import LibraryGameDetailError from '../error';

vi.mock('@/lib/logger', () => ({ logger: { error: vi.fn() } }));

describe('/library/[gameId] — error boundary', () => {
  it('says the page stopped, not that the game did not load', () => {
    render(<LibraryGameDetailError error={new Error('boom')} reset={vi.fn()} />);

    expect(
      screen.getByRole('heading', { level: 1, name: 'Qualcosa non ha funzionato' })
    ).toBeInTheDocument();
    expect(screen.queryByText(/non si è caricato/)).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Torna alla libreria/ })).toHaveAttribute(
      'href',
      '/library'
    );
  });

  it('«Riprova» draws the page again', () => {
    const reset = vi.fn();
    render(<LibraryGameDetailError error={new Error('boom')} reset={reset} />);

    fireEvent.click(screen.getByRole('button', { name: 'Riprova' }));

    expect(reset).toHaveBeenCalledTimes(1);
  });
});
