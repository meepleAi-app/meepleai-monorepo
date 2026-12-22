/**
 * @vitest-environment jsdom
 *
 * usePlayerSearch unit tests — #5374.
 *
 * `GET /api/v1/users/search` answers a term with an «@» with an empty list: it no longer says whether an address
 * has an account. The hook does not send such a term at all, as it does not send one shorter than two characters.
 * Inviting by email is the wizard's own button, which tells nothing about the account.
 */

import { type ReactNode } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { makeQueryClient } from '@/lib/queryClient';

import { usePlayerSearch } from '../usePlayerSearch';

const searchUsersMock = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({
  api: { auth: { searchUsers: searchUsersMock } },
}));

function wrapperFor(client: QueryClient) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return <QueryClientProvider client={client}>{children}</QueryClientProvider>;
  };
}

describe('usePlayerSearch', () => {
  beforeEach(() => {
    searchUsersMock.mockReset();
    searchUsersMock.mockResolvedValue([]);
  });

  it('searches a name', async () => {
    const { result } = renderHook(() => usePlayerSearch({ query: 'carla', debounceMs: 0 }), {
      wrapper: wrapperFor(makeQueryClient()),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(searchUsersMock).toHaveBeenCalledWith('carla', 20);
  });

  it.each(['carla@example.com', 'carla@', '@example.com', 'Carla @ casa'])(
    'does not send a term with an «@»: %s',
    async term => {
      const { result } = renderHook(() => usePlayerSearch({ query: term, debounceMs: 0 }), {
        wrapper: wrapperFor(makeQueryClient()),
      });

      // The debounce has let the term through: from here on, a request would already have gone.
      await waitFor(() => expect(result.current.debouncedQuery).toBe(term.trim()));
      await new Promise(resolve => setTimeout(resolve, 20));

      expect(searchUsersMock).not.toHaveBeenCalled();
      expect(result.current.fetchStatus).toBe('idle');
      expect(result.current.foundNobody).toBe(false);
    }
  );

  // #5447: the search finds only who played with the caller or chose to be found; an empty answer is the cue for the
  // consumers to point at the other way in (email invitation, guest seat).
  describe('foundNobody (#5447)', () => {
    it('is true once a search for the shown term came back empty', async () => {
      const { result } = renderHook(() => usePlayerSearch({ query: 'carla', debounceMs: 0 }), {
        wrapper: wrapperFor(makeQueryClient()),
      });

      await waitFor(() => expect(result.current.foundNobody).toBe(true));
    });

    it('is false when the search found somebody', async () => {
      searchUsersMock.mockResolvedValue([
        {
          id: '00000000-0000-4000-8000-000000000001',
          displayName: 'Carla',
          email: 'c***@e***.com',
        },
      ]);
      const { result } = renderHook(() => usePlayerSearch({ query: 'carla', debounceMs: 0 }), {
        wrapper: wrapperFor(makeQueryClient()),
      });

      await waitFor(() => expect(result.current.isSuccess).toBe(true));
      expect(result.current.foundNobody).toBe(false);
    });

    it('is false for a term too short to be searched', async () => {
      const { result } = renderHook(() => usePlayerSearch({ query: 'c', debounceMs: 0 }), {
        wrapper: wrapperFor(makeQueryClient()),
      });

      await waitFor(() => expect(result.current.debouncedQuery).toBe('c'));
      expect(result.current.foundNobody).toBe(false);
    });

    it('is false while the term being typed is not yet the one searched', async () => {
      const { result, rerender } = renderHook(
        ({ query }: { query: string }) => usePlayerSearch({ query, debounceMs: 60_000 }),
        { wrapper: wrapperFor(makeQueryClient()), initialProps: { query: 'carla' } }
      );

      // The first term goes out at once (the debounce starts from it) and comes back empty.
      await waitFor(() => expect(result.current.foundNobody).toBe(true));

      rerender({ query: 'carlo' });

      expect(result.current.debouncedQuery).toBe('carla');
      expect(result.current.foundNobody).toBe(false);
    });
  });
});
