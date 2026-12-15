/**
 * MeepleLibraryGameCard — lo slot «Chat» (#5367).
 *
 * Il foglio con le conversazioni del gioco non c'è più: la chat è una sola per gioco, a
 * `/library/[gameId]/agent`. Lo slot «Chat» della scheda è un collegamento a quella pagina.
 */

import { QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import type { UserLibraryEntry } from '@/lib/api';
import { makeQueryClient } from '@/lib/queryClient';

import { MeepleLibraryGameCard } from '../MeepleLibraryGameCard';

// I fogli di KB e sessioni sono caricati a richiesta e non c'entrano con lo slot «Chat».
vi.mock('next/dynamic', () => ({ default: () => () => null }));
vi.mock('@/hooks/queries', () => ({
  useToggleLibraryFavorite: () => ({ mutateAsync: vi.fn(), isPending: false }),
}));
vi.mock('@/lib/domain-hooks/useViewTransition', () => ({
  useViewTransition: () => ({ navigateWithTransition: vi.fn() }),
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
});

describe('MeepleLibraryGameCard — gli altri slot dei collegamenti (#5367)', () => {
  // Passare l'id del gioco al costruttore accende l'href di ogni slot, non solo quello della chat. Con documenti, il
  // chip KB è un <Link>: Ctrl/Cmd/Shift-clic apre l'href, che deve essere una pagina che c'è (`/games/{id}/kb` no).
  it('con documenti, «KB» è un collegamento alla pagina dei documenti del gioco, che esiste', () => {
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
