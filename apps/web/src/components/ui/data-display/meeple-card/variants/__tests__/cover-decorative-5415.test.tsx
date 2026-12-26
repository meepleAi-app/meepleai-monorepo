import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { FeaturedCard } from '../FeaturedCard';
import { GridCard } from '../GridCard';
import { HeroCard } from '../HeroCard';

vi.mock('next/link', () => ({
  default: ({
    href,
    children,
    prefetch: _prefetch,
    ...rest
  }: {
    href: string;
    children: React.ReactNode;
    prefetch?: boolean;
  } & React.AnchorHTMLAttributes<HTMLAnchorElement>) => (
    <a href={href} {...rest}>
      {children}
    </a>
  ),
}));

/**
 * #5415, the same defect as #5410 in the other variants. The title is always in the card's heading, next to the cover
 * and inside the same link or button: a cover whose alt text is the title repeated it in the accessible name
 * («Catan Catan …»). The cover is decorative, `alt=""`.
 *
 * The cover is found by its tag, never by its role: with an empty alt it has no `img` role, so a `queryByRole('img')`
 * would pass with the cover on the page too. Each case first checks that the real image is there, not the placeholder
 * band, which has no alt at all: without that, «the title once» would pass for nothing.
 */
const TITLE = 'Catan';
const COVER = 'https://cdn.example.com/catan.webp';

/** An accessible name that holds the title exactly once. */
const titleOnce = (name: string) => name.split(TITLE).length - 1 === 1;

function cover(container: HTMLElement): HTMLImageElement {
  const img = container.querySelector('img');
  expect(img, 'the real cover, not the placeholder band').not.toBeNull();
  expect(img).toHaveAttribute('src', COVER);
  return img as HTMLImageElement;
}

describe('GridCard: the cover is decorative (#5415)', () => {
  it('a link card is named by its title once, and its cover has an empty alt', () => {
    const { container } = render(
      <GridCard entity="game" title={TITLE} subtitle="Klaus Teuber" imageUrl={COVER} href="/g/1" />
    );
    expect(cover(container)).toHaveAttribute('alt', '');
    expect(screen.getByRole('link', { name: titleOnce })).toHaveAttribute('href', '/g/1');
  });

  it('a button card is named by its title once', () => {
    const { container } = render(
      <GridCard entity="game" title={TITLE} imageUrl={COVER} onClick={vi.fn()} />
    );
    expect(cover(container)).toHaveAttribute('alt', '');
    expect(screen.getByRole('button', { name: titleOnce })).toBeInTheDocument();
  });

  it('a card that is neither has an empty alt too: the heading next to it says the title', () => {
    const { container } = render(<GridCard entity="game" title={TITLE} imageUrl={COVER} />);
    expect(cover(container)).toHaveAttribute('alt', '');
    expect(screen.getByRole('heading', { name: TITLE })).toBeInTheDocument();
  });
});

describe('FeaturedCard: the cover is decorative (#5415)', () => {
  it('a button card is named by its title once, and its cover has an empty alt', () => {
    const { container } = render(
      <FeaturedCard entity="game" title={TITLE} imageUrl={COVER} onClick={vi.fn()} />
    );
    expect(cover(container)).toHaveAttribute('alt', '');
    expect(screen.getByRole('button', { name: titleOnce })).toBeInTheDocument();
  });

  it('a card without onClick has an empty alt too', () => {
    const { container } = render(<FeaturedCard entity="game" title={TITLE} imageUrl={COVER} />);
    expect(cover(container)).toHaveAttribute('alt', '');
  });
});

describe('HeroCard: the cover is decorative (#5415)', () => {
  it('a button card is named by its title once, and its cover has an empty alt', () => {
    const { container } = render(
      <HeroCard entity="game" title={TITLE} imageUrl={COVER} onClick={vi.fn()} />
    );
    expect(cover(container)).toHaveAttribute('alt', '');
    expect(screen.getByRole('button', { name: titleOnce })).toBeInTheDocument();
  });

  it('a card without onClick has an empty alt too', () => {
    const { container } = render(<HeroCard entity="game" title={TITLE} imageUrl={COVER} />);
    expect(cover(container)).toHaveAttribute('alt', '');
  });
});
