/**
 * ContextualHandBottomBar — #5406: the bar is fixed, and adds nothing to the flow of the page.
 *
 * It rendered a 64 px spacer after the bar, inside `main`, so that the pages with a game in progress did not end
 * under it. `main` already keeps room at the bottom for `MobileBottomBar` (then `pb-16`, now the bar's own height,
 * `--size-mobile-nav-height`), so the spacer added 64 px of empty page, and on the chat of the game, which fills the
 * window, it pushed the question field under the bottom bar.
 */

import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import type { ContextualHandStore } from '@/stores/contextual-hand/types';

const initialize = vi.fn();
let mockContext: ContextualHandStore['context'] = 'paused';

vi.mock('@/stores/contextual-hand', () => {
  const store = (selector: (s: Partial<ContextualHandStore>) => unknown) =>
    selector({ context: mockContext, isLoading: false, initialize });
  store.persist = { rehydrate: vi.fn() };
  return {
    useContextualHandStore: store,
    selectContext: (s: ContextualHandStore) => s.context,
    selectIsLoading: (s: ContextualHandStore) => s.isLoading,
  };
});

vi.mock('../ContextualHandSlot', () => ({ ContextualHandSlot: () => null }));

import { ContextualHandBottomBar } from '../ContextualHandBottomBar';

describe('ContextualHandBottomBar (#5406)', () => {
  it.each(['paused', 'active'] as const)(
    'with a game %s, renders only the fixed bar: nothing in the flow of the page',
    context => {
      mockContext = context;
      const { container } = render(<ContextualHandBottomBar />);

      const bar = screen.getByRole('navigation', { name: 'Azioni partita' });
      expect(bar.className).toContain('fixed');
      expect(Array.from(container.children)).toEqual([bar]);
    }
  );

  it('with no game, renders nothing', () => {
    mockContext = 'idle';
    const { container } = render(<ContextualHandBottomBar />);
    expect(container).toBeEmptyDOMElement();
  });
});
