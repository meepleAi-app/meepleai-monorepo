/**
 * MeepleLibraryGameCard — lo slot «Chat» (#5367).
 *
 * Il foglio con le conversazioni del gioco non c'è più: la chat è una sola per gioco, a
 * `/library/[gameId]/agent`. Lo slot «Chat» della scheda è un collegamento a quella pagina.
 */

import { QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it, vi } from 'vitest';

import { server } from '@/__tests__/mocks/server';
import type { UserLibraryEntry } from '@/lib/api';
import { makeQueryClient } from '@/lib/queryClient';

import { MeepleLibraryGameCard } from '../MeepleLibraryGameCard';

// I fogli di KB e sessioni sono caricati a richiesta e non c'entrano con lo slot «Chat».
vi.mock('next/dynamic', () => ({ default: () => () => null }));
vi.mock('@/hooks/queries', () => ({
  useToggleLibraryFavorite: () => ({ mutateAsync: vi.fn(), isPending: false }),
}));
// Il clic sulla radice della scheda apre la pagina del gioco con `navigateWithTransition`.
const { navigateWithTransition } = vi.hoisted(() => ({ navigateWithTransition: vi.fn() }));
vi.mock('@/lib/domain-hooks/useViewTransition', () => ({
  useViewTransition: () => ({ navigateWithTransition }),
}));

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
vi.mock('@/components/wishlist/AddToWishlistDialog', () => ({ AddToWishlistDialog: () => null }));

const GAME = {
  id: 'entry-1',
  userId: 'user-1',
  gameId: 'game-42',
  gameTitle: 'Catan',
  addedAt: '2026-12-01T10:00:00+00:00',
  isFavorite: false,
  currentState: 'Owned',
  hasKb: false,
  kbCardCount: 0,
  kbIndexedCount: 0,
  kbProcessingCount: 0,
  hasRagAccess: false,
  agentIsOwned: true,
  timesPlayed: 0,
  isPrivateGame: false,
  canProposeToCatalog: false,
} as UserLibraryEntry;

function renderCard(game: UserLibraryEntry = GAME) {
  return render(
    <QueryClientProvider client={makeQueryClient()}>
      <MeepleLibraryGameCard game={game} onUploadPdf={vi.fn()} onEditNotes={vi.fn()} />
    </QueryClientProvider>
  );
}

describe('MeepleLibraryGameCard — lo slot «Chat» (#5367)', () => {
  it('«Chat» è un collegamento alla chat del gioco', () => {
    renderCard();

    expect(screen.getByRole('link', { name: 'Chat' })).toHaveAttribute(
      'href',
      '/library/game-42/agent'
    );
  });

  it('«Chat» non è un pulsante, né spento né che apre un foglio', () => {
    renderCard();

    expect(screen.queryByRole('button', { name: 'Chat' })).not.toBeInTheDocument();
  });

  it('un clic su «Chat» porta alla chat e non attiva la scheda', async () => {
    // La radice della scheda ha un onClick, che apre la pagina del gioco: il clic sul chip non deve arrivarle.
    navigations.length = 0;
    navigateWithTransition.mockClear();
    renderCard();

    await userEvent.click(screen.getByRole('link', { name: 'Chat' }));

    expect(navigations).toEqual(['/library/game-42/agent']);
    expect(navigateWithTransition).not.toHaveBeenCalled();
  });
});

describe('MeepleLibraryGameCard — gli altri slot dei collegamenti (#5367)', () => {
  // Passare l'id del gioco al costruttore accende l'href di ogni slot, non solo quello della chat. Con documenti, il
  // chip KB è un <Link>: Ctrl/Cmd/Shift-clic apre l'href, che deve essere una pagina che c'è (`/games/{id}/kb` no).
  it('con documenti, «KB» è un collegamento alla pagina dei documenti del gioco, che esiste', () => {
    // Con documenti la scheda li legge (GET /games/{id}/pdfs), e questo test non lo dichiarava (#5548). Nessun
    // documento: la risposta non entra nel chip, che conta `kbCardCount`.
    const apiBase = process.env.NEXT_PUBLIC_API_BASE || 'http://localhost:8080';
    server.use(
      http.get(`${apiBase}/api/v1/games/game-42/pdfs`, () => HttpResponse.json({ pdfs: [] }))
    );
    renderCard({ ...GAME, hasKb: true, kbCardCount: 3 });

    expect(screen.getByRole('link', { name: '3 KB' })).toHaveAttribute(
      'href',
      '/library/game-42/kb'
    );
  });

  it('senza documenti, «KB» è il pulsante per aggiungerli, non un collegamento', () => {
    renderCard();

    expect(screen.getByRole('button', { name: 'Aggiungi KB' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /KB/ })).not.toBeInTheDocument();
  });
});
