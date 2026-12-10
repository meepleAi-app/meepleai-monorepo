import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { GameBand } from '../GameBand';

const ALLOWED_COVER = 'https://covers.meepleai.app/wingspan/card.webp';

function renderBand(overrides: Partial<Parameters<typeof GameBand>[0]> = {}) {
  const onPlay = vi.fn();
  const onAsk = vi.fn();
  render(
    <GameBand
      tint="Bosco"
      title="Wingspan"
      meta="1–5 giocatori · 40–70 min"
      coverUrl={ALLOWED_COVER}
      rulesReady
      onPlay={onPlay}
      onAsk={onAsk}
      {...overrides}
    />
  );
  return { onPlay, onAsk };
}

describe('GameBand (#5305)', () => {
  it('sta nella tinta del gioco', () => {
    renderBand({ tint: 'Sabbia' });
    expect(screen.getByRole('banner', { name: 'Wingspan' })).toHaveAttribute('data-tint', 'Sabbia');
  });

  it('mostra titolo, dati e la copertina dal nostro storage', () => {
    renderBand();
    expect(screen.getByRole('heading', { level: 1, name: 'Wingspan' })).toBeInTheDocument();
    expect(screen.getByText('1–5 giocatori · 40–70 min')).toBeInTheDocument();
    expect(screen.getByRole('img', { name: 'Wingspan' })).toHaveAttribute('src', ALLOWED_COVER);
  });

  it('senza copertina mostra il segnaposto e nessuna immagine', () => {
    renderBand({ coverUrl: null });
    expect(screen.queryByRole('img', { name: 'Wingspan' })).not.toBeInTheDocument();
    expect(screen.getByTestId('game-band-cover-placeholder')).toHaveAttribute(
      'aria-hidden',
      'true'
    );
  });

  it('dice se le regole sono pronte', () => {
    renderBand({ rulesReady: true });
    expect(screen.getByText('Regole pronte')).toBeInTheDocument();
  });

  it('dice se le regole mancano', () => {
    renderBand({ rulesReady: false });
    expect(screen.getByText('Regole da caricare')).toBeInTheDocument();
    expect(screen.queryByText('Regole pronte')).not.toBeInTheDocument();
  });

  it('i due pulsanti grandi chiamano le loro azioni', () => {
    const { onPlay, onAsk } = renderBand();
    fireEvent.click(screen.getByRole('button', { name: /gioca adesso/i }));
    expect(onPlay).toHaveBeenCalledOnce();
    expect(onAsk).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: /chiedi alle regole/i }));
    expect(onAsk).toHaveBeenCalledOnce();
  });

  it('il primario è il pulsante della tinta, il secondo quello bianco', () => {
    renderBand();
    expect(screen.getByRole('button', { name: /gioca adesso/i })).toHaveClass('bg-tint-cta');
    expect(screen.getByRole('button', { name: /chiedi alle regole/i })).toHaveClass('bg-tint-alt');
  });

  it('non mostra una copertina da un host BGG', () => {
    renderBand({ coverUrl: 'https://cf.geekdo-images.com/abc/pic1.jpg' });
    const img = screen.queryByRole('img', { name: 'Wingspan' });
    expect(img?.getAttribute('src') ?? '').not.toContain('geekdo');
  });
});
