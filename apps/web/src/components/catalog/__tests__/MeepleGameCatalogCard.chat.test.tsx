/**
 * MeepleGameCatalogCard — lo slot «Chat» (#5367).
 *
 * Il foglio con le conversazioni del gioco non c'è più: la chat è una sola per gioco, a
 * `/library/[gameId]/agent`. Per un gioco già in libreria lo slot «Chat» della scheda è un
 * collegamento a quella pagina. Un gioco fuori dalla libreria non ha slot.
 */

import { QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import type { SharedGame } from '@/lib/api';
import { makeQueryClient } from '@/lib/queryClient';

import { MeepleGameCatalogCard } from '../MeepleGameCatalogCard';

// I fogli di KB e sessioni sono caricati a richiesta e non c'entrano con lo slot «Chat».
vi.mock('next/dynamic', () => ({ default: () => () => null }));
vi.mock('@/components/library/add-game-sheet/AddGameWizardProvider', () => ({
  useAddGameWizard: () => ({ openWizard: vi.fn() }),
}));
vi.mock('@/hooks/queries', () => ({
  useGameInLibraryStatus: () => ({ data: undefined, isLoading: false }),
}));
vi.mock('@/lib/i18n/use-game-title', () => ({
  useGameTitle: (game: { title: string }) => ({ value: game.title }),
}));
const { getDocumentsByGame } = vi.hoisted(() => ({
  getDocumentsByGame: vi.fn().mockResolvedValue([]),
}));
vi.mock('@/lib/api', () => ({
  api: { documents: { getDocumentsByGame } },
}));

const GAME = {
  id: 'game-42',
  title: 'Catan',
  yearPublished: 1995,
  description: '',
  minPlayers: 3,
  maxPlayers: 4,
  playingTimeMinutes: 90,
  averageRating: 7.1,
  complexityRating: 2.3,
  imageUrl: '',
} as SharedGame;

function renderCard(inLibrary: boolean) {
  return render(
    <QueryClientProvider client={makeQueryClient()}>
      <MeepleGameCatalogCard game={GAME} libraryStatus={{ inLibrary, isOwned: false }} />
    </QueryClientProvider>
  );
}

describe('MeepleGameCatalogCard — lo slot «Chat» (#5367)', () => {
  it('nella libreria, «Chat» è un collegamento alla chat del gioco', () => {
    renderCard(true);

    expect(screen.getByRole('link', { name: 'Chat' })).toHaveAttribute(
      'href',
      '/library/game-42/agent'
    );
    expect(screen.queryByRole('button', { name: 'Chat' })).not.toBeInTheDocument();
  });

  it('fuori dalla libreria, la scheda non ha lo slot «Chat»', () => {
    renderCard(false);

    expect(screen.queryByRole('link', { name: 'Chat' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Chat' })).not.toBeInTheDocument();
  });
});

describe('MeepleGameCatalogCard — lo slot «KB» (#5367)', () => {
  // Passare l'id del gioco al costruttore accende l'href di ogni slot, non solo quello della chat. Con documenti, il
  // chip KB è un <Link>: Ctrl/Cmd/Shift-clic apre l'href, che deve essere una pagina che c'è (`/games/{id}/kb` no).
  it('con documenti, «KB» è un collegamento alla pagina dei documenti del gioco, che esiste', async () => {
    getDocumentsByGame.mockResolvedValueOnce([{ id: 'doc-1' }, { id: 'doc-2' }]);
    renderCard(true);

    expect(await screen.findByRole('link', { name: '2 KB' })).toHaveAttribute(
      'href',
      '/library/game-42/kb'
    );
  });

  it('senza documenti, «KB» è il pulsante per aggiungerli, non un collegamento', () => {
    renderCard(true);

    expect(screen.getByRole('button', { name: 'Aggiungi KB' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /KB/ })).not.toBeInTheDocument();
  });
});
