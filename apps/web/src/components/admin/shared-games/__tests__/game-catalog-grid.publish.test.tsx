/**
 * #3954: «Pubblica» in /admin/shared-games called `POST …/publish`, which the backend never registered, so
 * every publish answered 404 — the single one in silence. It is now `quick-publish`, which the domain allows
 * only from Draft (`SharedGame.QuickPublish`): the card offers it only on drafts, the bulk action publishes
 * only the drafts of the selection and says how many it left out, and a failed single publish says so.
 */

import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { renderWithQuery } from '@/__tests__/utils/query-test-utils';
import { PagedSharedGamesSchema } from '@/lib/api/schemas/shared-games.schemas';
import { makeQueryClient } from '@/lib/queryClient';

const sharedGames = vi.hoisted(() => ({
  getAll: vi.fn(),
  publish: vi.fn(),
  archive: vi.fn(),
  delete: vi.fn(),
}));
const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn(), warning: vi.fn() }));

vi.mock('@/lib/api', () => ({ api: { sharedGames } }));
vi.mock('sonner', () => ({ toast }));
vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: vi.fn(), replace: vi.fn(), prefetch: vi.fn() }),
  usePathname: () => '/admin/shared-games',
  useSearchParams: () => new URLSearchParams(),
}));

import { GameCatalogGrid } from '../game-catalog-grid';

const DRAFT = '11111111-1111-4111-8111-111111111111';
const PENDING = '22222222-2222-4222-8222-222222222222';
const ARCHIVED = '33333333-3333-4333-8333-333333333333';
const PUBLISHED = '44444444-4444-4444-8444-444444444444';

function game(id: string, title: string, status: string) {
  return {
    id,
    bggId: null,
    title,
    yearPublished: 2020,
    description: '',
    minPlayers: 2,
    maxPlayers: 4,
    playingTimeMinutes: 60,
    minAge: 10,
    complexityRating: null,
    averageRating: null,
    imageUrl: '',
    thumbnailUrl: '',
    status,
    createdAt: '2026-12-01T10:00:00Z',
    modifiedAt: null,
  };
}

/** One game per status, as the backend sends them, through the client's schema. */
const page = PagedSharedGamesSchema.parse({
  items: [
    game(DRAFT, 'Bozza Uno', 'Draft'),
    game(PENDING, 'In Attesa Due', 'PendingApproval'),
    game(ARCHIVED, 'Archiviato Tre', 'Archived'),
    game(PUBLISHED, 'Pubblicato Quattro', 'Published'),
  ],
  total: 4,
  page: 1,
  pageSize: 30,
});

async function renderGrid() {
  renderWithQuery(<GameCatalogGrid />, { queryClient: makeQueryClient() });
  await screen.findByTestId(`admin-game-card-${DRAFT}`);
}

const card = (id: string) => screen.getByTestId(`admin-game-card-${id}`);

async function select(...titles: string[]) {
  for (const title of titles) {
    await userEvent.click(screen.getByRole('button', { name: `Seleziona ${title}` }));
  }
}

beforeEach(() => {
  vi.clearAllMocks();
  sharedGames.getAll.mockResolvedValue(page);
  sharedGames.publish.mockResolvedValue(undefined);
});

describe('GameCatalogGrid — Pubblica (#3954)', () => {
  it('offers Pubblica only on a draft', async () => {
    await renderGrid();

    expect(within(card(DRAFT)).getByTitle('Pubblica')).toBeInTheDocument();
    for (const id of [PENDING, ARCHIVED, PUBLISHED]) {
      expect(within(card(id)).queryByTitle('Pubblica')).not.toBeInTheDocument();
    }
    // A published game keeps its archive action; the other two have neither.
    expect(within(card(PUBLISHED)).getByTitle('Archivia')).toBeInTheDocument();
    expect(within(card(PENDING)).queryByTitle('Archivia')).not.toBeInTheDocument();
    expect(within(card(ARCHIVED)).queryByTitle('Archivia')).not.toBeInTheDocument();
  });

  it('publishes the draft from its card', async () => {
    await renderGrid();

    await userEvent.click(within(card(DRAFT)).getByTitle('Pubblica'));

    await waitFor(() => expect(sharedGames.publish).toHaveBeenCalledTimes(1));
    expect(sharedGames.publish.mock.calls[0][0]).toBe(DRAFT);
    expect(toast.error).not.toHaveBeenCalled();
  });

  it('says so when the single publish fails, instead of failing in silence', async () => {
    sharedGames.publish.mockRejectedValue(
      new Error('Cannot quick-publish game in Published status.')
    );
    await renderGrid();

    await userEvent.click(within(card(DRAFT)).getByTitle('Pubblica'));

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith('Errore nella pubblicazione'));
  });

  it('publishes only the drafts of a bulk selection, and counts the games it left out', async () => {
    await renderGrid();
    await select('Bozza Uno', 'In Attesa Due', 'Archiviato Tre', 'Pubblicato Quattro');

    await userEvent.click(screen.getByTestId('bulk-action-bar-action-publish'));

    await waitFor(() => expect(toast.success).toHaveBeenCalledWith('1 giochi pubblicati'));
    expect(sharedGames.publish).toHaveBeenCalledTimes(1);
    expect(sharedGames.publish.mock.calls[0][0]).toBe(DRAFT);
    expect(toast.warning).toHaveBeenCalledWith('3 giochi saltati: non erano bozze');
    expect(toast.error).not.toHaveBeenCalled();
  });

  it('publishes nothing when the selection has no draft, and says why', async () => {
    await renderGrid();
    await select('Archiviato Tre');

    await userEvent.click(screen.getByTestId('bulk-action-bar-action-publish'));

    expect(toast.warning).toHaveBeenCalledWith('1 gioco saltato: non era una bozza');
    expect(sharedGames.publish).not.toHaveBeenCalled();
    expect(toast.success).not.toHaveBeenCalled();
  });

  it('says nothing about skipped games when every selected game is a draft', async () => {
    await renderGrid();
    await select('Bozza Uno');

    await userEvent.click(screen.getByTestId('bulk-action-bar-action-publish'));

    await waitFor(() => expect(toast.success).toHaveBeenCalledWith('1 giochi pubblicati'));
    expect(toast.warning).not.toHaveBeenCalled();
  });
});
