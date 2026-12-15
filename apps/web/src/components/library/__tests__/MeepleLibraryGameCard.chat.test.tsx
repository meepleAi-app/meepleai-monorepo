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

function renderCard() {
  return render(
    <QueryClientProvider client={makeQueryClient()}>
      <MeepleLibraryGameCard game={GAME} onUploadPdf={vi.fn()} onEditNotes={vi.fn()} />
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
