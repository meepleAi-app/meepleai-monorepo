import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { PAGE_RULES_STATUSES, type PageRulesStatus } from '@/lib/games/game-rules-status';

import { GameBand } from '../GameBand';

const ALLOWED_COVER = 'https://covers.meepleai.app/wingspan/card.webp';

/** Le utility `text-*` che non sono un colore: dimensioni e allineamento. */
const TEXT_NOT_COLOUR =
  /^text-(?:xs|sm|base|lg|[2-9]?xl|\[\d[^\]]*\]|left|center|right|start|end|justify)$/;

/** Le classi di un elemento che danno un colore al testo, varianti comprese (`lg:text-…`, `dark:text-…`). */
function textColourClasses(el: Element): string[] {
  return [...el.classList].filter(c => {
    const utility = c.split(':').pop() ?? c;
    return utility.startsWith('text-') && !TEXT_NOT_COLOUR.test(utility);
  });
}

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
    const LABELS: Record<PageRulesStatus, string> = {
      ready: 'Regole pronte',
      processing: 'Regole in preparazione',
      missing: 'Regole da caricare',
      locked: 'Regole: dichiara di avere il gioco',
      // A game in the wishlist: the rules belong to whoever has it, and the page cannot take a declaration.
      'owners-only': 'Regole: solo per chi ha il gioco',
    };

    it.each(PAGE_RULES_STATUSES)('%s: la pastiglia dice il suo stato e solo quello', rules => {
      renderBand({ rules });
      expect(screen.getByText(LABELS[rules])).toBeInTheDocument();
      for (const other of PAGE_RULES_STATUSES.filter(s => s !== rules)) {
        expect(screen.queryByText(LABELS[other])).not.toBeInTheDocument();
      }
    });

    // Le dimensioni e lo spessore del bordo si asseriscono: il preflight di Tailwind 4 mette `border: 0 solid` su ogni
    // elemento, quindi senza `border-[1.5px]` il cerchio non si vede, e senza `h-2 w-2` il pallino misura 0×0.
    it('ready: il pallino è pieno, nel verde del successo', () => {
      renderBand({ rules: 'ready' });
      const dot = screen.getByTestId('game-band-rules-dot');
      expect(dot).toHaveClass('h-2', 'w-2', 'rounded-full', 'bg-[hsl(var(--c-success))]');
      expect(dot).not.toHaveClass('border-current');
    });

    it('processing: il pallino è un cerchio tratteggiato nel colore del testo', () => {
      renderBand({ rules: 'processing' });
      const dot = screen.getByTestId('game-band-rules-dot');
      expect(dot).toHaveClass('h-2', 'w-2', 'border-[1.5px]', 'border-current', 'border-dashed');
      expect(dot).not.toHaveClass('bg-[hsl(var(--c-success))]');
    });

    it.each(['missing', 'locked', 'owners-only'] as const)(
      '%s: il pallino è un cerchio vuoto, pieno di bordo, nel colore del testo',
      rules => {
        renderBand({ rules });
        const dot = screen.getByTestId('game-band-rules-dot');
        expect(dot).toHaveClass('h-2', 'w-2', 'border-[1.5px]', 'border-current');
        expect(dot).not.toHaveClass('border-dashed');
        expect(dot).not.toHaveClass('bg-[hsl(var(--c-success))]');
      }
    );

    // `game-tints-contrast.test.ts` misura `--tint-fg` sul `--tint-chip-bg` composto su `--tint-bg`. Quella misura
    // vale per ciò che si vede solo se la pastiglia disegna `bg-tint-chip` e il suo testo eredita `text-tint-fg` dalla
    // fascia, che sta su `bg-tint`: nessun colore del testo proprio, né sulla pastiglia né fra lei e la fascia.
    it.each(PAGE_RULES_STATUSES)('%s: la pastiglia è la coppia che la misura AA misura', rules => {
      renderBand({ rules });
      const band = screen.getByRole('banner', { name: 'Wingspan' });
      const pill = screen.getByRole('status');
      expect(band).toHaveClass('bg-tint', 'text-tint-fg');
      expect(pill).toHaveClass('bg-tint-chip');
      for (let el: HTMLElement | null = pill; el && el !== band; el = el.parentElement) {
        expect(textColourClasses(el), el.className).toEqual([]);
      }
    });

    // WCAG 4.1.3: `useGameRulesStatus` rilegge ogni 5 secondi mentre il PDF è in lavorazione, quindi la pastiglia
    // passa da sola da «in preparazione» a «pronte». Chi usa un lettore di schermo lo sente perché la pastiglia è una
    // regione `status` (polite), e resta lo stesso nodo quando lo stato cambia.
    it.each(PAGE_RULES_STATUSES)('%s: la pastiglia è una regione di stato', rules => {
      renderBand({ rules });
      expect(screen.getByRole('status')).toHaveTextContent(LABELS[rules]);
    });

    it('un cambio di stato si annuncia nella stessa regione', () => {
      const props = { tint: 'Bosco', title: 'Wingspan', onPlay: vi.fn(), onAsk: vi.fn() } as const;
      const { rerender } = render(<GameBand {...props} rules="processing" />);
      const region = screen.getByRole('status');
      rerender(<GameBand {...props} rules="ready" />);
      expect(screen.getByRole('status')).toBe(region);
      expect(region).toHaveTextContent('Regole pronte');
    });

    it.each(PAGE_RULES_STATUSES)(
      '%s: il pallino è solo un segno, lo stato lo dice il testo',
      rules => {
        renderBand({ rules });
        expect(screen.getByTestId('game-band-rules-dot')).toHaveAttribute('aria-hidden', 'true');
      }
    );

    it.each(PAGE_RULES_STATUSES)('%s: «Chiedi alle regole» resta premibile', rules => {
      const { onAsk } = renderBand({ rules });
      const ask = screen.getByRole('button', { name: /chiedi alle regole/i });
      expect(ask).toBeEnabled();
      fireEvent.click(ask);
      expect(onAsk).toHaveBeenCalledOnce();
    });

    // Spec, «Pagina del gioco»: un gioco senza regole pronte si può giocare.
    it.each(PAGE_RULES_STATUSES)('%s: «Gioca adesso» resta premibile', rules => {
      const { onPlay } = renderBand({ rules });
      const play = screen.getByRole('button', { name: /gioca adesso/i });
      expect(play).toBeEnabled();
      fireEvent.click(play);
      expect(onPlay).toHaveBeenCalledOnce();
    });

    // `useGameRulesStatus` dà `status: undefined` finché la prima lettura non arriva, e quando fallisce per un motivo
    // che non è il 404: nessuno dei quattro stati è vero, quindi la fascia non ne mostra nessuno.
    describe('stato non noto (prima lettura, o lettura fallita)', () => {
      it('non lancia e non dice nessuno dei quattro stati', () => {
        expect(() => renderBand({ rules: undefined })).not.toThrow();
        for (const status of PAGE_RULES_STATUSES) {
          expect(screen.queryByText(LABELS[status])).not.toBeInTheDocument();
        }
        expect(screen.queryByRole('status')).not.toBeInTheDocument();
        expect(screen.queryByTestId('game-band-rules-dot')).not.toBeInTheDocument();
      });

      it('tiene il posto della pastiglia, vuoto e nascosto, così i pulsanti non saltano', () => {
        renderBand({ rules: undefined });
        const slot = screen.getByTestId('game-band-rules-pending');
        expect(slot).toHaveAttribute('aria-hidden', 'true');
        expect(slot).toHaveClass('mt-1', 'h-5');
        expect(slot).toBeEmptyDOMElement();
      });

      // Il primo stato noto è il contenuto iniziale di una regione nuova, non un cambio di una regione già montata:
      // all'apertura della pagina «Regole pronte» non si annuncia. Se il nodo del segnaposto diventasse la regione,
      // lo sarebbe.
      it('quando lo stato arriva, la regione è un nodo nuovo, non il segnaposto', () => {
        const props = {
          tint: 'Bosco',
          title: 'Wingspan',
          onPlay: vi.fn(),
          onAsk: vi.fn(),
        } as const;
        const { rerender } = render(<GameBand {...props} />);
        const slot = screen.getByTestId('game-band-rules-pending');
        rerender(<GameBand {...props} rules="processing" />);
        expect(screen.getByRole('status')).not.toBe(slot);
        expect(slot).not.toBeInTheDocument();
      });

      it('i due pulsanti restano premibili', () => {
        const { onPlay, onAsk } = renderBand({ rules: undefined });
        const play = screen.getByRole('button', { name: /gioca adesso/i });
        const ask = screen.getByRole('button', { name: /chiedi alle regole/i });
        expect(play).toBeEnabled();
        expect(ask).toBeEnabled();
        fireEvent.click(play);
        fireEvent.click(ask);
        expect(onPlay).toHaveBeenCalledOnce();
        expect(onAsk).toHaveBeenCalledOnce();
      });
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
