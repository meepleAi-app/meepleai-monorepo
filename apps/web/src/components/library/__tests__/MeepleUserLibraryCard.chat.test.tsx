/**
 * MeepleUserLibraryCard — lo slot «Chat» (#5367).
 *
 * Il foglio con le conversazioni del gioco non c'è più: la chat è una sola per gioco, a
 * `/library/[gameId]/agent`. Lo slot «Chat» della scheda è quindi un collegamento a quella
 * pagina, non un pulsante spento e non un foglio che si apre.
 */

import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';

import type { UserGameDto } from '@/lib/api/dashboard-client';

import { MeepleUserLibraryCard } from '../MeepleUserLibraryCard';

// I fogli di KB e sessioni sono caricati a richiesta e non c'entrano con lo slot «Chat».
vi.mock('next/dynamic', () => ({ default: () => () => null }));

// Il <Link> di Next, ridotto a ciò che fa al clic: prima il gestore della pagina, poi, se non ha fermato
// l'evento, la navigazione all'href. jsdom non naviga: la navigazione si registra qui.
const { navigations } = vi.hoisted(() => ({ navigations: [] as string[] }));
vi.mock('next/link', () => ({
  default: ({
    href,
    onClick,
    children,
    prefetch: _prefetch,
    ...rest
  }: {
    href: string;
    children: React.ReactNode;
    prefetch?: boolean;
  } & React.AnchorHTMLAttributes<HTMLAnchorElement>) => (
    <a
      href={href}
      {...rest}
      onClick={event => {
        onClick?.(event);
        if (event.defaultPrevented) return;
        event.preventDefault();
        navigations.push(href);
      }}
    >
      {children}
    </a>
  ),
}));

const GAME: UserGameDto = {
  id: 'game-42',
  title: 'Catan',
  playCount: 0,
  isOwned: true,
  inWishlist: false,
};

describe('MeepleUserLibraryCard — lo slot «Chat» (#5367)', () => {
  it('«Chat» è un collegamento alla chat del gioco', () => {
    render(<MeepleUserLibraryCard game={GAME} />);

    const chat = screen.getByRole('link', { name: 'Chat' });
    expect(chat).toHaveAttribute('href', '/library/game-42/agent');
  });

  it('«Chat» non è un pulsante, né spento né che apre un foglio', () => {
    render(<MeepleUserLibraryCard game={GAME} />);

    expect(screen.queryByRole('button', { name: 'Chat' })).not.toBeInTheDocument();
  });

  it('un clic su «Chat» porta alla chat e non attiva la scheda', async () => {
    // La radice della scheda ha un onClick: il clic sul chip non deve arrivarle.
    navigations.length = 0;
    const onCardClick = vi.fn();
    render(<MeepleUserLibraryCard game={GAME} onClick={onCardClick} />);

    await userEvent.click(screen.getByRole('link', { name: 'Chat' }));

    expect(navigations).toEqual(['/library/game-42/agent']);
    expect(onCardClick).not.toHaveBeenCalled();
  });
});

describe('MeepleUserLibraryCard — gli altri slot dei collegamenti (#5367)', () => {
  // Passare l'id del gioco al costruttore accende l'href di ogni slot, non solo quello della chat. La scheda non
  // conosce il numero dei documenti: «KB» è sempre il pulsante per aggiungerli, mai un collegamento a una pagina.
  it('«KB» è il pulsante per aggiungere documenti, non un collegamento', () => {
    render(<MeepleUserLibraryCard game={GAME} />);

    expect(screen.getByRole('button', { name: 'Aggiungi KB' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /KB/ })).not.toBeInTheDocument();
  });

  it('con partite, «Sessioni» è un collegamento alla pagina delle sessioni del gioco, che esiste', () => {
    render(<MeepleUserLibraryCard game={{ ...GAME, playCount: 3 }} />);

    expect(screen.getByRole('link', { name: '3 Sessioni' })).toHaveAttribute(
      'href',
      '/games/game-42/sessions'
    );
  });
});
