import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { GAME_RULES_STATUSES, type GameRulesStatus } from '@/lib/games/game-rules-status';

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
      rules="ready"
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

  describe('lo stato delle regole (#5315)', () => {
    const LABELS: Record<GameRulesStatus, string> = {
      ready: 'Regole pronte',
      processing: 'Regole in preparazione',
      missing: 'Regole da caricare',
      locked: 'Regole: dichiara di avere il gioco',
    };

    it.each(GAME_RULES_STATUSES)('%s: la pastiglia dice il suo stato e solo quello', rules => {
      renderBand({ rules });
      expect(screen.getByText(LABELS[rules])).toBeInTheDocument();
      for (const other of GAME_RULES_STATUSES.filter(s => s !== rules)) {
        expect(screen.queryByText(LABELS[other])).not.toBeInTheDocument();
      }
    });

    it('ready: il pallino è pieno, nel verde del successo', () => {
      renderBand({ rules: 'ready' });
      const dot = screen.getByTestId('game-band-rules-dot');
      expect(dot).toHaveClass('bg-[hsl(var(--c-success))]');
      expect(dot).not.toHaveClass('border-current');
    });

    it('processing: il pallino è un cerchio tratteggiato nel colore del testo', () => {
      renderBand({ rules: 'processing' });
      const dot = screen.getByTestId('game-band-rules-dot');
      expect(dot).toHaveClass('border-current', 'border-dashed');
      expect(dot).not.toHaveClass('bg-[hsl(var(--c-success))]');
    });

    it.each(['missing', 'locked'] as const)(
      '%s: il pallino è un cerchio vuoto, pieno di bordo, nel colore del testo',
      rules => {
        renderBand({ rules });
        const dot = screen.getByTestId('game-band-rules-dot');
        expect(dot).toHaveClass('border-current');
        expect(dot).not.toHaveClass('border-dashed');
        expect(dot).not.toHaveClass('bg-[hsl(var(--c-success))]');
      }
    );

    it.each(GAME_RULES_STATUSES)(
      '%s: il pallino è solo un segno, lo stato lo dice il testo',
      rules => {
        renderBand({ rules });
        expect(screen.getByTestId('game-band-rules-dot')).toHaveAttribute('aria-hidden', 'true');
      }
    );

    it.each(GAME_RULES_STATUSES)('%s: «Chiedi alle regole» resta premibile', rules => {
      const { onAsk } = renderBand({ rules });
      const ask = screen.getByRole('button', { name: /chiedi alle regole/i });
      expect(ask).toBeEnabled();
      fireEvent.click(ask);
      expect(onAsk).toHaveBeenCalledOnce();
    });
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
