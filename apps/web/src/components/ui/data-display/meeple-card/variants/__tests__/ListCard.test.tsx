import { describe, it, expect, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { axe } from 'jest-axe';

import { ListCard } from '../ListCard';

describe('ListCard connections path', () => {
  it('S2: connections=[] renders no chip strip, no warn', () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    render(<ListCard entity="game" title="X" connections={[]} />);
    expect(screen.queryByTestId('connection-chip-strip')).toBeNull();
    expect(warn).not.toHaveBeenCalled();
  });

  it('renders ConnectionChipStrip when connections has items', () => {
    render(
      <ListCard entity="game" title="X" connections={[{ entityType: 'session', count: 3 }]} />
    );
    expect(screen.getByTestId('connection-chip-strip')).toBeInTheDocument();
  });
});

describe('ListCard headingLevel prop (#1842)', () => {
  it('renders <h3> by default', () => {
    render(<ListCard entity="game" title="Default title" />);
    expect(screen.getByText('Default title').tagName).toBe('H3');
  });

  it('renders <h2> when headingLevel={2}', () => {
    render(<ListCard entity="game" title="H2 title" headingLevel={2} />);
    expect(screen.getByText('H2 title').tagName).toBe('H2');
  });

  it('preserves className across heading levels', () => {
    const { rerender } = render(<ListCard entity="game" title="X" />);
    const h3Class = screen.getByText('X').className;
    rerender(<ListCard entity="game" title="X" headingLevel={2} />);
    expect(screen.getByText('X').className).toBe(h3Class);
  });
});

describe('ListCard ariaLabel passthrough (#3010 Task 7)', () => {
  it('exposes ariaLabel as the accessible name when onClick is present', () => {
    render(<ListCard entity="game" title="X" onClick={() => {}} ariaLabel="Open game detail X" />);
    expect(screen.getByRole('button', { name: 'Open game detail X' })).toBeInTheDocument();
  });

  it('does not render aria-label when onClick is absent, even if ariaLabel is passed', () => {
    render(<ListCard entity="game" title="X" ariaLabel="Open game detail X" />);
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    expect(screen.getByText('X').closest('div[data-entity]')).not.toHaveAttribute('aria-label');
  });
});

/**
 * #5367 (K14): «Le tue conversazioni» è fatta di righe `list` che si aprono con un tocco e hanno un menu. `href` e
 * `actionsSlot` valgono come in `GridCard` (#2858, #5081): la radice è un link vero, e il menu è un controllo vero FUORI
 * dalla radice, senza controlli annidati (axe nested-interactive). Senza i due la scheda resta com'era.
 */
describe('ListCard href e actionsSlot (#5367)', () => {
  const menu = (
    <button type="button" aria-label="Menu di «Il faro e la stiva»">
      ⋯
    </button>
  );

  it('ListCard con href è un link; con actionsSlot il menu sta fuori dalla radice', async () => {
    const { container } = render(
      <ListCard
        entity="chat"
        variant="list"
        title="Il faro e la stiva"
        subtitle="Porto Ventoso · 14:20"
        href="/library/g1/agent?thread=t1"
        coverEmoji="🎲"
        actionsSlot={menu}
        data-testid="row"
      />
    );

    const root = screen.getByTestId('row');
    expect(root.tagName).toBe('A');
    expect(screen.getByRole('link')).toBe(root);
    expect(root).toHaveAttribute('href', '/library/g1/agent?thread=t1');
    expect(root).toHaveTextContent('Il faro e la stiva');
    expect(root).toHaveTextContent('Porto Ventoso · 14:20');
    // Senza copertina, la miniatura è l'emoji che la riga sceglie.
    expect(root).toHaveTextContent('🎲');

    const button = screen.getByRole('button', { name: 'Menu di «Il faro e la stiva»' });
    expect(root.contains(button)).toBe(false);
    expect(await axe(container)).toHaveNoViolations();
  });

  // La miniatura è un quadrato di 52 px con overflow nascosto: la fascia da 100 px della griglia taglierebbe l'emoji a metà.
  it('senza copertina l’emoji sta nella miniatura della riga, non nella fascia della griglia', () => {
    const { container } = render(<ListCard entity="chat" title="X" coverEmoji="🎲" />);

    const band = container.querySelector('[data-slot="cover-emoji-band"]') as HTMLElement;
    expect(band).not.toBeNull();
    expect(band).toHaveTextContent('🎲');
    expect(band.className).not.toMatch(/h-\[100px\]/);
    expect(band.className).toMatch(/(^|\s)h-full(\s|$)/);
  });

  it('senza href e senza actionsSlot la radice è quella di sempre', () => {
    const { container } = render(<ListCard entity="game" title="X" data-testid="row" />);

    expect(container.querySelector('a')).toBeNull();
    expect(screen.getByTestId('row').tagName).toBe('DIV');
    expect(screen.getByTestId('row').parentElement).toBe(container);
  });
});

// #5410: la copertina sta accanto al titolo, nella stessa riga e nello stesso link. Un testo alternativo uguale al
// titolo lo ripeteva nel nome accessibile («Il faro Il faro …»): la copertina è decorativa, `alt=""`.
describe('ListCard cover is decorative (#5410)', () => {
  const props = {
    entity: 'chat' as const,
    title: 'Il faro',
    subtitle: 'Porto Ventoso · ieri',
    imageUrl: 'https://cdn.example.com/porto.webp',
  };

  it('a link row is named by its title once, and its cover has an empty alt', () => {
    const { container } = render(<ListCard {...props} href="/x" />);
    expect(screen.getByRole('link', { name: 'Il faro Porto Ventoso · ieri' })).toBeInTheDocument();
    expect(container.querySelector('img')).toHaveAttribute('alt', '');
  });

  it('a row without href has an empty alt too', () => {
    const { container } = render(<ListCard {...props} />);
    expect(container.querySelector('img')).toHaveAttribute('alt', '');
    expect(screen.queryByRole('img')).toBeNull();
  });

  it('a button row without ariaLabel is named by its title once', () => {
    render(<ListCard {...props} onClick={vi.fn()} />);
    expect(
      screen.getByRole('button', { name: 'Il faro Porto Ventoso · ieri' })
    ).toBeInTheDocument();
  });
});
