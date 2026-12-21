/**
 * @vitest-environment jsdom
 */

/**
 * #5315 (tappa 2 di #5297, decisione 8 del piano) — il gioco di `?gameId` in `game-nights/new`.
 *
 * «Programma per un altro giorno» del foglio «Chi gioca?» apre il wizard delle serate con il gioco. Il wizard offre
 * i giochi della libreria dell'utente (`useGameNightCandidates`): il gioco si sceglie solo se è fra quelli, cioè se
 * `GET /library/games/{id}/status` dice che è in libreria. Un gioco che non c'è, un id che il server non conosce o
 * una lettura fallita non scelgono niente e non rompono la pagina.
 */

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { createElement, type ReactNode } from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { useGameInLibraryStatus } from '@/hooks/queries/useLibrary';
import { NotFoundError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';

import { usePreselectedGame } from '../usePreselectedGame';

const getGameStatus = vi.hoisted(() => vi.fn());

vi.mock('@/lib/api', () => ({ api: { library: { getGameStatus } } }));

vi.mock('@/hooks/queries/useCurrentUser', () => ({
  useCurrentUser: () => ({ data: { id: 'user-1' } }),
}));

/**
 * The hook, and next to it the answer of the library it decides on (the same query, read in the same render): a test
 * can wait for the answer and then read what the hook made of it, instead of passing on the null it has before.
 */
function renderPreselected(gameId: string | null) {
  const queryClient: QueryClient = makeQueryClient();
  const wrapper = ({ children }: { children: ReactNode }) =>
    createElement(QueryClientProvider, { client: queryClient }, children);
  return renderHook(
    () => ({
      id: usePreselectedGame(gameId),
      answer: useGameInLibraryStatus(gameId?.trim() ?? '').data,
    }),
    { wrapper }
  );
}

describe('usePreselectedGame (#5315)', () => {
  beforeEach(() => {
    getGameStatus.mockReset();
  });

  it('a game of the library, which the wizard offers, is the game to choose', async () => {
    getGameStatus.mockResolvedValue({ inLibrary: true, isFavorite: false });

    const { result } = renderPreselected('g1');

    await waitFor(() => expect(result.current.id).toBe('g1'));
    expect(getGameStatus).toHaveBeenCalledWith('g1');
  });

  it('a game outside the library is not offered: nothing is chosen', async () => {
    getGameStatus.mockResolvedValue({ inLibrary: false, isFavorite: false });

    const { result } = renderPreselected('g2');

    await waitFor(() =>
      expect(result.current.answer).toEqual({ inLibrary: false, isFavorite: false })
    );
    expect(result.current.id).toBeNull();
    expect(getGameStatus).toHaveBeenCalledWith('g2');
  });

  it('nothing is chosen while the answer is on its way', () => {
    getGameStatus.mockReturnValue(new Promise(() => undefined));

    const { result } = renderPreselected('g1');

    expect(result.current.id).toBeNull();
  });

  it('an id the server does not know (404): nothing is chosen, and nothing breaks', async () => {
    getGameStatus.mockRejectedValue(
      new NotFoundError({ message: 'HTTP 404', endpoint: '/api/v1/library/games/x/status' })
    );

    const { result } = renderPreselected('x');

    // The status query retries once before it gives up.
    await waitFor(() => expect(getGameStatus).toHaveBeenCalledTimes(2), { timeout: 4000 });
    expect(result.current.id).toBeNull();
  });

  it('without ?gameId, or with an id made of spaces, it asks nothing', () => {
    expect(renderPreselected(null).result.current.id).toBeNull();
    expect(renderPreselected('   ').result.current.id).toBeNull();
    expect(getGameStatus).not.toHaveBeenCalled();
  });

  it('the id is trimmed before it is asked about', async () => {
    getGameStatus.mockResolvedValue({ inLibrary: true, isFavorite: false });

    const { result } = renderPreselected(' g1 ');

    await waitFor(() => expect(result.current.id).toBe('g1'));
    expect(getGameStatus).toHaveBeenCalledWith('g1');
  });
});
