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
    }
  );
});
