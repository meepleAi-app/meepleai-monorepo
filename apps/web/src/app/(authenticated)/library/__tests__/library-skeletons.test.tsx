/**
 * @vitest-environment jsdom
 *
 * The two loading states of `/library` (#5487). The `Suspense` fallback of the page, and `loading.tsx`, still had the
 * shape of the hub that #5464 took away: a band, a row of tabs, a search with a button, a grid of eight. The page in
 * its own reading state shows the title and six cards: the change from one to the other moved everything.
 *
 * - The fallback of the page is the reading state of `LibraryHome`, the same markup.
 * - `loading.tsx` is also the fallback of `/library/private`, `/library/private/add` and `/library/wishlist`, which
 *   have their own titles: it has the same grid of cards, and a bar where the title goes, not «I miei giochi».
 */

import type { ReactNode } from 'react';

import { QueryClientProvider } from '@tanstack/react-query';
import { render, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { makeQueryClient } from '@/lib/queryClient';

const { getLibraryHome } = vi.hoisted(() => ({
  getLibraryHome: vi.fn(() => new Promise(() => {})),
}));
vi.mock('@/lib/api', () => ({ api: { library: { getLibraryHome } } }));
vi.mock('@/components/auth/RequireRole', () => ({
  RequireRole: ({ children }: { children: ReactNode }) => children,
}));
// The content suspends forever: what the page shows is its fallback.
vi.mock('../_content', async importOriginal => ({
  ...(await importOriginal<typeof import('../_content')>()),
  LibraryContent: () => {
    throw new Promise(() => {});
  },
}));

import { LibraryHome } from '@/components/features/library-home/LibraryHome';

import LibraryLoading from '../loading';
import LibraryPage from '../page';

/** The markup of `LibraryHome` while the library is read. */
function readingState(): HTMLElement {
  const client = makeQueryClient();
  const { container } = render(
    <QueryClientProvider client={client}>
      <LibraryHome />
    </QueryClientProvider>
  );
  return container;
}

const grid = (root: HTMLElement) => root.querySelector<HTMLElement>('[aria-busy="true"]');

describe('the loading states of /library (#5487)', () => {
  it('the fallback of the page is the reading state of LibraryHome', () => {
    const reading = readingState().innerHTML;
    const { container } = render(<LibraryPage />);

    expect(container.innerHTML).toBe(reading);
  });

  it('loading.tsx has the same grid of cards, and no title of its own', () => {
    const readingGrid = grid(readingState());
    const { container } = render(<LibraryLoading />);

    expect(readingGrid).not.toBeNull();
    expect(grid(container)?.innerHTML).toBe(readingGrid?.innerHTML);
    expect(within(container).queryByRole('heading')).toBeNull();
    // The cards, and the bar where the title goes: no tabs, no search.
    expect(container.querySelectorAll('.animate-pulse')).toHaveLength(
      readingGrid!.querySelectorAll('.animate-pulse').length + 1
    );
  });

  // It is also the loading state of the wishlist and of the wizard that adds a private game: «Carico la tua libreria»
  // would announce the wrong page there.
  it('loading.tsx announces a loading, not «la tua libreria»', () => {
    const { container } = render(<LibraryLoading />);

    expect(grid(container)).toHaveAttribute('role', 'status');
    expect(grid(container)).toHaveAttribute('aria-label', 'Caricamento');
  });
});
