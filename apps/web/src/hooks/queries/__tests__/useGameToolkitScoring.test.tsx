/**
 * @vitest-environment jsdom
 *
 * useGameToolkitScoring — il punteggio dei toolkit di un gioco, per il default del foglio «Chi gioca?» (#5315).
 */

import { type ReactNode } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import type { ToolkitScoringDto } from '@/lib/api/schemas/toolkit.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import { useGameToolkitScoring } from '../useGameToolkitScoring';

vi.mock('@/lib/api', () => ({
  api: {
    gameToolkit: {
      getToolkitScoringByGame: vi.fn(),
      getToolkitScoringByPrivateGame: vi.fn(),
    },
  },
}));

const TOOLKITS: ToolkitScoringDto[] = [
  { isPublished: true, scoringTemplate: { dimensions: ['Uccelli'], defaultUnit: 'pt' } },
];

async function clientMocks(): Promise<{ byGame: Mock; byPrivateGame: Mock }> {
  const { api } = await import('@/lib/api');
  return {
    byGame: api.gameToolkit.getToolkitScoringByGame as Mock,
    byPrivateGame: api.gameToolkit.getToolkitScoringByPrivateGame as Mock,
  };
}

function wrapperFor(queryClient: QueryClient) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
  };
}

beforeEach(() => {
  vi.clearAllMocks();
});

describe('useGameToolkitScoring (#5315)', () => {
  it('reads the toolkits of a catalog game by its id', async () => {
    const { byGame, byPrivateGame } = await clientMocks();
    byGame.mockResolvedValue(TOOLKITS);

    const { result } = renderHook(
      () => useGameToolkitScoring({ kind: 'catalog', id: 'game-1' }, true),
      { wrapper: wrapperFor(makeQueryClient()) }
    );

    await waitFor(() => expect(result.current.data).toEqual(TOOLKITS));
    expect(byGame).toHaveBeenCalledWith('game-1');
    expect(byPrivateGame).not.toHaveBeenCalled();
  });

  it('reads the toolkits of a private game from its own route', async () => {
    const { byGame, byPrivateGame } = await clientMocks();
    byPrivateGame.mockResolvedValue([]);

    const { result } = renderHook(
      () => useGameToolkitScoring({ kind: 'private', id: 'private-1' }, true),
      { wrapper: wrapperFor(makeQueryClient()) }
    );

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(byPrivateGame).toHaveBeenCalledWith('private-1');
    expect(byGame).not.toHaveBeenCalled();
  });

  it('reads nothing while the sheet is closed', async () => {
    const { byGame } = await clientMocks();

    const { result } = renderHook(
      () => useGameToolkitScoring({ kind: 'catalog', id: 'game-1' }, false),
      { wrapper: wrapperFor(makeQueryClient()) }
    );

    expect(result.current.fetchStatus).toBe('idle');
    expect(byGame).not.toHaveBeenCalled();
  });
});
