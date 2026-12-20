/**
 * UserShellClient tests — #3146 Slice 2 review fix, redone for #5464.
 *
 * The shell used to mount two fixed bottom surfaces of its own (the «back to the game» button and the contextual hand)
 * and had to suppress them on the immersive routes, so that an immersive view (the GameNight live hub with its own
 * tab-nav) was the sole bottom surface. Both are gone: the game in progress is the bar `DesktopShell` mounts under the
 * top bars, which hides itself on the immersive routes (its own tests). What is left to hold here is that the shell
 * mounts nothing floating over a page, whatever the route.
 */

import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { UserShellClient } from '../UserShellClient';

let mockPathname = '/dashboard';
vi.mock('next/navigation', () => ({
  usePathname: () => mockPathname,
}));

vi.mock('../DesktopShell', () => ({
  DesktopShell: ({ children }: { children: React.ReactNode }) => (
    <div data-testid="desktop-shell">{children}</div>
  ),
}));
vi.mock('@/components/features/status-banner', () => ({
  StatusBanner: () => <div data-testid="status-banner" />,
}));
vi.mock('@/components/dashboard', () => ({
  DashboardEngineProvider: ({ children }: { children: React.ReactNode }) => <>{children}</>,
}));

describe('UserShellClient', () => {
  it.each(['/dashboard', '/game-nights/night-1/live', '/sessions/abc/live'])(
    'on %s it renders the status banner and the page inside the shell, and nothing floating',
    path => {
      mockPathname = path;
      const { container } = render(<UserShellClient>content</UserShellClient>);

      const shell = screen.getByTestId('desktop-shell');
      expect(shell).toContainElement(screen.getByTestId('status-banner'));
      expect(shell).toHaveTextContent('content');
      // The «back to the game» button and the contextual hand are gone (#5464): the only children are the banner and
      // the page.
      expect(container.querySelector('[data-testid="back-to-session-fab"]')).toBeNull();
      expect(container.querySelector('[data-testid="contextual-hand-bottom-bar"]')).toBeNull();
      expect(screen.queryByRole('navigation', { name: 'Azioni partita' })).toBeNull();
      expect(screen.queryByRole('link', { name: 'Torna alla partita in corso' })).toBeNull();
    }
  );
});
