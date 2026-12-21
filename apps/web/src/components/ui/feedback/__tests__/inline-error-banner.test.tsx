/**
 * @vitest-environment jsdom
 *
 * InlineErrorBanner — una lettura non riuscita, con «↻ Riprova» (#5367). Lo montano la chat del gioco, «Le tue
 * conversazioni» e `/chat/[threadId]`.
 */

import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';

import { InlineErrorBanner } from '../inline-error-banner';

describe('InlineErrorBanner', () => {
  it('la frase è un avviso, il ⚠️ è decorativo, e «Riprova» rilegge', async () => {
    const onRetry = vi.fn();
    render(
      <InlineErrorBanner message="Non riesco a caricare la conversazione." onRetry={onRetry} />
    );

    expect(screen.getByRole('alert')).toHaveTextContent('Non riesco a caricare la conversazione.');
    expect(screen.getByText('⚠️')).toHaveAttribute('aria-hidden', 'true');
    const retry = screen.getByRole('button', { name: 'Riprova' });
    expect(retry).toHaveTextContent('↻ Riprova');

    await userEvent.click(retry);
    expect(onRetry).toHaveBeenCalledTimes(1);
  });

  it('il posto nella pagina lo decide chi lo monta', () => {
    const { container } = render(
      <InlineErrorBanner message="Non riesco." onRetry={vi.fn()} className="mx-4 mt-4" />
    );

    expect(container.firstElementChild).toHaveClass('mx-4', 'mt-4', 'bg-muted');
  });
});
