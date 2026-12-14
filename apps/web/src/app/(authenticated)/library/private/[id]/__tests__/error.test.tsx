/**
 * @vitest-environment jsdom
 *
 * L'error boundary di `/library/private/[id]` (#5315, revisione di C4). Senza, una pagina del gioco privato che si
 * rompe mentre si disegna cadeva su quello della libreria: un `<h2>` «Errore libreria giochi», con i colori chiari anche
 * nel tema scuro. Come per `/library/[gameId]`: dice che la pagina si è fermata, non che il gioco non si è caricato.
 */

import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import PrivateGameError from '../error';

vi.mock('@/lib/logger', () => ({ logger: { error: vi.fn() } }));

describe('/library/private/[id] — error boundary', () => {
  it('says the page stopped, in the h1 of the page, with the way back to the private games', () => {
    render(<PrivateGameError error={new Error('boom')} reset={vi.fn()} />);

    expect(
      screen.getByRole('heading', { level: 1, name: 'Qualcosa non ha funzionato' })
    ).toBeInTheDocument();
    expect(screen.queryByText(/non si è caricato/)).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Torna ai giochi privati/ })).toHaveAttribute(
      'href',
      '/library/private'
    );
  });

  it('«Riprova» draws the page again', () => {
    const reset = vi.fn();
    render(<PrivateGameError error={new Error('boom')} reset={reset} />);

    fireEvent.click(screen.getByRole('button', { name: 'Riprova' }));

    expect(reset).toHaveBeenCalledTimes(1);
  });

  it('logs what broke', async () => {
    const { logger } = await import('@/lib/logger');
    const error = new Error('boom');
    render(<PrivateGameError error={error} reset={vi.fn()} />);

    expect(logger.error).toHaveBeenCalledWith('Private game page error:', error);
  });
});
