/**
 * @vitest-environment jsdom
 *
 * ChatTopBar — la testata della chat del gioco (#5367, tappa 3 di #5297, compito C17, D14). Mockup approvato:
 * admin-mockups/design_files/page-game-chat.html (`.ghead`: «‹», la miniatura, il nome del gioco con sotto il titolo
 * della conversazione, il menu «⋯»; nella tinta del gioco, testo senza opacità, bersagli da 44 px).
 *
 * Il menu è uno slot (`ThreadMenu`, ThreadMenu.test.tsx): qui si prova solo che sta in fondo alla testata.
 */

import { render, screen } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import type { GamePageModel } from '@/components/features/game-page/game-page-model';

import { ChatTopBar } from '../ChatTopBar';

const reportBggAttempt = vi.hoisted(() => vi.fn());
vi.mock('@/lib/images/bgg-attempt-beacon', () => ({ reportBggAttempt }));

beforeEach(() => {
  reportBggAttempt.mockClear();
});

const COVER = 'https://covers.meepleai.app/porto-ventoso/card.webp';
const BGG_COVER = 'https://cf.geekdo-images.com/abc/pic1.jpg';

type TopBarGame = Pick<GamePageModel, 'kind' | 'id' | 'title' | 'tint' | 'coverUrl'>;

const CATALOG_GAME: TopBarGame = {
  kind: 'catalog',
  id: 'g1',
  title: 'Porto Ventoso',
  tint: 'Petrolio',
  coverUrl: COVER,
};

function renderBar(game: Partial<TopBarGame> = {}) {
  return render(
    <ChatTopBar
      game={{ ...CATALOG_GAME, ...game }}
      subtitle="Il faro e la stiva"
      menu={<button type="button">Menu di prova</button>}
    />
  );
}

/** Le utility `text-*` che non sono un colore: dimensioni, allineamento, a capo. */
const TEXT_NOT_COLOUR =
  /^text-(?:xs|sm|base|lg|[2-9]?xl|\[\d[^\]]*\]|left|center|right|start|end|justify|ellipsis|clip|wrap|nowrap|balance|pretty)$/;

/** Le classi di un elemento che danno un colore al testo, varianti comprese (`lg:text-…`, `dark:text-…`). */
function textColourClasses(el: Element): string[] {
  return [...el.classList].filter(c => {
    const utility = c.split(':').pop() ?? c;
    return utility.startsWith('text-') && !TEXT_NOT_COLOUR.test(utility);
  });
}

/** Le classi di un elemento che toglierebbero opacità al testo o a ciò che contiene. */
function opacityClasses(el: Element): string[] {
  return [...el.classList].filter(c => (c.split(':').pop() ?? c).startsWith('opacity-'));
}

describe('ChatTopBar', () => {
  it('«‹» è il link «Torna a Porto Ventoso» verso la pagina del gioco', () => {
    renderBar();
    expect(screen.getByRole('link', { name: 'Torna a Porto Ventoso' })).toHaveAttribute(
      'href',
      '/library/g1'
    );
  });

  it('per un gioco privato «‹» torna alla pagina del gioco privato', () => {
    renderBar({ kind: 'private', id: 'p1', title: 'Draghi di Cartone' });
    expect(screen.getByRole('link', { name: 'Torna a Draghi di Cartone' })).toHaveAttribute(
      'href',
      '/library/private/p1'
    );
  });

  it('il titolo del gioco è l’h1; sotto, il sottotitolo', () => {
    renderBar();
    const heading = screen.getByRole('heading', { level: 1, name: 'Porto Ventoso' });
    const subtitle = screen.getByText('Il faro e la stiva');

    expect(heading).not.toHaveTextContent('Il faro e la stiva');
    expect(screen.getAllByRole('heading')).toHaveLength(1);
    expect(
      heading.compareDocumentPosition(subtitle) & Node.DOCUMENT_POSITION_FOLLOWING
    ).toBeTruthy();
  });

  describe('la miniatura', () => {
    it('passa da SafeImg: una copertina del nostro storage si vede, ed è decorativa', () => {
      const { container } = renderBar();
      const img = container.querySelector('img');
      expect(img).toHaveAttribute('src', COVER);
      // Il nome del gioco sta nell'h1 accanto: la miniatura non lo ripete.
      expect(img).toHaveAttribute('alt', '');
      expect(screen.queryByText('🎲')).not.toBeInTheDocument();
    });

    it('una copertina di BGG non arriva al browser: resta il segnaposto', () => {
      const { container } = renderBar({ coverUrl: BGG_COVER });
      expect(container.querySelector('img')).toBeNull();
      expect(screen.getByText('🎲')).toBeInTheDocument();
      expect(reportBggAttempt).toHaveBeenCalledWith(BGG_COVER);
    });

    it('senza copertina c’è il segnaposto 🎲, nascosto a chi legge lo schermo', () => {
      const { container } = renderBar({ coverUrl: null });
      expect(container.querySelector('img')).toBeNull();
      expect(screen.getByText('🎲')).toHaveAttribute('aria-hidden', 'true');
    });
  });

  it('il menu sta in fondo alla testata, dopo il titolo', () => {
    renderBar();
    const menu = screen.getByRole('button', { name: 'Menu di prova' });
    const heading = screen.getByRole('heading', { level: 1 });
    const back = screen.getByRole('link', { name: 'Torna a Porto Ventoso' });

    expect(back.compareDocumentPosition(heading) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(heading.compareDocumentPosition(menu) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  describe('la tinta e i bersagli', () => {
    it('sta nella tinta del gioco, alta almeno 56 px', () => {
      renderBar({ tint: 'Sabbia' });
      const bar = screen.getByRole('banner');
      expect(bar).toHaveAttribute('data-tint', 'Sabbia');
      expect(bar).toHaveClass('bg-tint', 'text-tint-fg', 'min-h-14');
    });

    // `game-tints-contrast.test.ts` misura `--tint-fg` su `--tint-bg`. La misura vale per ciò che si vede solo se il
    // testo eredita `text-tint-fg` dalla testata: nessun colore proprio, nessuna opacità.
    it('il testo eredita il colore della tinta, senza opacità', () => {
      renderBar();
      const bar = screen.getByRole('banner');
      const subtitle = screen.getByText('Il faro e la stiva');
      const heading = screen.getByRole('heading', { level: 1 });
      const back = screen.getByRole('link', { name: 'Torna a Porto Ventoso' });

      for (const el of [heading, subtitle, back]) {
        for (let node: HTMLElement | null = el; node && node !== bar; node = node.parentElement) {
          expect(textColourClasses(node), node.className).toEqual([]);
          expect(opacityClasses(node), node.className).toEqual([]);
        }
      }
    });

    it('«‹» è un bersaglio da 44 px', () => {
      renderBar();
      expect(screen.getByRole('link', { name: 'Torna a Porto Ventoso' })).toHaveClass(
        'h-11',
        'w-11'
      );
    });
  });
});
