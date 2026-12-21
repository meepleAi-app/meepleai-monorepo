/**
 * #5081: Edit, Propose and Delete are reachable from a private game's card. The card passed them as `actions`
 * without `showQuickActions`, so since #1877 (2026-06-04) the grid drew only a decorative "⋯" and none of them was
 * reachable; the proposal of #5077 opened only in tests that mounted its modal directly. These start from the card.
 */

import type { QueryClient } from '@tanstack/react-query';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { renderWithQuery } from '@/__tests__/utils/query-test-utils';
import { libraryKeys } from '@/hooks/queries/useLibrary';
import { ApiError, ValidationError } from '@/lib/api/core/errors';
import { PaginatedPrivateGamesResponseSchema } from '@/lib/api/schemas/private-games.schemas';
import { libraryHomeKey } from '@/lib/library/library-home-cache';
import { makeQueryClient } from '@/lib/queryClient';

const library = vi.hoisted(() => ({
  getPrivateGames: vi.fn(),
  updatePrivateGame: vi.fn(),
  deletePrivateGame: vi.fn(),
  withdrawPrivateGameProposal: vi.fn(),
}));
const push = vi.hoisted(() => vi.fn());

vi.mock('@/lib/api', () => ({
  api: {
    library,
    shareRequests: { proposePrivateGame: vi.fn() },
    auth: { getProfile: vi.fn().mockResolvedValue(null) },
  },
}));
vi.mock('next/navigation', () => ({
  useRouter: () => ({ push, replace: vi.fn(), prefetch: vi.fn() }),
  usePathname: () => '/library/private',
  useSearchParams: () => new URLSearchParams(),
}));
// The onboarding journey above the grid needs the session; these tests are about the cards.
vi.mock('@/components/library/JourneyProgress', () => ({ JourneyProgress: () => null }));
vi.mock('@/hooks/queries/usePdfProcessingStatus', () => ({
  usePdfProcessingStatus: () => ({ data: undefined }),
}));

import PrivateGamesClient from '../PrivateGamesClient';

const GAME_ID = '11111111-1111-4111-8111-111111111111';

/** One private game, as the backend sends it, through the real schema. */
const page = PaginatedPrivateGamesResponseSchema.parse({
  items: [
    {
      id: GAME_ID,
      ownerId: '22222222-2222-4222-8222-222222222222',
      source: 'Manual',
      title: 'Tile Kingdoms',
      minPlayers: 2,
      maxPlayers: 4,
      yearPublished: 2021,
      description: 'A tile game.',
      createdAt: '2026-11-19T10:00:00Z',
      canProposeToCatalog: true,
    },
  ],
  page: 1,
  pageSize: 12,
  totalCount: 1,
  totalPages: 1,
  hasNextPage: false,
  hasPreviousPage: false,
});

async function renderLibrary(queryClient?: QueryClient) {
  renderWithQuery(<PrivateGamesClient />, queryClient ? { queryClient } : undefined);
  const card = await screen.findByTestId(`game-card-${GAME_ID}`);
  const menu = screen.getByRole('button', { name: 'Actions for "Tile Kingdoms"' });
  return { card, menu };
}

async function choose(item: string, queryClient?: QueryClient) {
  const { card, menu } = await renderLibrary(queryClient);
  // The menu is a control of its own, not nested in the clickable card.
  expect(card.contains(menu)).toBe(false);
  await userEvent.click(menu);
  await userEvent.click(await screen.findByRole('menuitem', { name: item }));
  return { card, menu };
}

beforeEach(() => {
  vi.clearAllMocks();
  library.getPrivateGames.mockResolvedValue(page);
  library.deletePrivateGame.mockResolvedValue(undefined);
  library.withdrawPrivateGameProposal.mockResolvedValue(undefined);
});

describe('PrivateGamesClient card actions (#5081)', () => {
  it('opens the proposal to the catalog from the card, without opening the game', async () => {
    await choose('Propose to catalog');

    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('Propose to Shared Catalog')).toBeInTheDocument();
    expect(push).not.toHaveBeenCalled();
  });

  it('opens the edit form from the card, and gives the focus back to the menu when it closes', async () => {
    const { menu } = await choose('Edit');
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('Edit Game');
    // The dialog keeps the focus: the closing menu does not take it back to its button.
    await waitFor(() => expect(dialog.contains(document.activeElement)).toBe(true));

    // The dialog is controlled and has no trigger: without the menu's button to go back to, focus fell on <body>.
    await userEvent.keyboard('{Escape}');

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(menu).toHaveFocus());
    // A dialog opened while the modal menu was still closing restored the menu's `pointer-events: none` on close.
    expect(document.body).not.toHaveStyle({ pointerEvents: 'none' });
    expect(push).not.toHaveBeenCalled();
  });

  it('deletes the game after the confirmation opened from the card', async () => {
    await choose('Delete');

    const confirm = await screen.findByRole('alertdialog');
    expect(confirm).toHaveTextContent('Delete Game');
    await userEvent.click(within(confirm).getByTestId('confirm-delete-btn'));

    await waitFor(() => expect(library.deletePrivateGame).toHaveBeenCalledWith(GAME_ID));
  });

  it('keeps the page underneath out of reach while the menu is open', async () => {
    // A non-modal menu let the click that closes it reach the card, which opens the game.
    const { menu } = await renderLibrary();
    await userEvent.click(menu);
    await screen.findByRole('menuitem', { name: 'Edit' });

    expect(document.body).toHaveStyle({ pointerEvents: 'none' });
  });

  it('still opens the game when the card itself is clicked', async () => {
    const { card } = await renderLibrary();

    await userEvent.click(card);

    expect(push).toHaveBeenCalledWith(`/library/private/${GAME_ID}`);
  });
});

/** A refusal as the client builds it from the server's answer. */
const refused = (statusCode: number, code?: string) =>
  new ApiError({ message: 'refused', statusCode, endpoint: '/api/v1/private-games', code });

describe('PrivateGamesClient with a proposal open (#5079)', () => {
  it('keeps the delete dialog open on a refusal, offers to withdraw the proposal, then deletes', async () => {
    library.deletePrivateGame.mockRejectedValueOnce(refused(409, 'proposal_already_open'));
    await choose('Delete');
    const confirm = await screen.findByRole('alertdialog');

    await userEvent.click(within(confirm).getByTestId('confirm-delete-btn'));

    expect(await within(confirm).findByText(/open proposal to the catalog/)).toBeInTheDocument();
    expect(screen.getByRole('alertdialog')).toBe(confirm);

    await userEvent.click(within(confirm).getByRole('button', { name: 'Withdraw the proposal' }));

    expect(library.withdrawPrivateGameProposal).toHaveBeenCalledWith(GAME_ID);
    expect(await within(confirm).findByText('Proposal withdrawn.')).toBeInTheDocument();

    await userEvent.click(within(confirm).getByTestId('confirm-delete-btn'));

    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(library.deletePrivateGame).toHaveBeenCalledTimes(2);
  });

  it('says why a withdrawal is refused while an admin reviews the proposal', async () => {
    library.deletePrivateGame.mockRejectedValueOnce(refused(409, 'proposal_already_open'));
    library.withdrawPrivateGameProposal.mockRejectedValueOnce(refused(409, 'proposal_in_review'));
    await choose('Delete');
    const confirm = await screen.findByRole('alertdialog');
    await userEvent.click(within(confirm).getByTestId('confirm-delete-btn'));

    await userEvent.click(
      await within(confirm).findByRole('button', { name: 'Withdraw the proposal' })
    );

    expect(
      await within(confirm).findByText(/An admin is reviewing the proposal/)
    ).toBeInTheDocument();
  });

  it('keeps the delete dialog open and says so when the deletion fails for another reason', async () => {
    library.deletePrivateGame.mockRejectedValueOnce(refused(500));
    await choose('Delete');
    const confirm = await screen.findByRole('alertdialog');

    await userEvent.click(within(confirm).getByTestId('confirm-delete-btn'));

    expect(await within(confirm).findByText(/could not be deleted/)).toBeInTheDocument();
    expect(
      within(confirm).queryByRole('button', { name: 'Withdraw the proposal' })
    ).not.toBeInTheDocument();
  });

  it('shows the refusal to remove the description on the field, and offers to withdraw the proposal', async () => {
    library.updatePrivateGame.mockRejectedValueOnce(
      new ValidationError({
        message: 'refused',
        endpoint: '/api/v1/private-games',
        validationErrors: { Description: ['The game has an open proposal to the catalog.'] },
      })
    );
    await choose('Edit');
    const dialog = await screen.findByRole('dialog');
    const description = within(dialog).getByRole('textbox', { name: /description/i });
    await userEvent.clear(description);

    await userEvent.click(within(dialog).getByRole('button', { name: 'Save Changes' }));

    expect(
      await within(dialog).findByText(/withdraw it before removing the description/)
    ).toBeInTheDocument();
    expect(description).toHaveAttribute('aria-invalid', 'true');

    await userEvent.click(within(dialog).getByRole('button', { name: 'Withdraw the proposal' }));

    expect(library.withdrawPrivateGameProposal).toHaveBeenCalledWith(GAME_ID);
    expect(await within(dialog).findByText('Proposal withdrawn.')).toBeInTheDocument();
    expect(description).not.toHaveAttribute('aria-invalid');
  });

  it("shows the server's own refusal of a filled description, without blaming a proposal", async () => {
    // The server refuses a filled description only for its length: no proposal is involved, so nothing to withdraw.
    library.updatePrivateGame.mockRejectedValueOnce(
      new ValidationError({
        message: 'refused',
        endpoint: '/api/v1/private-games',
        validationErrors: { Description: ['Description cannot exceed 2000 characters'] },
      })
    );
    await choose('Edit');
    const dialog = await screen.findByRole('dialog');

    await userEvent.click(within(dialog).getByRole('button', { name: 'Save Changes' }));

    expect(
      await within(dialog).findByText('Description cannot exceed 2000 characters')
    ).toBeInTheDocument();
    expect(within(dialog).queryByText(/open proposal to the catalog/)).not.toBeInTheDocument();
    expect(
      within(dialog).queryByRole('button', { name: 'Withdraw the proposal' })
    ).not.toBeInTheDocument();
  });

  it("refuses a description over the server's limit before sending it", async () => {
    await choose('Edit');
    const dialog = await screen.findByRole('dialog');
    const description = within(dialog).getByRole('textbox', { name: /description/i });
    await userEvent.clear(description);
    await userEvent.click(description);
    await userEvent.paste('x'.repeat(2001));

    await userEvent.click(within(dialog).getByRole('button', { name: 'Save Changes' }));

    expect(await within(dialog).findByText('Description too long')).toBeInTheDocument();
    expect(library.updatePrivateGame).not.toHaveBeenCalled();
  });

  it('says the changes were not saved when the server refuses them for another reason', async () => {
    library.updatePrivateGame.mockRejectedValueOnce(refused(500));
    await choose('Edit');
    const dialog = await screen.findByRole('dialog');

    await userEvent.click(within(dialog).getByRole('button', { name: 'Save Changes' }));

    expect(await within(dialog).findByText(/could not be saved/)).toBeInTheDocument();
    expect(
      within(dialog).queryByRole('button', { name: 'Withdraw the proposal' })
    ).not.toBeInTheDocument();
  });
});

describe('PrivateGamesClient edit form (#5088)', () => {
  it('saves a game without the optional numbers, sending them as null', async () => {
    // The game has no playing time, minimum age nor complexity: the empty inputs became NaN and Save did nothing.
    library.updatePrivateGame.mockResolvedValue(page.items[0]);
    await choose('Edit');
    const dialog = await screen.findByRole('dialog');
    await userEvent.clear(within(dialog).getByRole('spinbutton', { name: 'Year Published' }));

    await userEvent.click(within(dialog).getByRole('button', { name: 'Save Changes' }));

    await waitFor(() =>
      expect(library.updatePrivateGame).toHaveBeenCalledWith(
        GAME_ID,
        expect.objectContaining({
          title: 'Tile Kingdoms',
          minPlayers: 2,
          maxPlayers: 4,
          yearPublished: null,
          playingTimeMinutes: null,
          minAge: null,
          complexityRating: null,
          description: 'A tile game.',
        })
      )
    );
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });

  it('sends a typed optional number as a number', async () => {
    library.updatePrivateGame.mockResolvedValue(page.items[0]);
    await choose('Edit');
    const dialog = await screen.findByRole('dialog');
    await userEvent.type(
      within(dialog).getByRole('spinbutton', { name: 'Playing Time (min)' }),
      '45'
    );

    await userEvent.click(within(dialog).getByRole('button', { name: 'Save Changes' }));

    await waitFor(() =>
      expect(library.updatePrivateGame).toHaveBeenCalledWith(
        GAME_ID,
        expect.objectContaining({ yearPublished: 2021, playingTimeMinutes: 45 })
      )
    );
  });
});

describe('PrivateGamesClient and the page of the game (#5315, review of C4)', () => {
  /** The page of the game read earlier: the app does not read it again on mount (`refetchOnMount: false`). */
  function withThePageRead(): QueryClient {
    const queryClient = makeQueryClient();
    queryClient.setQueryData(libraryKeys.privateGame(GAME_ID), page.items[0]);
    return queryClient;
  }

  it('an edited game is read again by its page, not shown from the cache as it was', async () => {
    library.updatePrivateGame.mockResolvedValue({ ...page.items[0], title: 'Tile Empires' });
    const queryClient = withThePageRead();
    await choose('Edit', queryClient);
    const dialog = await screen.findByRole('dialog');

    await userEvent.click(within(dialog).getByRole('button', { name: 'Save Changes' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(queryClient.getQueryState(libraryKeys.privateGame(GAME_ID))).toBeUndefined();
  });

  it('a deleted game is not shown by its page from the cache', async () => {
    const queryClient = withThePageRead();
    await choose('Delete', queryClient);
    const confirm = await screen.findByRole('alertdialog');

    await userEvent.click(within(confirm).getByTestId('confirm-delete-btn'));

    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(queryClient.getQueryState(libraryKeys.privateGame(GAME_ID))).toBeUndefined();
  });

  it('a deletion that is refused leaves the page of the game as it is', async () => {
    library.deletePrivateGame.mockRejectedValueOnce(refused(500));
    const queryClient = withThePageRead();
    await choose('Delete', queryClient);
    const confirm = await screen.findByRole('alertdialog');

    await userEvent.click(within(confirm).getByTestId('confirm-delete-btn'));

    expect(await within(confirm).findByText(/could not be deleted/)).toBeInTheDocument();
    expect(queryClient.getQueryData(libraryKeys.privateGame(GAME_ID))).toEqual(page.items[0]);
  });
});

describe('PrivateGamesClient and the library home (#5464)', () => {
  // `/library` lists the private games too and keeps its read in the cache; on return it reads again only if the
  // entry is marked (`refetchOnMount: true`). After an edit or a deletion it must be marked, or the page shows the old
  // title, or a link to a game that is gone.
  function withTheHomeRead(): QueryClient {
    const queryClient = makeQueryClient();
    queryClient.setQueryData(libraryHomeKey, { games: [] });
    return queryClient;
  }
  const homeIsInvalidated = (queryClient: QueryClient) =>
    queryClient.getQueryState(libraryHomeKey)?.isInvalidated === true;

  it('an edited game marks the home to be read again', async () => {
    library.updatePrivateGame.mockResolvedValue({ ...page.items[0], title: 'Tile Empires' });
    const queryClient = withTheHomeRead();
    await choose('Edit', queryClient);
    const dialog = await screen.findByRole('dialog');
    expect(homeIsInvalidated(queryClient)).toBe(false);

    await userEvent.click(within(dialog).getByRole('button', { name: 'Save Changes' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(homeIsInvalidated(queryClient)).toBe(true);
  });

  it('a deleted game marks the home to be read again: no dead link to it', async () => {
    const queryClient = withTheHomeRead();
    await choose('Delete', queryClient);
    const confirm = await screen.findByRole('alertdialog');
    expect(homeIsInvalidated(queryClient)).toBe(false);

    await userEvent.click(within(confirm).getByTestId('confirm-delete-btn'));

    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(homeIsInvalidated(queryClient)).toBe(true);
  });

  it('a refused edit leaves the home as it is', async () => {
    library.updatePrivateGame.mockRejectedValueOnce(refused(500));
    const queryClient = withTheHomeRead();
    await choose('Edit', queryClient);
    const dialog = await screen.findByRole('dialog');

    await userEvent.click(within(dialog).getByRole('button', { name: 'Save Changes' }));

    expect(await within(dialog).findByText(/could not be saved/)).toBeInTheDocument();
    expect(homeIsInvalidated(queryClient)).toBe(false);
  });

  it('a refused deletion leaves the home as it is', async () => {
    library.deletePrivateGame.mockRejectedValueOnce(refused(500));
    const queryClient = withTheHomeRead();
    await choose('Delete', queryClient);
    const confirm = await screen.findByRole('alertdialog');

    await userEvent.click(within(confirm).getByTestId('confirm-delete-btn'));

    expect(await within(confirm).findByText(/could not be deleted/)).toBeInTheDocument();
    expect(homeIsInvalidated(queryClient)).toBe(false);
  });
});
